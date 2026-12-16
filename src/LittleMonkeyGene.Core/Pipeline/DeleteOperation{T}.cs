using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene;

/// <summary>
/// The delete of one entity through the delete hooks, run by the <see cref="WriteRunner"/>: the entity is loaded by
/// its key through the filters and removed, unless a wrapper takes over, as a soft delete does.
/// </summary>
/// <typeparam name="T">The entity type.</typeparam>
internal sealed class DeleteOperation<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T> : WriteOperation<T>
    where T : class
{
    private readonly object _key;
    private readonly ConcurrencyToken? _expected;

    /// <summary>
    /// Initializes a new instance of the <see cref="DeleteOperation{T}"/> class.
    /// </summary>
    /// <param name="binding">The hooks of the entity type.</param>
    /// <param name="key">The key value; for a composite key an <see cref="object"/> array in key order.</param>
    /// <param name="expected">The concurrency token the caller read the entity with, if any.</param>
    internal DeleteOperation(EntityBinding<T> binding, object key, ConcurrencyToken? expected)
        : base(binding, Operation.Delete)
    {
        _key = key;
        _expected = expected;
    }

    /// <inheritdoc/>
    /// <remarks>Nothing is set on the entity, so there is nothing to validate.</remarks>
    internal override bool Validates => false;

    /// <inheritdoc/>
    internal override WriteHooks<T> Hooks => Binding.DeleteHooks;

    /// <inheritdoc/>
    internal override Task<(Problem? Problem, T? Target)> LocateAsync(WriteContext<T> context, OperationScope scope, CancellationToken ct)
        => TargetLocator<T>.LocateAsync(Binding, _key, _expected, [], Operation.Delete, scope, Binding.Model, ct);

    /// <inheritdoc/>
    /// <remarks>
    /// Nothing is changed; the hooks see the values the entity was loaded with in this attempt, and no changed
    /// properties.
    /// </remarks>
    internal override void Apply(T target, WriteContext<T> context)
        => context.SetChanges(context.DbContext.Entry(target).OriginalValues.Clone(), new HashSet<string>(StringComparer.Ordinal));

    /// <inheritdoc/>
    internal override HookResult StageInnermost(T target, DbContext db)
    {
        db.Remove(target);
        return HookResult.Continue;
    }
}
