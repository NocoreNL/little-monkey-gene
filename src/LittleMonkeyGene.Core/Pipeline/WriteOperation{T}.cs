using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene;

/// <summary>
/// What one kind of write does at each step of the <see cref="WriteRunner"/>: its guard, how it finds its target, its
/// hooks, and how it stages the change. The runner owns everything the writes share: the pending-changes guard,
/// authorization, the transaction, and restoring the change tracker. Inside a <see cref="UnitOfWork"/> the unit owns
/// the transaction and the change tracker, and the after-commit hooks wait in its queue.
/// </summary>
/// <typeparam name="T">The entity type.</typeparam>
internal abstract class WriteOperation<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>
    where T : class
{
    /// <summary>
    /// Initializes a new instance of the <see cref="WriteOperation{T}"/> class.
    /// </summary>
    /// <param name="binding">The hooks of the entity type.</param>
    /// <param name="operation">The write that is performed, as authorizers and hooks see it.</param>
    protected WriteOperation(EntityBinding<T> binding, Operation operation)
    {
        Binding = binding;
        Operation = operation;
    }

    /// <summary>
    /// Gets the hooks of the entity type.
    /// </summary>
    internal EntityBinding<T> Binding { get; }

    /// <summary>
    /// Gets the write that is performed, as authorizers and hooks see it.
    /// </summary>
    internal Operation Operation { get; }

    /// <summary>
    /// Gets the hooks of the write, by stage.
    /// </summary>
    internal abstract WriteHooks<T> Hooks { get; }

    /// <summary>
    /// Gets a value indicating whether the validators of the entity type run on the target.
    /// </summary>
    internal abstract bool Validates { get; }

    /// <summary>
    /// Gets the caller's own object when the write tracks it as its target, as an insert does, once the write has
    /// located it; otherwise <see langword="null"/>. Whatever then becomes of the write, the object goes back to the
    /// caller with the defaults of its hidden properties.
    /// </summary>
    internal virtual T? CallerItem => null;

    /// <summary>
    /// Checks the request before authorization, without database access.
    /// </summary>
    /// <param name="db">The database context of the operation.</param>
    /// <returns>Why the write cannot be performed, or <see langword="null"/> when it can.</returns>
    internal virtual Problem? Check(DbContext db) => null;

    /// <summary>
    /// Finds the entity the write applies to. Runs once per attempt, inside the transaction.
    /// </summary>
    /// <param name="context">The context of the write.</param>
    /// <param name="scope">The scope of the operation.</param>
    /// <param name="ct">The cancellation token of the attempt.</param>
    /// <returns>Why there is no target, or the target.</returns>
    internal abstract Task<(Problem? Problem, T? Target)> LocateAsync(WriteContext<T> context, OperationScope scope, CancellationToken ct);

    /// <summary>
    /// Applies the caller's change to the located target, before the before-steps run.
    /// </summary>
    /// <param name="target">The located target.</param>
    /// <param name="context">The context of the write.</param>
    internal virtual void Apply(T target, WriteContext<T> context)
    {
    }

    /// <summary>
    /// Stages the change in the database context; the innermost step the wrappers nest around.
    /// </summary>
    /// <param name="target">The target of the write.</param>
    /// <param name="db">The database context of the operation.</param>
    /// <returns>The result of staging.</returns>
    internal abstract HookResult StageInnermost(T target, DbContext db);

    /// <summary>
    /// Called before saving when the wrappers did not reach the innermost step.
    /// </summary>
    /// <param name="target">The target of the write.</param>
    /// <param name="db">The database context of the operation.</param>
    internal virtual void Unstaged(T target, DbContext db)
    {
    }

    /// <summary>
    /// Runs the validators of the entity type on the target, in order, stopping at the first rejection.
    /// </summary>
    /// <param name="target">The target of the write.</param>
    /// <param name="context">The context of the write.</param>
    /// <param name="services">The services the hooks are resolved from.</param>
    /// <returns>The first rejection, or <see cref="HookResult.Continue"/>.</returns>
    internal ValueTask<HookResult> ValidateAsync(T target, WriteContext<T> context, IServiceProvider services)
        => WriteHooks<T>.RunAsync(Binding.Validators, target, context, services);
}
