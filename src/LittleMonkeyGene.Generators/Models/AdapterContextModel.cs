namespace LittleMonkeyGene.Generators;

/// <summary>
/// What an adapter's registration method needs of a marked context: its names only, so that an edit to an entity
/// leaves the adapter outputs cached.
/// </summary>
/// <param name="Namespace">The namespace of the context, or <see langword="null"/> for the global namespace.</param>
/// <param name="ContextName">The name generated classes and methods start with: the context class name, prefixed with the names of the types it is nested in (<c>Outer_ShopContext</c>).</param>
/// <param name="ContextFullName">The fully qualified name of the context.</param>
/// <param name="IsPublic">Whether the context and every type it is nested in are public, which makes the generated class public.</param>
internal sealed record AdapterContextModel(
    string? Namespace,
    string ContextName,
    string ContextFullName,
    bool IsPublic)
{
    /// <summary>
    /// Takes the names of a context from its model.
    /// </summary>
    /// <param name="context">The model of the context.</param>
    /// <returns>The adapter's view of the context.</returns>
    internal static AdapterContextModel Of(ContextModel context)
        => new(context.Namespace, context.Name, context.Type, context.IsPublic);
}
