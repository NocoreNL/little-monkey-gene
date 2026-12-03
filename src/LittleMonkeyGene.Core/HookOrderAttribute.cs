namespace LittleMonkeyGene;

/// <summary>
/// Sets the position of a step or wrapper among the hooks of the same stage. Lower values run earlier; the default is zero.
/// </summary>
/// <param name="order">The position; lower runs earlier.</param>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class HookOrderAttribute(int order) : Attribute
{
    /// <summary>
    /// Gets the position; lower runs earlier.
    /// </summary>
    public int Order { get; } = order;
}
