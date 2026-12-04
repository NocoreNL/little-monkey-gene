using LittleMonkeyGene.Generators;

namespace LittleMonkeyGene.OData.Generators;

/// <summary>
/// A database context marked for API generation, as the OData generator sees it.
/// </summary>
/// <param name="Namespace">The namespace of the context, or <see langword="null"/> for the global namespace.</param>
/// <param name="Name">The name generated classes and methods start with: the context class name, prefixed with the names of the types it is nested in (<c>Outer_ShopContext</c>).</param>
/// <param name="Type">The fully qualified name of the context.</param>
/// <param name="IsPublic">Whether the context is public, which makes the generated class public.</param>
/// <param name="Entities">The exposed entities, ordered by set name.</param>
internal sealed record ODataContextModel(
    string? Namespace,
    string Name,
    string Type,
    bool IsPublic,
    EquatableArray<ODataEntityModel> Entities);
