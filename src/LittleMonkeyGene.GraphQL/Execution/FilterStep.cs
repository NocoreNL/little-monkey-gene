namespace LittleMonkeyGene;

/// <summary>
/// What one field of a filter object is: the classification both walks of a <c>where</c> argument switch over.
/// </summary>
internal abstract record FilterStep
{
    private FilterStep()
    {
    }

    /// <summary>
    /// <c>eq</c> or <c>neq</c> on a reference, which compares the reference with null or with a filter.
    /// </summary>
    internal sealed record ReferenceCompare : FilterStep;

    /// <summary>
    /// A field with a null value, which is no condition.
    /// </summary>
    internal sealed record Skip : FilterStep;

    /// <summary>
    /// <c>and</c> or <c>or</c>.
    /// </summary>
    /// <param name="And">Whether the field is <c>and</c>; otherwise it is <c>or</c>.</param>
    internal sealed record Logical(bool And) : FilterStep;

    /// <summary>
    /// A scalar property's operations.
    /// </summary>
    /// <param name="Property">The property in the schema model.</param>
    internal sealed record Scalar(GraphQLSchemaModel.Scalar Property) : FilterStep;

    /// <summary>
    /// A navigation's condition.
    /// </summary>
    /// <param name="Member">The navigation in the schema model.</param>
    internal sealed record Navigation(GraphQLSchemaModel.Navigation Member) : FilterStep;

    /// <summary>
    /// A field the filter type does not have.
    /// </summary>
    /// <param name="TypeName">The name of the filter type, for the error.</param>
    internal sealed record Unknown(string TypeName) : FilterStep;
}
