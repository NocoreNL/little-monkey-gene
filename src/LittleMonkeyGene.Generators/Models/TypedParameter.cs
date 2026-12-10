namespace LittleMonkeyGene.Generators;

/// <summary>
/// A parameter of a typed in-process method.
/// </summary>
/// <param name="Type">The fully qualified type, as written in the generated source.</param>
/// <param name="Name">The parameter name.</param>
/// <param name="Default">The default value of an optional parameter, or <see langword="null"/> for a required one.</param>
internal sealed record TypedParameter(string Type, string Name, string? Default)
{
    /// <summary>
    /// Returns the parameter as declared in the generated source.
    /// </summary>
    /// <returns>The declaration, such as <c>object key</c> or <c>… cancellationToken = default</c>.</returns>
    public override string ToString()
        => Default is null ? Type + " " + Name : Type + " " + Name + " = " + Default;
}
