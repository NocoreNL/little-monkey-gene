namespace LittleMonkeyGene.Generators;

/// <summary>
/// A hook class: its fully qualified name, its order, the hook interfaces it implements, the entity types for which it
/// declares a scope, and the contexts it is limited to (<see cref="ModelReader.Contexts"/>; empty for every context).
/// </summary>
internal sealed record HookModel(
    string Type,
    int Order,
    EquatableArray<HookImplementation> Implementations,
    EquatableArray<string> ScopedFor,
    EquatableArray<string> Contexts);
