using Microsoft.OData;
using Microsoft.OData.Edm;
using Microsoft.OData.UriParser;

namespace LittleMonkeyGene;

/// <summary>
/// Reads the arguments of an operation as the operation table's <see cref="OperationEntry.CreateArgs"/> takes them: by
/// the member names of the arguments record, each value converted to the parameter's CLR type. Enums are taken by
/// member name or number, records are made through their <see cref="RecordEntry"/>, and collections become a list of
/// their converted elements. A missing, <see langword="null"/> or ill-typed value of a required parameter is refused
/// here, with the parameter's name in the EDM, so that the operation never sees it.
/// </summary>
internal static class OperationArguments
{
    private static readonly ODataPayloadValueConverter Converter = new();

    /// <summary>
    /// Reads the arguments of a function from its segment in the URL: inline literals, and parameter aliases defined
    /// in the query string.
    /// </summary>
    /// <param name="operation">The operation the segment resolved to.</param>
    /// <param name="segment">The <see cref="OperationSegment"/> or <see cref="OperationImportSegment"/>.</param>
    /// <param name="parser">The request's parser, which holds the parameter aliases.</param>
    /// <returns>The values by member name of the arguments record.</returns>
    /// <exception cref="ODataRequestException">A parameter is missing, not defined or not valid (<c>400</c>).</exception>
    internal static IReadOnlyDictionary<string, object?> FromUrl(ODataOperation operation, ODataPathSegment segment, ODataUriParser parser)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(parser);
        var parameters = segment switch
        {
            OperationSegment s => s.Parameters,
            OperationImportSegment s => s.Parameters,
            _ => throw new ArgumentException($"The segment '{segment?.Identifier}' is not an operation.", nameof(segment)),
        };
        var given = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var parameter in parameters)
        {
            given[parameter.Name] = Literal(parameter.Value, parser);
        }

        return Values(operation, given);
    }

    /// <summary>
    /// Builds the arguments record of an operation from the values read for it, turning a refusal of the table's
    /// factory into a <c>400</c>.
    /// </summary>
    /// <param name="operation">The operation.</param>
    /// <param name="values">The values by member name of the arguments record.</param>
    /// <returns>The arguments record.</returns>
    /// <exception cref="ODataRequestException">The factory refused the values (<c>400</c>).</exception>
    internal static object CreateArgs(ODataOperation operation, IReadOnlyDictionary<string, object?> values)
    {
        ArgumentNullException.ThrowIfNull(operation);
        try
        {
            return operation.Entry.CreateArgs(values);
        }
        catch (ArgumentException e)
        {
            throw ODataRequestException.BadRequest(e.Message, e);
        }
    }

    /// <summary>
    /// Gives the value of a parameter as the URI parser left it: a constant, a converted constant, a collection of
    /// constants, or the value of the alias it names.
    /// </summary>
    private static object? Literal(object? value, ODataUriParser parser)
    {
        while (true)
        {
            switch (value)
            {
                case ConvertNode convert:
                    value = convert.Source;
                    break;
                case ParameterAliasNode alias:
                    value = Aliased(alias.Alias, parser);
                    break;
                case ParameterAliasCollectionNode alias:
                    value = Aliased(alias.Alias, parser);
                    break;
                case ConstantNode constant:
                    return constant.Value;
                case ResourceConstantNode resource:
                    return new ODataResourceValue
                    {
                        Properties = [.. resource.Properties.Select(p => new ODataProperty { Name = p.Key, Value = Literal(p.Value, parser) })],
                    };
                case CollectionConstantNode collection:
                    return new ODataCollectionValue { Items = [.. collection.Items.Select(item => Literal(item, parser))] };
                case SingleValueNode or CollectionNode:
                    throw ODataRequestException.BadRequest("A parameter value must be a literal or a parameter alias.");
                default:
                    return value;
            }
        }
    }

    /// <summary>
    /// Gives the node of a parameter alias. An alias the query string does not define is left without a value by the
    /// parser; it must not become a null argument.
    /// </summary>
    private static QueryNode Aliased(string alias, ODataUriParser parser)
        => parser.ParameterAliasNodes is not null && parser.ParameterAliasNodes.TryGetValue(alias, out var aliased) && aliased is not null
            ? aliased
            : throw ODataRequestException.BadRequest($"The parameter alias {alias} is not defined.");

    private static Dictionary<string, object?> Values(ODataOperation operation, Dictionary<string, object?> given)
    {
        // The EDM parameters after the binding parameter are the table's, in the same order, with camel-cased names.
        var edmParameters = operation.Edm.Parameters.Skip(operation.Edm.IsBound ? 1 : 0).ToList();
        var entries = operation.Entry.Parameters;
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var edm = edmParameters[i];
            given.TryGetValue(edm.Name, out var value);
            var converted = Convert(operation, edm.Name, new Shape(entry.ClrType, entry.IsNullable, entry.IsCollection, entry.RecordType), edm.Type, value);
            if (converted is not null)
            {
                values[entry.Name] = converted;
            }
        }

        return values;
    }

    private static object? Convert(ODataOperation operation, string name, Shape shape, IEdmTypeReference type, object? value)
    {
        if (value is null or ODataNullValue)
        {
            return shape.IsNullable
                ? null
                : throw ODataRequestException.BadRequest($"The parameter {name} of {operation.Entry.Name} is required.");
        }

        if (shape.IsCollection)
        {
            if (value is not ODataCollectionValue collection || !type.IsCollection())
            {
                throw Invalid(name, type, value);
            }

            // The table's nullability is the collection's; its elements are taken as non-nullable, value and
            // reference types alike.
            if (collection.Items.Any(item => item is null or ODataNullValue))
            {
                throw ODataRequestException.BadRequest($"The parameter {name} of {operation.Entry.Name} cannot contain null.");
            }

            var element = type.AsCollection().ElementType();
            var single = shape with { IsNullable = false, IsCollection = false };
            return collection.Items.Select(item => Convert(operation, name, single, element, item)).ToList();
        }

        if (shape.RecordType is { } recordType)
        {
            return value is ODataResourceValue resource && type.IsStructured()
                ? Record(operation, name, recordType, type.AsStructured().StructuredDefinition(), resource)
                : throw Invalid(name, type, value);
        }

        if (type.IsPrimitive())
        {
            try
            {
                // The conversion a body reader would have made, from the literal's EDM type to the parameter's.
                value = Converter.ConvertFromPayloadValue(value, type);
            }
            catch (Exception e) when (e is ODataException or FormatException or InvalidCastException or OverflowException)
            {
                throw ODataRequestException.BadRequest(InvalidMessage(name, type, value), e);
            }
        }

        return ValueConverter.TryConvert(value, shape.ClrType, out var converted) && converted is not null
            ? converted
            : throw Invalid(name, type, value);
    }

    private static object Record(ODataOperation operation, string name, Type recordType, IEdmStructuredType edmType, ODataResourceValue resource)
    {
        var record = operation.Entry.Records.FirstOrDefault(r => r.ClrType == recordType)
            ?? throw new InvalidOperationException($"The operation {operation.Entry.Name} has no record entry for {recordType.Name}.");
        var given = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var property in resource.Properties ?? [])
        {
            if (record.Members.All(m => !string.Equals(m.Name, property.Name, StringComparison.Ordinal)))
            {
                throw ODataRequestException.BadRequest($"The parameter {name} has no member {property.Name}.");
            }

            given[property.Name] = property.Value;
        }

        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var member in record.Members)
        {
            var memberType = edmType.FindProperty(member.Name)?.Type
                ?? throw new InvalidOperationException($"The complex type of {recordType.Name} has no property {member.Name}.");
            given.TryGetValue(member.Name, out var value);
            var converted = Convert(
                operation,
                member.Name,
                new Shape(member.ClrType, member.IsNullable, member.IsCollection, member.RecordType),
                memberType,
                value);
            if (converted is not null)
            {
                values[member.Name] = converted;
            }
        }

        try
        {
            return record.CreateRecord(values, operation.Entry.Name);
        }
        catch (ArgumentException e)
        {
            throw ODataRequestException.BadRequest(e.Message, e);
        }
    }

    private static ODataRequestException Invalid(string name, IEdmTypeReference type, object value)
        => ODataRequestException.BadRequest(InvalidMessage(name, type, value));

    private static string InvalidMessage(string name, IEdmTypeReference type, object value)
        => $"The value '{Excerpt.Of(value)}' is not valid for parameter '{name}' of type {type.FullName()}.";

    /// <summary>
    /// What a parameter or a record member takes: a <see cref="ParameterEntry"/> or a <see cref="RecordMember"/>.
    /// </summary>
    private readonly record struct Shape(Type ClrType, bool IsNullable, bool IsCollection, Type? RecordType);
}
