namespace LittleMonkeyGene.Generators;

/// <summary>
/// Tells whether a class limited with <c>IForContext&lt;TContext&gt;</c> applies to a context. The emitter and every
/// analyzer ask this one rule, so that what is wired and what is checked cannot drift apart.
/// </summary>
internal static class ContextLimits
{
    /// <summary>
    /// Tells whether a class applies to a context: it names no context, which means every context, or it names this
    /// one.
    /// </summary>
    /// <param name="contexts">The contexts the class is limited to, as <see cref="ModelReader.Contexts"/> reads them.</param>
    /// <param name="context">The fully qualified name of the context, with <c>global::</c>.</param>
    /// <returns>Whether the class applies to the context.</returns>
    internal static bool Applies(EquatableArray<string> contexts, string context)
        => contexts.Count == 0 || contexts.Contains(context);
}
