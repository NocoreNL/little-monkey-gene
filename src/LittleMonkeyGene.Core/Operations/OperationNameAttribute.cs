namespace LittleMonkeyGene;

/// <summary>
/// Names an operation class when the name it is exposed under is not the name of the class.
/// </summary>
/// <param name="name">The name the operation is exposed under.</param>
[AttributeUsage(AttributeTargets.Class)]
public sealed class OperationNameAttribute(string name) : Attribute
{
    /// <summary>
    /// Gets the name the operation is exposed under.
    /// </summary>
    public string Name { get; } = name;
}
