using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// The hooks of one kind of write on an entity, by stage, stored as delegates. A hook class registered for a base
/// type of the entity is stored as a delegate that converts the item and the context, so no adapter class is needed.
/// </summary>
/// <typeparam name="T">The entity type.</typeparam>
internal sealed class WriteHooks<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T> : WriteHooks
    where T : class
{
    /// <summary>
    /// Gets the steps that run before the change is staged.
    /// </summary>
    internal OrderedHooks<WriteHook<T>> Before { get; } = new();

    /// <summary>
    /// Gets the wrappers around the staging of the change.
    /// </summary>
    internal OrderedHooks<WrapHook<T>> Around { get; } = new();

    /// <summary>
    /// Gets the steps that run after the change is saved, inside the transaction.
    /// </summary>
    internal OrderedHooks<WriteHook<T>> After { get; } = new();

    /// <summary>
    /// Gets the side effects that run once the write has committed.
    /// </summary>
    internal OrderedHooks<CommittedHook<T>> Committed { get; } = new();

    /// <inheritdoc/>
    internal override bool Any => Before.Count + Around.Count + After.Count + Committed.Count > 0;

    /// <inheritdoc/>
    internal override bool HasSteps => Before.Count + Around.Count > 0;

    /// <inheritdoc/>
    internal override Type? FirstHookType
        => FirstOf(Before.Entries) ?? FirstOf(Around.Entries) ?? FirstOf(After.Entries) ?? FirstOf(Committed.Entries);

    /// <summary>
    /// Runs hooks in order, stopping at the first rejection. Each hook is resolved just before it runs, so a
    /// rejection stops the resolution of the hooks after it.
    /// </summary>
    /// <param name="hooks">The hooks of the stage.</param>
    /// <param name="target">The target of the write.</param>
    /// <param name="context">The context of the write.</param>
    /// <param name="services">The services the hooks are resolved from.</param>
    /// <returns>The first rejection, or <see cref="HookResult.Continue"/>.</returns>
    internal static async ValueTask<HookResult> RunAsync(
        OrderedHooks<WriteHook<T>> hooks,
        T target,
        WriteContext<T> context,
        IServiceProvider services)
    {
        foreach (var hook in hooks.Resolve(services))
        {
            var result = await hook(target, context).ConfigureAwait(false);
            if (result.IsRejected)
            {
                return result;
            }
        }

        return HookResult.Continue;
    }

    /// <summary>
    /// Runs the before-steps of the write, in order, stopping at the first rejection.
    /// </summary>
    /// <param name="target">The target of the write.</param>
    /// <param name="context">The context of the write.</param>
    /// <param name="services">The services the hooks are resolved from.</param>
    /// <returns>The first rejection, or <see cref="HookResult.Continue"/>.</returns>
    internal ValueTask<HookResult> BeforeAsync(T target, WriteContext<T> context, IServiceProvider services)
        => RunAsync(Before, target, context, services);

    /// <summary>
    /// Nests the wrappers around a step; the first in order is the outermost. Every wrapper is resolved before the
    /// outermost runs.
    /// </summary>
    /// <param name="target">The target of the write.</param>
    /// <param name="context">The context of the write.</param>
    /// <param name="services">The services the wrappers are resolved from.</param>
    /// <param name="innermost">The step that stages the change.</param>
    /// <returns>The outermost step.</returns>
    internal WriteStep Wrap(T target, WriteContext<T> context, IServiceProvider services, WriteStep innermost)
    {
        var step = innermost;
        foreach (var wrapper in Around.Resolve(services).Reverse())
        {
            var next = step;
            step = () => wrapper(target, context, next);
        }

        return step;
    }

    /// <summary>
    /// Runs the after-steps of the write, inside the transaction, in order, stopping at the first rejection.
    /// </summary>
    /// <param name="target">The target of the write.</param>
    /// <param name="context">The context of the write.</param>
    /// <param name="services">The services the hooks are resolved from.</param>
    /// <returns>The first rejection, or <see cref="HookResult.Continue"/>.</returns>
    internal ValueTask<HookResult> AfterAsync(T target, WriteContext<T> context, IServiceProvider services)
        => RunAsync(After, target, context, services);

    /// <summary>
    /// Runs the after-commit hooks in order, outside the transaction; a hook that fails, or cannot be resolved, is
    /// logged and the next one runs.
    /// </summary>
    /// <param name="target">The written entity.</param>
    /// <param name="context">The context of the write.</param>
    /// <param name="services">The services the hooks are resolved from.</param>
    /// <param name="logger">Where failures are logged, if anywhere.</param>
    /// <returns>A task that completes when every hook has run.</returns>
    internal async Task CommittedAsync(T target, WriteContext<T> context, IServiceProvider services, ILogger? logger)
    {
        if (Committed.Count == 0)
        {
            return;
        }

        foreach (var (hookType, resolve) in Committed.Entries)
        {
            try
            {
                // Resolving is inside the try: a hook that cannot be constructed must not undo a committed write.
                await resolve(services)(target, context).ConfigureAwait(false);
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

    /// <summary>
    /// Gets the class of the first hook of a stage.
    /// </summary>
    /// <typeparam name="THook">The delegate type the stage stores.</typeparam>
    /// <param name="entries">The entries of the stage, in run order.</param>
    /// <returns>The first hook's class, or <see langword="null"/> when the stage is empty.</returns>
    private static Type? FirstOf<THook>(IEnumerable<(Type HookType, Func<IServiceProvider, THook> Resolve)> entries)
        => entries.Select(static entry => entry.HookType).FirstOrDefault();
}
