namespace LittleMonkeyGene;

/// <summary>
/// The OData adapter's protocol for Core's entity sets: a value as the OData library gives it (a parsed literal or a
/// value read from a body) converts with <see cref="ValueConverter"/>, and a refusal is an
/// <see cref="ODataRequestException"/>, which the request handler answers with <c>400 Bad Request</c>.
/// </summary>
internal sealed class ODataProtocol : AdapterProtocol
{
    /// <summary>
    /// The protocol every entity set of the OData adapter is built with.
    /// </summary>
    internal static readonly ODataProtocol Instance = new();

    private ODataProtocol()
    {
    }

    /// <inheritdoc/>
    internal override bool TryConvert(object? value, Type target, out object? result)
        => ValueConverter.TryConvert(value, target, out result);

    /// <inheritdoc/>
    internal override Exception BadValue(string message) => ODataRequestException.BadRequest(message);

    /// <inheritdoc/>
    internal override Exception NotACollection(string navigation)
        => ODataRequestException.BadRequest($"$filter: the navigation '{navigation}' leads to a single entity, not a collection.");
}
