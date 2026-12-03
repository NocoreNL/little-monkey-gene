namespace LittleMonkeyGene.Generators;

/// <summary>
/// A hook class: its fully qualified name, its order, the hook interfaces it implements, and the entity types for
/// which it declares a scope.
/// </summary>
internal sealed record HookModel(
    string Type,
    int Order,
    EquatableArray<HookImplementation> Implementations,
    EquatableArray<string> ScopedFor);
