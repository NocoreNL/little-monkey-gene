namespace LittleMonkeyGene.Generators;

/// <summary>
/// A database context marked for API generation, read once: every output of the context is written from it.
/// </summary>
/// <param name="Namespace">The namespace of the context, or <see langword="null"/> for the global namespace.</param>
/// <param name="Name">The name generated classes and methods start with: the context class name, prefixed with the names of the types it is nested in (<c>Outer_ShopContext</c>).</param>
/// <param name="Type">The fully qualified name of the context.</param>
/// <param name="IsPublic">Whether the context and every type it is nested in are public.</param>
/// <param name="Entities">The entities the context exposes, one per entity type, ordered by set name.</param>
/// <param name="ConfiguresApi">Whether the context implements <c>IConfigureApi</c> for itself, so the generated model calls its <c>ConfigureApi</c>.</param>
internal sealed record ContextModel(
    string? Namespace,
    string Name,
    string Type,
    bool IsPublic,
    EquatableArray<EntityModel> Entities,
    bool ConfiguresApi);
