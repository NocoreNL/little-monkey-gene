namespace LittleMonkeyGene;

/// <summary>
/// The non-generic face of the hooks of one kind of write on an entity: insert, update or delete. The generic work
/// happens in <see cref="WriteHooks{T}"/>.
/// </summary>
internal abstract class WriteHooks
{
    /// <summary>
    /// Gets a value indicating whether any hook is registered in any of the four stages.
    /// </summary>
    internal abstract bool Any { get; }

    /// <summary>
    /// Gets a value indicating whether a step is registered: a before-step or a wrapper.
    /// </summary>
    internal abstract bool HasSteps { get; }

    /// <summary>
    /// Gets the class of the first registered hook, looking at the before-steps, then the wrappers, then the
    /// after-steps and then the after-commit hooks; <see langword="null"/> when there is none.
    /// </summary>
    internal abstract Type? FirstHookType { get; }
}
