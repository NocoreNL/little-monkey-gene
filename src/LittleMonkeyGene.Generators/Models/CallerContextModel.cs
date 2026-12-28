namespace LittleMonkeyGene.Generators;

/// <summary>
/// A caller context class: its fully qualified name, the value types it implements <c>ICallerContext</c> for, and
/// which of those are not public, which derive from <c>ClaimsPrincipal</c>, whether it is optional, and the contexts it
/// is limited to (<see cref="ModelReader.Contexts"/>; empty for every context).
/// </summary>
internal sealed record CallerContextModel(
    string Type,
    EquatableArray<string> ValueTypes,
    EquatableArray<string> NonPublicValueTypes,
    EquatableArray<string> PrincipalValueTypes,
    bool Optional,
    EquatableArray<string> Contexts);
