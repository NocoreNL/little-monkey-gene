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
    private bool _located;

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
    /// <remarks>
    /// Only once the write has located it: a write refused before (pending changes, a check, a denial) ran no step, so
    /// the item holds no value but the caller's own, and may be an object the host itself tracks.
    /// </remarks>
    internal override T? CallerItem => _located ? _entity : null;

    /// <inheritdoc/>
    internal override Problem? Check(DbContext db)
        => RelatedEntities.Refuse(db.Entry(_entity).Metadata, _entity, Binding.SetName);

    /// <inheritdoc/>
    internal override Task<(Problem? Problem, T? Target)> LocateAsync(WriteContext<T> context, OperationScope scope, CancellationToken ct)
    {
        var db = scope.DbContext;

        // The caller cannot write a hidden property: its value is replaced by the default before any step runs, so
        // that only a step sets it. Every attempt starts from the default, as a step of an earlier one may have set it.
        Binding.Model.HiddenValues.Reset(db, _entity, db.Model.FindEntityType(typeof(T))!);
        _located = true;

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

        ResetGenerated(db);

        // Inside a unit, a retry runs the action's body again, which inserts the item through a new write: the unit
        // puts its generated values back first, so that the new write sees them unset, as this one did.
        scope.Unit?.OnRetry(() => ResetGenerated(db));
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

    private void ResetGenerated(DbContext db)
    {
        foreach (var property in _generated!)
        {
            db.Entry(_entity).Property(property).CurrentValue = property.Sentinel;
        }
    }
}
