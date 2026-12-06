using HotChocolate.Language;

namespace LittleMonkeyGene;

/// <summary>
/// Reads the <c>input</c> argument of a mutation: the object itself, the entity's key from its key fields, an update's
/// new values from its other fields, and the concurrency token from its <c>concurrencyToken</c> field. A variable's
/// value arrives as a literal too; Hot Chocolate leaves out a field whose variable was not provided, so it is absent.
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
    /// with <see cref="InputLiterals.Read"/> and converted once to its property's type.
    /// </summary>
    /// <param name="entity">The entity type of the mutation.</param>
    /// <param name="input">The input object.</param>
    /// <returns>The key properties with their values, each of its property's type.</returns>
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

            key.Add((scalar.Descriptor, scalar.Descriptor.ClrValue(InputLiterals.Read(entity, scalar, literal))));
        }

        return key;
    }

    /// <summary>
    /// Reads the fields of an update's input object that set properties, each with <see cref="InputLiterals.Read"/>:
    /// only the fields the input holds, as a field left out is a property the update does not change. The key fields
    /// and, when the entity type has concurrency, <c>concurrencyToken</c> are skipped, as they name the entity rather
    /// than change it; on an entity type without concurrency, a field of that name is an ordinary property.
    /// </summary>
    /// <param name="entity">The entity type of the mutation, which <see cref="GraphQLSchemaModel.Entity.CanUpdate"/>.</param>
    /// <param name="input">The input object.</param>
    /// <returns>The update input properties with their new values; the descriptors convert them to the properties' types.</returns>
    /// <exception cref="GraphQLBadRequestException">
    /// A field is not a field of the update input type, is <c>null</c> for a property that cannot be null, or is not a
    /// value of its type.
    /// </exception>
    internal static IReadOnlyList<(IGraphQLProperty Property, object? Value)> Values(GraphQLSchemaModel.Entity entity, ObjectValueNode input)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(input);
        var values = new List<(IGraphQLProperty, object?)>();
        foreach (var field in input.Fields)
        {
            var name = field.Name.Value;

            // Only an entity type with concurrency has the token field; on any other, a property may have its name.
            if ((entity.HasConcurrency && name == GraphQLNames.ConcurrencyToken) || entity.Keys.Any(k => k.FieldName == name))
            {
                continue;
            }

            var scalar = entity.UpdateInputs.FirstOrDefault(s => s.FieldName == name)
                ?? throw new GraphQLBadRequestException($"The field '{name}' is not a field of {entity.UpdateInputTypeName}.");
            if (field.Value is NullValueNode && !scalar.IsNullable)
            {
                throw new GraphQLBadRequestException($"The property '{scalar.FieldName}' of {entity.TypeName} cannot be null.");
            }

            values.Add((scalar.Descriptor, InputLiterals.Read(entity, scalar, field.Value)));
        }

        return values;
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
