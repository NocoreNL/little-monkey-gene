using HotChocolate.Language;

namespace LittleMonkeyGene;

/// <summary>
/// Reads the <c>input</c> argument of a mutation: the object itself, the entity's key from its key fields, an insert's
/// or an update's values from its other fields, and the concurrency token from its <c>concurrencyToken</c> field. The
/// key reader also reads the key arguments of a lookup and of a function bound to an entity. A variable's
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
    /// <param name="input">The argument's literal.</param>
    /// <param name="typeName">The name of the input type, named in the message.</param>
    /// <returns>The object.</returns>
    /// <exception cref="GraphQLBadRequestException">The argument is not an object.</exception>
    internal static ObjectValueNode Object(IValueNode input, string typeName)
        => input as ObjectValueNode
            ?? throw new GraphQLBadRequestException($"The argument '{Argument}' must be an object of {typeName}.");

    /// <summary>
    /// Gives the fields of an input object by name, for <see cref="Key"/>.
    /// </summary>
    /// <param name="input">The input object.</param>
    /// <returns>The literal of the field with a name, or <see langword="null"/> when the input leaves it out.</returns>
    internal static Func<string, IValueNode?> Field(ObjectValueNode input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return name => input.Fields.FirstOrDefault(f => f.Name.Value == name)?.Value;
    }

    /// <summary>
    /// Gives the message that refuses a missing key field of an input object, for <see cref="Key"/>: the words of the
    /// mutations and the actions, which name the entity type.
    /// </summary>
    /// <param name="entity">The entity type the key belongs to.</param>
    /// <returns>The message for a key field.</returns>
    internal static Func<GraphQLSchemaModel.Scalar, string> KeyFieldRequired(GraphQLSchemaModel.Entity entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        return scalar => $"The key field '{scalar.FieldName}' of {entity.TypeName} is required.";
    }

    /// <summary>
    /// Reads a key, in the order of <see cref="GraphQLSchemaModel.Entity.Keys"/>, each part with
    /// <see cref="InputLiterals.Read"/> and converted once to its property's type: the key fields of a mutation's or an
    /// action's input, or the key arguments of a lookup or of a function bound to an entity.
    /// </summary>
    /// <param name="entity">The entity type the key belongs to.</param>
    /// <param name="field">Gives the literal of a key field or argument by name, <see langword="null"/> when absent.</param>
    /// <param name="required">Gives the message that refuses a key field or argument that is missing or null.</param>
    /// <returns>The key properties with their values, each of its property's type.</returns>
    /// <exception cref="GraphQLBadRequestException">A key field is missing, null or not a value of its type.</exception>
    internal static IReadOnlyList<(EntityProperty Property, object? Value)> Key(
        GraphQLSchemaModel.Entity entity,
        Func<string, IValueNode?> field,
        Func<GraphQLSchemaModel.Scalar, string> required)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(required);
        var key = new List<(EntityProperty, object?)>(entity.Keys.Count);
        foreach (var scalar in entity.Keys)
        {
            var literal = field(scalar.FieldName);
            if (literal is null or NullValueNode)
            {
                throw new GraphQLBadRequestException(required(scalar));
            }

            key.Add((scalar.Descriptor, scalar.Descriptor.ClrValue(InputLiterals.Read(entity, scalar, literal))));
        }

        return key;
    }

    /// <summary>
    /// Reads the fields of an insert's input object, each with <see cref="InputLiterals.Read"/>: only the fields the
    /// input holds, as a field left out is a property the entity's constructor sets. Nothing is skipped: the key fields
    /// of a key that is not generated are values of the new entity, and so is a property named <c>concurrencyToken</c>,
    /// which only an entity type without concurrency can have among its insert inputs.
    /// </summary>
    /// <param name="entity">The entity type of the mutation, which <see cref="GraphQLSchemaModel.Entity.CanInsert"/>.</param>
    /// <param name="input">The input object.</param>
    /// <returns>The insert input properties with their values; the descriptors convert them to the properties' types.</returns>
    /// <exception cref="GraphQLBadRequestException">
    /// A field is not a field of the insert input type, is <c>null</c> for a property that cannot be null, or is not a
    /// value of its type.
    /// </exception>
    internal static IReadOnlyList<(EntityProperty Property, object? Value)> InsertValues(GraphQLSchemaModel.Entity entity, ObjectValueNode input)
    {
        ArgumentNullException.ThrowIfNull(entity);
        return Read(entity, input, entity.InsertInputs, entity.InsertInputTypeName, skipKeyAndToken: false);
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
    internal static IReadOnlyList<(EntityProperty Property, object? Value)> Values(GraphQLSchemaModel.Entity entity, ObjectValueNode input)
    {
        ArgumentNullException.ThrowIfNull(entity);
        return Read(entity, input, entity.UpdateInputs, entity.UpdateInputTypeName, skipKeyAndToken: true);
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

    /// <summary>
    /// Reads the fields of an input object as the properties they set, refusing a field that is not one of the input
    /// scalars and <c>null</c> for a property that cannot be null.
    /// </summary>
    /// <param name="entity">The entity type of the mutation.</param>
    /// <param name="input">The input object.</param>
    /// <param name="scalars">The input type's scalars, which the fields must be.</param>
    /// <param name="typeName">The name of the input type, named in the message.</param>
    /// <param name="skipKeyAndToken">
    /// Whether the key fields and, when the entity type has concurrency, <c>concurrencyToken</c> name the entity rather
    /// than set a property, and are skipped.
    /// </param>
    /// <returns>The properties with their values, in the order of the fields.</returns>
    private static List<(EntityProperty Property, object? Value)> Read(
        GraphQLSchemaModel.Entity entity,
        ObjectValueNode input,
        IReadOnlyList<GraphQLSchemaModel.Scalar> scalars,
        string typeName,
        bool skipKeyAndToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var values = new List<(EntityProperty, object?)>();
        foreach (var field in input.Fields)
        {
            var name = field.Name.Value;

            // Only an entity type with concurrency has the token field; on any other, a property may have its name.
            if (skipKeyAndToken
                && ((entity.HasConcurrency && name == GraphQLNames.ConcurrencyToken) || entity.Keys.Any(k => k.FieldName == name)))
            {
                continue;
            }

            var scalar = scalars.FirstOrDefault(s => s.FieldName == name)
                ?? throw new GraphQLBadRequestException($"The field '{name}' is not a field of {typeName}.");
            if (field.Value is NullValueNode && !scalar.IsNullable)
            {
                throw new GraphQLBadRequestException($"The property '{scalar.FieldName}' of {entity.TypeName} cannot be null.");
            }

            values.Add((scalar.Descriptor, InputLiterals.Read(entity, scalar, field.Value)));
        }

        return values;
    }
}
