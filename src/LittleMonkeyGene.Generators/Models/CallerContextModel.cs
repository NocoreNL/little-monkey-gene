namespace LittleMonkeyGene.Generators;

/// <summary>
/// A caller context class: its fully qualified name, the value types it implements <c>ICallerContext</c> for, and
/// which of those are not public, and whether it is optional.
/// </summary>
internal sealed record CallerContextModel(string Type, EquatableArray<string> ValueTypes, EquatableArray<string> NonPublicValueTypes, bool Optional);
