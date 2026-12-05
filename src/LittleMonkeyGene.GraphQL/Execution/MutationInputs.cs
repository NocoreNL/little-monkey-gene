using HotChocolate.Language;

namespace LittleMonkeyGene;

/// <summary>
/// Reads the <c>input</c> argument of a mutation: the object itself, the entity's key from its key fields, and the
/// concurrency token from its <c>concurrencyToken</c> field. A variable's value arrives as a literal too.
/// </summary>
internal static class MutationInputs
{
    /// <summary>
    /// The argument of a mutation that holds its input object.
    /// </summary>
    internal const string Argument = "input";

    /// <summary>
    /// Gives the input argument as the object it must be.
    /// </summary>
    /// <param name="entity">The entity type of the mutation, which must be given.</param>
    /// <param name="input">The argument's literal.</param>
    /// <param name="typeName">The name of the input type, named in the message.</param>
    /// <returns>The object.</returns>
    /// <exception cref="GraphQLBadRequestException">The argument is not an object.</exception>
    internal static ObjectValueNode Object(GraphQLSchemaModel.Entity entity, IValueNode input, string typeName)
    {
        ArgumentNullException.ThrowIfNull(entity);
        return input as ObjectValueNode
            ?? throw new GraphQLBadRequestException($"The argument '{Argument}' must be an object of {typeName}.");
    }

    /// <summary>
    /// Reads the key fields of an input object, in the order of <see cref="GraphQLSchemaModel.Entity.Keys"/>, each
    /// with <see cref="InputLiterals.Read"/>.
    /// </summary>
    /// <param name="entity">The entity type of the mutation.</param>
    /// <param name="input">The input object.</param>
    /// <returns>The key properties with their values; the descriptors convert them to the properties' types.</returns>
    /// <exception cref="GraphQLBadRequestException">A key field is missing, null or not a value of its type.</exception>
    internal static IReadOnlyList<(IGraphQLProperty Property, object? Value)> Key(GraphQLSchemaModel.Entity entity, ObjectValueNode input)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(input);
        var key = new List<(IGraphQLProperty, object?)>(entity.Keys.Count);
        foreach (var scalar in entity.Keys)
        {
            var literal = input.Fields.FirstOrDefault(f => f.Name.Value == scalar.FieldName)?.Value;
            if (literal is null or NullValueNode)
            {
                throw new GraphQLBadRequestException($"The key field '{scalar.FieldName}' of {entity.TypeName} is required.");
            }

            key.Add((scalar.Descriptor, InputLiterals.Read(entity, scalar, literal)));
        }

        return key;
    }

    /// <summary>
    /// Reads the <c>concurrencyToken</c> field of an input object.
    /// </summary>
    /// <param name="input">The input object.</param>
    /// <returns>The token; <see langword="null"/> when the field is left out or <c>null</c>.</returns>
    /// <exception cref="GraphQLBadRequestException">The field holds something other than a token this service issued.</exception>
    internal static ConcurrencyToken? Token(ObjectValueNode input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var literal = input.Fields.FirstOrDefault(f => f.Name.Value == GraphQLNames.ConcurrencyToken)?.Value;
        return literal switch
        {
            null or NullValueNode => null,
            StringValueNode s when ConcurrencyToken.TryParse(s.Value, out var token) => token,
            _ => throw new GraphQLBadRequestException($"The {GraphQLNames.ConcurrencyToken} is not a token this service issued."),
        };
    }
}
