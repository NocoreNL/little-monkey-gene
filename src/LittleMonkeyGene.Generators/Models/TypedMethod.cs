namespace LittleMonkeyGene.Generators;

/// <summary>
/// The typed in-process method the generator writes for an operation, as far as C# tells two methods apart: its name
/// and its parameters after the <c>this ApiCaller&lt;TContext&gt; caller</c> receiver, which every method of a context
/// shares.
/// </summary>
/// <param name="Name">The method name: <c>{Name}</c> for a composable function, <c>{Name}Async</c> otherwise.</param>
/// <param name="ComposedType">The entity type a composable function's query yields, or <see langword="null"/>.</param>
/// <param name="Parameters">The parameters after the receiver, in order.</param>
internal sealed record TypedMethod(string Name, string? ComposedType, EquatableArray<TypedParameter> Parameters)
{
    /// <summary>
    /// Tells whether two methods would collide: C# rejects them as duplicates, or a call that omits optional arguments
    /// cannot choose between them. That is when the names are equal and the parameter lists are identical after the
    /// optional parameters are removed. This covers one list that is the other plus optional parameters only: the
    /// generator puts the required parameters first and makes a parameter optional by its type, so their required
    /// parameters are the same.
    /// </summary>
    /// <param name="other">The other method.</param>
    /// <returns><see langword="true"/> when the methods collide.</returns>
    internal bool CollidesWith(TypedMethod other)
    {
        if (!string.Equals(Name, other.Name, StringComparison.Ordinal))
        {
            return false;
        }

        return Required(this).SequenceEqual(Required(other), StringComparer.Ordinal);
    }

    private static IEnumerable<string> Required(TypedMethod method)
        => method.Parameters.Where(static p => p.Default is null).Select(static p => p.Type);
}
