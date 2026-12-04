using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// Turns values from a request into expressions that Entity Framework Core sends as SQL parameters: a member read on a
/// captured closure, never a constant, so that one cached query serves every value.
/// </summary>
internal static class Literals
{
    /// <summary>
    /// Gives a value as the body of <c>() =&gt; value</c>.
    /// </summary>
    /// <typeparam name="TValue">The type of the value.</typeparam>
    /// <param name="value">The value.</param>
    /// <returns>A member read on a closure constant, of type <typeparamref name="TValue"/>.</returns>
    internal static Expression Of<TValue>(TValue value)
    {
        // The compiler captures the parameter in a closure, so the body reads a field of a constant: EF parameterises it.
        Expression<Func<TValue>> holder = () => value;
        return holder.Body;
    }
}
