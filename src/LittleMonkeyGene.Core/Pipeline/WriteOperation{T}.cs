using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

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
    /// Runs the before-steps of the write, in order, stopping at the first rejection.
    /// </summary>
    /// <param name="target">The target of the write.</param>
    /// <param name="context">The context of the write.</param>
    /// <param name="services">The services the hooks are resolved from.</param>
    /// <returns>The first rejection, or <see cref="HookResult.Continue"/>.</returns>
    internal abstract ValueTask<HookResult> BeforeAsync(T target, WriteContext<T> context, IServiceProvider services);

    /// <summary>
    /// Stages the change in the database context; the innermost step the wrappers nest around.
    /// </summary>
    /// <param name="target">The target of the write.</param>
    /// <param name="db">The database context of the operation.</param>
    /// <returns>The result of staging.</returns>
    internal abstract HookResult StageInnermost(T target, DbContext db);

    /// <summary>
    /// Nests the wrappers of the write around a step; the first in order is the outermost.
    /// </summary>
    /// <param name="target">The target of the write.</param>
    /// <param name="context">The context of the write.</param>
    /// <param name="services">The services the hooks are resolved from.</param>
    /// <param name="innermost">The step that stages the change.</param>
    /// <returns>The outermost step.</returns>
    internal abstract WriteStep Wrap(T target, WriteContext<T> context, IServiceProvider services, WriteStep innermost);

    /// <summary>
    /// Called before saving when the wrappers did not reach the innermost step.
    /// </summary>
    /// <param name="target">The target of the write.</param>
    /// <param name="db">The database context of the operation.</param>
    internal virtual void Unstaged(T target, DbContext db)
    {
    }

    /// <summary>
    /// Runs the after-steps of the write, inside the transaction, in order, stopping at the first rejection.
    /// </summary>
    /// <param name="target">The target of the write.</param>
    /// <param name="context">The context of the write.</param>
    /// <param name="services">The services the hooks are resolved from.</param>
    /// <returns>The first rejection, or <see cref="HookResult.Continue"/>.</returns>
    internal abstract ValueTask<HookResult> AfterAsync(T target, WriteContext<T> context, IServiceProvider services);

    /// <summary>
    /// Runs the after-commit hooks of the write, outside the transaction; a failing hook is logged and skipped.
    /// </summary>
    /// <param name="target">The written entity.</param>
    /// <param name="context">The context of the write.</param>
    /// <param name="services">The services the hooks are resolved from.</param>
    /// <param name="logger">Where failures are logged, if anywhere.</param>
    /// <returns>A task that completes when every hook has run.</returns>
    internal abstract Task CommittedAsync(T target, WriteContext<T> context, IServiceProvider services, ILogger? logger);

    /// <summary>
    /// Runs the validators of the entity type on the target, in order, stopping at the first rejection.
    /// </summary>
    /// <param name="target">The target of the write.</param>
    /// <param name="context">The context of the write.</param>
    /// <param name="services">The services the hooks are resolved from.</param>
    /// <returns>The first rejection, or <see cref="HookResult.Continue"/>.</returns>
    internal ValueTask<HookResult> ValidateAsync(T target, WriteContext<T> context, IServiceProvider services)
        => RunAsync(Binding.Validators, services, hook => hook.Validate(target, context));

    /// <summary>
    /// Runs hooks in order, stopping at the first rejection.
    /// </summary>
    /// <typeparam name="THook">The hook interface of the stage.</typeparam>
    /// <param name="hooks">The hooks of the stage.</param>
    /// <param name="services">The services the hooks are resolved from.</param>
    /// <param name="invoke">Calls one hook.</param>
    /// <returns>The first rejection, or <see cref="HookResult.Continue"/>.</returns>
    private protected static async ValueTask<HookResult> RunAsync<THook>(
        OrderedHooks<THook> hooks,
        IServiceProvider services,
        Func<THook, ValueTask<HookResult>> invoke)
    {
        foreach (var hook in hooks.Resolve(services))
        {
            var result = await invoke(hook).ConfigureAwait(false);
            if (result.IsRejected)
            {
                return result;
            }
        }

        return HookResult.Continue;
    }

    /// <summary>
    /// Nests wrappers around a step; the first in order is the outermost.
    /// </summary>
    /// <typeparam name="THook">The wrapper interface of the stage.</typeparam>
    /// <param name="hooks">The wrappers of the stage.</param>
    /// <param name="services">The services the wrappers are resolved from.</param>
    /// <param name="around">Calls one wrapper with the step it wraps.</param>
    /// <param name="innermost">The step that stages the change.</param>
    /// <returns>The outermost step.</returns>
    private protected static WriteStep Nest<THook>(
        OrderedHooks<THook> hooks,
        IServiceProvider services,
        Func<THook, WriteStep, ValueTask<HookResult>> around,
        WriteStep innermost)
    {
        var step = innermost;
        foreach (var wrapper in hooks.Resolve(services).Reverse())
        {
            var next = step;
            step = () => around(wrapper, next);
        }

        return step;
    }

    /// <summary>
    /// Runs after-commit hooks in order; a hook that fails, or cannot be resolved, is logged and the next one runs.
    /// </summary>
    /// <typeparam name="THook">The hook interface of the stage.</typeparam>
    /// <param name="hooks">The hooks of the stage.</param>
    /// <param name="services">The services the hooks are resolved from.</param>
    /// <param name="invoke">Calls one hook.</param>
    /// <param name="logger">Where failures are logged, if anywhere.</param>
    /// <returns>A task that completes when every hook has run.</returns>
    private protected static async Task RunCommittedAsync<THook>(
        OrderedHooks<THook> hooks,
        IServiceProvider services,
        Func<THook, ValueTask> invoke,
        ILogger? logger)
    {
        if (hooks.Count == 0)
        {
            return;
        }

        foreach (var (hookType, resolve) in hooks.Entries)
        {
            try
            {
                // Resolving is inside the try: a hook that cannot be constructed must not undo a committed write.
                await invoke(resolve(services)).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // The write has committed; a failing side effect must not change the response.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                if (logger is not null)
                {
                    Log.AfterCommitHookFailed(logger, exception, hookType.Name, typeof(T).Name);
                }
            }
        }
    }
}
