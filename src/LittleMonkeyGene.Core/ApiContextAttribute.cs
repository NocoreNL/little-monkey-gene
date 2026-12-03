namespace LittleMonkeyGene;

/// <summary>
/// Marks a database context whose entity sets are exposed through the API and for which hook wiring is generated.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ApiContextAttribute : Attribute;
