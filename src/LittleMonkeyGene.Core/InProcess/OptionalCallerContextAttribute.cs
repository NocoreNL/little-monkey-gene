namespace LittleMonkeyGene;

/// <summary>
/// Marks a caller context class as optional: when the caller passes no value of its type, the class is skipped
/// instead of failing the operation. Without this attribute a class is required.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class OptionalCallerContextAttribute : Attribute
{
}
