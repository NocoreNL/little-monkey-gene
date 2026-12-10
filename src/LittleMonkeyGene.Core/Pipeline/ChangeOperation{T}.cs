using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// A write that sets properties of one entity through the update hooks, run by the <see cref="WriteRunner"/>: the
/// entity is loaded by its key through the filters, the changes are set on it, and the change tracker saves the
/// properties that changed. Update and replace differ only in where the key and the changes come from.
/// </summary>
/// <typeparam name="T">The entity type.</typeparam>
internal abstract class ChangeOperation<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T> : WriteOperation<T>
    where T : class
{
    // The owned references of the target as this attempt loaded them, outermost first, so that a wrapper that does not
    // call next can have them back even when a hook replaced one.
    private List<(EntityEntry Owner, string Navigation, object Value)> _loadedOwned = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="ChangeOperation{T}"/> class.
    /// </summary>
    /// <param name="binding">The hooks of the entity type.</param>
    /// <param name="expected">The concurrency token the caller read the entity with, if any.</param>
    private protected ChangeOperation(EntityBinding<T> binding, ConcurrencyToken? expected)
        : base(binding, Operation.Update)
    {
        Expected = expected;
    }

    /// <inheritdoc/>
    internal override bool Validates => true;

    /// <summary>
    /// Gets the concurrency token the caller read the entity with, if any.
    /// </summary>
    private protected ConcurrencyToken? Expected { get; }

    /// <summary>
    /// Gets the key value of the entity; for a composite key an <see cref="object"/> array in key order. Read after
    /// <see cref="Check"/>.
    /// </summary>
    private protected abstract object Key { get; }

    /// <summary>
    /// Gets the properties to set, each with its new value. Read by <see cref="Check"/> and after it.
    /// </summary>
    private protected abstract IReadOnlyList<PropertyChange> Changes { get; }

    /// <summary>
    /// Gets a value indicating whether an owned reference the entity has no value for is created to set a member of
    /// it; otherwise such a change is refused.
    /// </summary>
    private protected abstract bool CreatesOwnedValues { get; }

    /// <inheritdoc/>
    internal override Problem? Check(DbContext db)
    {
        var type = ChangedType(db);
        var changes = Changes;

        foreach (var change in changes)
        {
            if (change.Path.Count == 0)
            {
                return Refuse(change.Path, "it names no member");
            }
        }

        // Two changes of which one sets a part of the other would depend on their order.
        for (var j = 0; j < changes.Count; j++)
        {
            for (var i = 0; i < j; i++)
            {
                var (shorter, longer) = changes[i].Path.Count <= changes[j].Path.Count
                    ? (changes[i].Path, changes[j].Path)
                    : (changes[j].Path, changes[i].Path);
                if (longer.Take(shorter.Count).SequenceEqual(shorter, StringComparer.Ordinal))
                {
                    return Refuse(
                        longer,
                        shorter.Count == longer.Count ? "it is changed twice" : $"'{Join(shorter)}' is changed in the same update");
                }
            }
        }

        foreach (var change in changes)
        {
            if (Unchangeable(Binding.Model, type, change) is { } reason)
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
            .LocateAsync(Binding, Key, Expected, [], Operation.Update, scope, Binding.Model, ct)
            .ConfigureAwait(false);
        if (target is null || CreatesOwnedValues)
        {
            return (missing, target);
        }

        // A member of an owned value can only be set when the entity has that value.
        var entry = scope.DbContext.Entry(target);
        foreach (var change in Changes)
        {
            if (PropertyOf(entry, change.Path, create: false) is null)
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
        _loadedOwned = [];
        CollectOwned(entry, _loadedOwned);
        foreach (var change in Changes)
        {
            PropertyOf(entry, change.Path, CreatesOwnedValues)!.CurrentValue = change.Value;
        }

        // Each attempt loads the entity anew; the context is shared between attempts, so this replaces what an
        // earlier attempt set. The members of an owned value created here are all changed.
        var changed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var change in Changes)
        {
            var property = PropertyOf(entry, change.Path, create: false)!;
            if (property.EntityEntry.State == EntityState.Added
                || !property.Metadata.GetValueComparer().Equals(property.CurrentValue, property.OriginalValue))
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
    /// <remarks>
    /// The target and its owned values get back the values they were loaded with, and owned values created for the
    /// write, or set by a hook in place of a loaded one, are removed, so saving leaves them as they are.
    /// </remarks>
    internal override void Unstaged(T target, DbContext db)
    {
        // A replaced owned value is seen once changes are detected: the new one added, the loaded one deleted.
        db.ChangeTracker.DetectChanges();
        Restore(db.Entry(target));
        foreach (var (owner, navigation, value) in _loadedOwned)
        {
            var reference = owner.Reference(navigation);
            if (ReferenceEquals(reference.CurrentValue, value))
            {
                continue;
            }

            if (reference.TargetEntry is { } replacement)
            {
                replacement.State = EntityState.Detached;
            }

            reference.CurrentValue = value;
            var loaded = db.Entry(value);
            loaded.CurrentValues.SetValues(loaded.OriginalValues);
            loaded.State = EntityState.Unchanged;
        }
    }

    /// <inheritdoc/>
    internal override ValueTask<HookResult> AfterAsync(T target, WriteContext<T> context, IServiceProvider services)
        => RunAsync(Binding.AfterUpdate, services, hook => hook.AfterUpdate(target, context));

    /// <inheritdoc/>
    internal override Task CommittedAsync(T target, WriteContext<T> context, IServiceProvider services, ILogger? logger)
        => RunCommittedAsync(Binding.AfterUpdateCommitted, services, hook => hook.AfterUpdateCommitted(target, context), logger);

    /// <summary>
    /// Gives the entity type whose properties the changes name: <typeparamref name="T"/>, unless the write is about a
    /// type derived from it.
    /// </summary>
    /// <param name="db">The database context of the operation.</param>
    /// <returns>The entity type.</returns>
    private protected virtual IEntityType ChangedType(DbContext db)
        => db.Model.FindEntityType(typeof(T))
            ?? throw new InvalidOperationException($"{typeof(T).Name} is not an entity type of {db.GetType().Name}.");

    /// <summary>
    /// Tells why a change cannot be made. A member the model does not map and a property the configuration hides get
    /// the same reason, so that the refusal does not reveal that the hidden property exists.
    /// </summary>
    /// <param name="model">The hook table, which says which properties are hidden.</param>
    /// <param name="type">The entity type.</param>
    /// <param name="change">The change, with a path that names at least one member.</param>
    /// <returns>The reason, or <see langword="null"/> when the path names a property the write may set to the value.</returns>
    private static string? Unchangeable(ApiModel model, IEntityType type, PropertyChange change)
    {
        var path = change.Path;

        // Every member before the last must be an owned reference: its values are part of the entity.
        var current = type;
        foreach (var name in path.Take(path.Count - 1))
        {
            var navigation = current.FindNavigation(name);
            if (navigation is null)
            {
                if (current.FindSkipNavigation(name) is not null)
                {
                    return "it belongs to a related entity";
                }

                return current.FindProperty(name) is null || model.IsHiddenProperty(current.ClrType, name)
                    ? MemberRefusals.NotPartOfTheApi(current.ClrType, name)
                    : "it is not an owned reference";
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
                ? MemberRefusals.NotPartOfTheApi(current.ClrType, last)
                : "it is a navigation";
        }

        if (model.IsHiddenProperty(current.ClrType, last))
        {
            return MemberRefusals.NotPartOfTheApi(current.ClrType, last);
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

        if (property.PropertyInfo?.SetMethod is null)
        {
            return "it has no setter";
        }

        return Unfit(property.ClrType, change.Value);
    }

    /// <summary>
    /// Tells why a value cannot be stored in a property of a type.
    /// </summary>
    /// <param name="type">The CLR type of the property.</param>
    /// <param name="value">The value.</param>
    /// <returns>The reason, or <see langword="null"/> when the value fits.</returns>
    private static string? Unfit(Type type, object? value)
    {
        var name = Nullable.GetUnderlyingType(type) is { } underlying ? underlying.Name + "?" : type.Name;
        if (value is null)
        {
            return type.IsValueType && Nullable.GetUnderlyingType(type) is null ? $"it takes a {name}, not null" : null;
        }

        return type.IsInstanceOfType(value) ? null : $"it takes a {name}, not a {value.GetType().Name}";
    }

    /// <summary>
    /// Finds the entry of the property a path names, through the entries of owned references.
    /// </summary>
    /// <param name="entry">The entry of the entity.</param>
    /// <param name="path">The member names from the entity, as <see cref="Check"/> accepted them.</param>
    /// <param name="create">Whether an owned reference without a value gets a new, empty one.</param>
    /// <returns>The property entry, or <see langword="null"/> when an owned reference on the path has no value.</returns>
    private static PropertyEntry? PropertyOf(EntityEntry entry, IReadOnlyList<string> path, bool create)
    {
        var current = entry;
        foreach (var name in path.Take(path.Count - 1))
        {
            var reference = current.Reference(name);
            if (reference.TargetEntry is not { } owned)
            {
                if (!create)
                {
                    return null;
                }

                // Entity Framework creates the value as it would when materializing it; tracked through the
                // reference, it is added with the entity.
                var db = current.Context;
                var materialize = db.GetService<IStructuralTypeMaterializerSource>()
                    .GetEmptyMaterializer(((INavigation)reference.Metadata).TargetEntityType);
                reference.CurrentValue = materialize(new MaterializationContext(ValueBuffer.Empty, db));
                owned = reference.TargetEntry!;
            }

            current = owned;
        }

        return current.Property(path[^1]);
    }

    /// <summary>
    /// Gives an entry and its owned values, at any depth, back the values they were loaded with; owned values that
    /// were added since are detached and removed from their reference.
    /// </summary>
    /// <param name="entry">The entry of the entity or owned value.</param>
    private static void Restore(EntityEntry entry)
    {
        entry.CurrentValues.SetValues(entry.OriginalValues);
        entry.State = EntityState.Unchanged;
        foreach (var navigation in entry.Navigations.ToList())
        {
            if (navigation.Metadata is not INavigation { ForeignKey.IsOwnership: true, IsOnDependent: false })
            {
                continue;
            }

            if (navigation is ReferenceEntry { TargetEntry: { } owned } reference)
            {
                if (owned.State == EntityState.Added)
                {
                    owned.State = EntityState.Detached;
                    reference.CurrentValue = null;
                }
                else
                {
                    Restore(owned);
                }
            }
            else if (navigation is CollectionEntry { CurrentValue: { } items } collection)
            {
                foreach (var element in items.Cast<object>().Select(collection.FindEntry).OfType<EntityEntry>().ToList())
                {
                    Restore(element);
                }
            }
        }
    }

    /// <summary>
    /// Records the owned references of an entry, at any depth, with the values they hold.
    /// </summary>
    /// <param name="entry">The entry of the entity or owned value.</param>
    /// <param name="into">Where the references are recorded, outermost first.</param>
    private static void CollectOwned(EntityEntry entry, List<(EntityEntry Owner, string Navigation, object Value)> into)
    {
        foreach (var navigation in entry.Navigations)
        {
            if (navigation is ReferenceEntry { Metadata: INavigation { ForeignKey.IsOwnership: true, IsOnDependent: false }, TargetEntry: { } owned } reference)
            {
                into.Add((entry, reference.Metadata.Name, owned.Entity));
                CollectOwned(owned, into);
            }
        }
    }

    private static string Join(IReadOnlyList<string> path) => string.Join('.', path);

    private Problem Refuse(IReadOnlyList<string> path, string reason)
        => new(ProblemKind.Invalid, $"'{Join(path)}' of '{Binding.SetName}' cannot be changed: {reason}.");
}
