using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// The insert of one item, run by the <see cref="WriteRunner"/>: the item may not carry related entities, and it is
/// added to the context between its before-, validate-, around- and after-steps.
/// </summary>
/// <typeparam name="T">The entity type.</typeparam>
internal sealed class InsertOperation<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T> : WriteOperation<T>
    where T : class
{
    private readonly T _entity;
    private List<IProperty>? _generated;

    /// <summary>
    /// Initializes a new instance of the <see cref="InsertOperation{T}"/> class.
    /// </summary>
    /// <param name="binding">The hooks of the entity type.</param>
    /// <param name="entity">The item to insert.</param>
    internal InsertOperation(EntityBinding<T> binding, T entity)
        : base(binding, Operation.Insert)
    {
        _entity = entity;
    }

    /// <inheritdoc/>
    internal override bool Validates => true;

    /// <inheritdoc/>
    internal override Problem? Check(DbContext db)
        => FindRelatedEntity(db, _entity) is { } navigation
            ? new Problem(
                ProblemKind.Invalid,
                $"An item for '{Binding.SetName}' must not carry related entities; set the foreign key instead (navigation '{navigation}').")
            : null;

    /// <inheritdoc/>
    internal override Task<(Problem? Problem, T? Target)> LocateAsync(WriteContext<T> context, OperationScope scope, CancellationToken ct)
    {
        var db = scope.DbContext;

        // Values the database generates on insert, and which the caller left unset, are reset before every attempt:
        // a retried insert must not carry the key the rolled-back attempt was given. They are found on the first
        // attempt, before any attempt could have set them.
        if (_generated is null)
        {
            _generated = [];
            foreach (var property in db.Entry(_entity).Properties)
            {
                if ((property.Metadata.ValueGenerated & ValueGenerated.OnAdd) != 0
                    && Equals(property.CurrentValue, property.Metadata.Sentinel))
                {
                    _generated.Add(property.Metadata);
                }
            }
        }

        foreach (var property in _generated)
        {
            db.Entry(_entity).Property(property).CurrentValue = property.Sentinel;
        }

        return Task.FromResult<(Problem?, T?)>((null, _entity));
    }

    /// <inheritdoc/>
    internal override ValueTask<HookResult> BeforeAsync(T target, WriteContext<T> context, IServiceProvider services)
        => RunAsync(Binding.BeforeInsert, services, hook => hook.BeforeInsert(target, context));

    /// <inheritdoc/>
    internal override HookResult StageInnermost(T target, DbContext db)
    {
        db.Set<T>().Add(target);
        return HookResult.Continue;
    }

    /// <inheritdoc/>
    internal override WriteStep Wrap(T target, WriteContext<T> context, IServiceProvider services, WriteStep innermost)
        => Nest(Binding.AroundInsert, services, (wrapper, next) => wrapper.AroundInsert(target, context, next), innermost);

    /// <inheritdoc/>
    internal override ValueTask<HookResult> AfterAsync(T target, WriteContext<T> context, IServiceProvider services)
        => RunAsync(Binding.AfterInsert, services, hook => hook.AfterInsert(target, context));

    /// <inheritdoc/>
    internal override Task CommittedAsync(T target, WriteContext<T> context, IServiceProvider services, ILogger? logger)
        => RunCommittedAsync(Binding.AfterInsertCommitted, services, hook => hook.AfterInsertCommitted(target, context), logger);

    /// <summary>
    /// Finds the first navigation of an item that carries a related entity which is not owned: a reference with a
    /// value, or a collection with an element. An insert writes one item; a graph would let the related entities
    /// bypass their own hooks. Owned entities are part of the item, so the same check applies to their navigations:
    /// those of an owned reference's value and of every element of an owned collection, at any depth. Reading the
    /// entry does not track the item.
    /// </summary>
    /// <param name="db">The database context of the operation.</param>
    /// <param name="entity">The item to insert.</param>
    /// <returns>The path of the navigation, such as <c>Contact.Mailing</c>, or <see langword="null"/> when the item carries no related entity.</returns>
    private static string? FindRelatedEntity(DbContext db, T entity)
        => FindRelatedEntity(db.Entry(entity).Metadata, entity, prefix: string.Empty);

    private static string? FindRelatedEntity(IEntityType entityType, object value, string prefix)
    {
        foreach (var navigation in entityType.GetNavigations().Concat<INavigationBase>(entityType.GetSkipNavigations()))
        {
            var current = navigation.GetGetter().GetClrValue(value);
            if (current is null)
            {
                continue;
            }

            var path = prefix + navigation.Name;
            IEnumerable<object> targets = navigation.IsCollection && current is System.Collections.IEnumerable elements
                ? elements.Cast<object>()
                : [current];
            if (!navigation.TargetEntityType.IsOwned())
            {
                if (targets.Any())
                {
                    return path;
                }

                continue;
            }

            foreach (var target in targets)
            {
                if (FindRelatedEntity(navigation.TargetEntityType, target, path + ".") is { } found)
                {
                    return found;
                }
            }
        }

        return null;
    }
}
