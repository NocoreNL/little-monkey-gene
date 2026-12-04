namespace LittleMonkeyGene.Generators.Tables;

/// <summary>
/// A database context marked for API generation, as a descriptor table sees it.
/// </summary>
/// <param name="Namespace">The namespace of the context, or <see langword="null"/> for the global namespace.</param>
/// <param name="ContextName">The name generated classes and methods start with: the context class name, prefixed with the names of the types it is nested in (<c>Outer_ShopContext</c>).</param>
/// <param name="ContextFullName">The fully qualified name of the context.</param>
/// <param name="IsPublic">Whether the context is public, which makes the generated class public.</param>
/// <param name="Entities">The exposed entities, ordered by set name.</param>
internal sealed record EntityTableModel(
    string? Namespace,
    string ContextName,
    string ContextFullName,
    bool IsPublic,
    EquatableArray<EntityModel> Entities);
