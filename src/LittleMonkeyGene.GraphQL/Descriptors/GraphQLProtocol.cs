namespace LittleMonkeyGene;

/// <summary>
/// The GraphQL adapter's protocol for Core's entity sets: a value as Hot Chocolate gives it (an argument, an input field
/// or a cursor's value) converts with <see cref="GraphQLValueConverter"/>, and a refusal is a
/// <see cref="GraphQLBadRequestException"/>, which the resolvers answer as a bad request.
/// </summary>
internal sealed class GraphQLProtocol : AdapterProtocol
{
    /// <summary>
    /// The protocol every entity set of the GraphQL adapter is built with.
    /// </summary>
    internal static readonly GraphQLProtocol Instance = new();

    private GraphQLProtocol()
    {
    }

    /// <inheritdoc/>
    internal override bool TryConvert(object? value, Type target, out object? result)
        => GraphQLValueConverter.TryConvert(value, target, out result);

    /// <inheritdoc/>
    internal override Exception BadValue(string message) => new GraphQLBadRequestException(message);

    /// <inheritdoc/>
    internal override Exception NotACollection(string navigation)
        => new GraphQLBadRequestException($"The navigation '{navigation}' leads to a single entity, not a collection.");
}
