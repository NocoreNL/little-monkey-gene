namespace LittleMonkeyGene.Generators;

/// <summary>
/// A database context marked for API generation.
/// </summary>
internal sealed record ContextModel(
    string? Namespace,
    string Name,
    string Type,
    bool IsPublic,
    EquatableArray<EntityModel> Entities);
