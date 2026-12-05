using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// The update of one entity, run by the <see cref="WriteRunner"/>: the entity is loaded by its key through the
/// filters, the caller's changes are set on it, and the change tracker saves the properties that changed.
/// </summary>
/// <typeparam name="T">The entity type.</typeparam>
internal sealed class UpdateOperation<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T> : WriteOperation<T>
    where T : class
{
    private readonly object _key;
    private readonly IReadOnlyList<PropertyChange> _changes;

    /// <summary>
    /// Initializes a new instance of the <see cref="UpdateOperation{T}"/> class.
    /// </summary>
    /// <param name="binding">The hooks of the entity type.</param>
    /// <param name="key">The key value; for a composite key an <see cref="object"/> array in key order.</param>
    /// <param name="changes">The properties to set, each with its new value.</param>
    internal UpdateOperation(EntityBinding<T> binding, object key, IReadOnlyList<PropertyChange> changes)
        : base(binding, Operation.Update)
    {
        _key = key;
        _changes = changes;
    }

    /// <inheritdoc/>
    internal override bool Validates => true;

    /// <inheritdoc/>
    internal override Problem? Check(DbContext db)
    {
        var type = db.Model.FindEntityType(typeof(T))
            ?? throw new InvalidOperationException($"{typeof(T).Name} is not an entity type of {db.GetType().Name}.");

        // Two changes of which one sets a part of the other would depend on their order.
        for (var j = 0; j < _changes.Count; j++)
        {
            for (var i = 0; i < j; i++)
            {
                var (shorter, longer) = _changes[i].Path.Count <= _changes[j].Path.Count
                    ? (_changes[i].Path, _changes[j].Path)
                    : (_changes[j].Path, _changes[i].Path);
                if (longer.Take(shorter.Count).SequenceEqual(shorter, StringComparer.Ordinal))
                {
                    return Refuse(
                        longer,
                        shorter.Count == longer.Count ? "it is changed twice" : $"'{Join(shorter)}' is changed in the same update");
                }
            }
        }

        foreach (var change in _changes)
        {
            if (Unchangeable(type, change.Path) is { } reason)
            {
                return Refuse(change.Path, reason);
            }
        }

        return null;
    }

    /// <inheritdoc/>
    internal override async Task<(Problem? Problem, T? Target)> LocateAsync(WriteContext<T> context, OperationScope scope, CancellationToken ct)
    {
        var (missing, target) = await TargetLocator<T>
            .LocateAsync(Binding, _key, [], Operation.Update, scope, Binding.Model, ct)
            .ConfigureAwait(false);
        if (target is null)
        {
            return (missing, null);
        }

        // A member of an owned value can only be set when the entity has that value.
        var entry = scope.DbContext.Entry(target);
        foreach (var change in _changes)
        {
            if (PropertyOf(entry, change.Path) is null)
            {
                return (Refuse(change.Path, "the entity has no value that holds it"), null);
            }
        }

        return (null, target);
    }

    /// <inheritdoc/>
    internal override void Apply(T target, WriteContext<T> context)
    {
        var entry = context.DbContext.Entry(target);
        foreach (var change in _changes)
        {
            PropertyOf(entry, change.Path)!.CurrentValue = change.Value;
        }

        // Each attempt loads the entity anew; the context is shared between attempts, so this replaces what an
        // earlier attempt set.
        var changed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var change in _changes)
        {
            var property = PropertyOf(entry, change.Path)!;
            if (!property.Metadata.GetValueComparer().Equals(property.CurrentValue, property.OriginalValue))
            {
                changed.Add(Join(change.Path));
            }
        }

        context.SetChanges(entry.OriginalValues.Clone(), changed);
    }

    /// <inheritdoc/>
    internal override ValueTask<HookResult> BeforeAsync(T target, WriteContext<T> context, IServiceProvider services)
        => RunAsync(Binding.BeforeUpdate, services, hook => hook.BeforeUpdate(target, context));

    /// <inheritdoc/>
    /// <remarks>The target is tracked and already changed; saving writes it.</remarks>
    internal override HookResult StageInnermost(T target, DbContext db) => HookResult.Continue;

    /// <inheritdoc/>
    internal override WriteStep Wrap(T target, WriteContext<T> context, IServiceProvider services, WriteStep innermost)
        => Nest(Binding.AroundUpdate, services, (wrapper, next) => wrapper.AroundUpdate(target, context, next), innermost);

    /// <inheritdoc/>
    /// <remarks>The target and its owned values get back the values they were loaded with, so saving leaves them as they are.</remarks>
    internal override void Unstaged(T target, DbContext db)
    {
        foreach (var entry in WithOwned(db.Entry(target)).ToList())
        {
            entry.CurrentValues.SetValues(entry.OriginalValues);
            entry.State = EntityState.Unchanged;
        }
    }

    /// <inheritdoc/>
    internal override ValueTask<HookResult> AfterAsync(T target, WriteContext<T> context, IServiceProvider services)
        => RunAsync(Binding.AfterUpdate, services, hook => hook.AfterUpdate(target, context));

    /// <inheritdoc/>
    internal override Task CommittedAsync(T target, WriteContext<T> context, IServiceProvider services, ILogger? logger)
        => RunCommittedAsync(Binding.AfterUpdateCommitted, services, hook => hook.AfterUpdateCommitted(target, context), logger);

    /// <summary>
    /// Tells why a member path cannot be set by an update.
    /// </summary>
    /// <param name="type">The entity type.</param>
    /// <param name="path">The member names from the entity.</param>
    /// <returns>The reason, or <see langword="null"/> when the path names a property an update may set.</returns>
    private static string? Unchangeable(IEntityType type, IReadOnlyList<string> path)
    {
        // Every member before the last must be an owned reference: its values are part of the entity.
        var current = type;
        foreach (var name in path.Take(path.Count - 1))
        {
            var navigation = current.FindNavigation(name);
            if (navigation is null)
            {
                return current.FindSkipNavigation(name) is null ? "it is not a mapped property" : "it belongs to a related entity";
            }

            if (!navigation.ForeignKey.IsOwnership || navigation.IsOnDependent)
            {
                return "it belongs to a related entity";
            }

            if (navigation.IsCollection)
            {
                return "it belongs to an owned collection";
            }

            current = navigation.TargetEntityType;
        }

        var last = path[^1];
        var property = current.FindProperty(last);
        if (property is null)
        {
            return current.FindNavigation(last) is null && current.FindSkipNavigation(last) is null
                ? "it is not a mapped property"
                : "it is a navigation";
        }

        if (property.IsKey())
        {
            return "it is part of the key";
        }

        if (property.IsConcurrencyToken)
        {
            return "it is a concurrency token";
        }

        if (property.ValueGenerated != ValueGenerated.Never)
        {
            return "its value is generated";
        }

        return property.PropertyInfo?.SetMethod is null ? "it has no setter" : null;
    }

    /// <summary>
    /// Finds the entry of the property a path names, through the entries of owned references.
    /// </summary>
    /// <param name="entry">The entry of the entity.</param>
    /// <param name="path">The member names from the entity, as <see cref="Check"/> accepted them.</param>
    /// <returns>The property entry, or <see langword="null"/> when an owned reference on the path has no value.</returns>
    private static PropertyEntry? PropertyOf(EntityEntry entry, IReadOnlyList<string> path)
    {
        var current = entry;
        foreach (var name in path.Take(path.Count - 1))
        {
            if (current.Reference(name).TargetEntry is not { } owned)
            {
                return null;
            }

            current = owned;
        }

        return current.Property(path[^1]);
    }

    /// <summary>
    /// Gives an entry and the entries of its owned values, at any depth.
    /// </summary>
    /// <param name="entry">The entry of the entity.</param>
    /// <returns>The entries.</returns>
    private static IEnumerable<EntityEntry> WithOwned(EntityEntry entry)
    {
        yield return entry;
        foreach (var navigation in entry.Navigations)
        {
            if (navigation.Metadata is not INavigation { ForeignKey.IsOwnership: true, IsOnDependent: false })
            {
                continue;
            }

            IEnumerable<EntityEntry?> owned = navigation switch
            {
                ReferenceEntry reference => [reference.TargetEntry],
                CollectionEntry { CurrentValue: { } items } collection => items.Cast<object>().Select(collection.FindEntry),
                _ => [],
            };
            foreach (var child in owned.OfType<EntityEntry>())
            {
                foreach (var descendant in WithOwned(child))
                {
                    yield return descendant;
                }
            }
        }
    }

    private static string Join(IReadOnlyList<string> path) => string.Join('.', path);

    private Problem Refuse(IReadOnlyList<string> path, string reason)
        => new(ProblemKind.Invalid, $"'{Join(path)}' of '{Binding.SetName}' cannot be changed: {reason}.");
}
