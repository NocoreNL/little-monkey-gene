using System.Diagnostics.CodeAnalysis;
using HotChocolate.Types;
using HotChocolate.Types.Descriptors;
using HotChocolate.Types.Descriptors.Configurations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// Builds the mutations of a schema model, per entity type that is not nested-only, in the order of their sets: for
/// every entity type that <see cref="GraphQLSchemaModel.Entity.CanInsert"/>, an input type <c>Create{Entity}Input</c>
/// with a field per insert input property, a payload type <c>Create{Entity}Payload</c> with the new entity's key fields
/// and the entity itself, and a field <c>create{Entity}(input: Create{Entity}Input!): Create{Entity}Payload</c> of the
/// <c>Mutation</c> type; for every entity type that <see cref="GraphQLSchemaModel.Entity.CanUpdate"/>, an input type
/// <c>Update{Entity}Input</c> with the key fields, a field per update input property and, when the entity type has
/// concurrency, <c>concurrencyToken</c>, a payload type <c>Update{Entity}Payload</c> with the key fields and the entity
/// itself, and a field <c>update{Entity}(input: Update{Entity}Input!): Update{Entity}Payload</c>; and for every entity
/// type, an input type <c>Delete{Entity}Input</c> with the key fields and, when the entity type has concurrency,
/// <c>concurrencyToken</c>, a payload type <c>Delete{Entity}Payload</c> with the key fields, and a field
/// <c>delete{Entity}(input: Delete{Entity}Input!): Delete{Entity}Payload</c>; then the action fields of
/// <see cref="OperationTypeFactory"/>. No <c>Mutation</c> type is built when it would have no field.
/// </summary>
/// <remarks>
/// Every input field is nullable and may be left out: a property left out keeps the value the entity's constructor
/// gave it (a hook such as the sample's tenant stamp may fill it), and <c>null</c> is refused for a property the EF
/// Core model does not allow to be null. The mutation field is nullable, so that a refused insert is null with its
/// error; the key fields are not, as they exist once the insert has committed. A delete's key fields are not
/// nullable, and its <c>concurrencyToken</c> is: left out or null, the delete compares no token. An update's key fields
/// are not nullable either; its other fields may be left out, which leaves the property as it is, and <c>null</c> sets
/// the property to null where the EF Core model allows it.
/// </remarks>
internal static class MutationTypeFactory
{
    /// <summary>
    /// The name of the root mutation type.
    /// </summary>
    internal const string Mutation = "Mutation";

    /// <summary>
    /// Creates the types.
    /// </summary>
    /// <param name="schema">The schema model.</param>
    /// <param name="logger">Receives the server faults of the resolvers.</param>
    /// <returns>The types; none when the schema has no mutation field.</returns>
    internal static IReadOnlyList<ITypeSystemMember> Create(
        GraphQLSchemaModel schema,
        ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(logger);
        var types = new List<ITypeSystemMember>();
        var mutation = new ObjectTypeConfiguration(Mutation);

        // A nested-only entity type is written nowhere.
        foreach (var entity in schema.Entities.Where(e => !e.NestedOnly))
        {
            if (entity.CanInsert)
            {
                var wording = MutationWording.Insert;
                types.Add(InputObjectType.CreateUnsafe(InputType(entity, wording, entity.InsertInputTypeName, entity.InsertInputs, keys: false, string.Empty)));
                types.Add(ObjectType.CreateUnsafe(Payload(schema, entity, logger, wording, entity.InsertPayloadTypeName)));
                mutation.Fields.Add(Field(schema, entity, logger, wording, entity.InsertField, entity.InsertPayloadTypeName, entity.InsertInputTypeName, MutationResolver.Insert(schema, entity)));
            }

            if (entity.CanUpdate)
            {
                var wording = MutationWording.Update;
                types.Add(InputObjectType.CreateUnsafe(InputType(entity, wording, entity.UpdateInputTypeName, entity.UpdateInputs, keys: true, "the update is refused")));
                types.Add(ObjectType.CreateUnsafe(Payload(schema, entity, logger, wording, entity.UpdatePayloadTypeName)));
                mutation.Fields.Add(Field(schema, entity, logger, wording, entity.UpdateField, entity.UpdatePayloadTypeName, entity.UpdateInputTypeName, MutationResolver.Update(schema, entity)));
            }

            var delete = MutationWording.Delete;
            types.Add(InputObjectType.CreateUnsafe(InputType(entity, delete, entity.DeleteInputTypeName, [], keys: true, "the delete is refused")));
            types.Add(ObjectType.CreateUnsafe(Payload(schema, entity, logger, delete, entity.DeletePayloadTypeName)));
            mutation.Fields.Add(Field(schema, entity, logger, delete, entity.DeleteField, entity.DeletePayloadTypeName, entity.DeleteInputTypeName, MutationResolver.Delete(entity)));
        }

        foreach (var field in OperationTypeFactory.MutationFields(schema, logger))
        {
            mutation.Fields.Add(field);
        }

        if (mutation.Fields.Count > 0)
        {
            types.Add(ObjectType.CreateUnsafe(mutation));
        }

        return types;
    }

    private static ObjectFieldConfiguration Field(
        GraphQLSchemaModel schema,
        GraphQLSchemaModel.Entity entity,
        ILogger logger,
        MutationWording wording,
        string name,
        string payloadTypeName,
        string inputTypeName,
        RootResolver resolver)
    {
        var field = new ObjectFieldConfiguration(
            name,
            wording.Field(entity),
            TypeReference.Parse(payloadTypeName),
            resolver: FieldResolution.Root(schema, logger, resolver));
        field.Arguments.Add(new ArgumentConfiguration(
            MutationInputs.Argument,
            wording.Argument(entity),
            TypeReference.Parse(inputTypeName + "!")));
        return field;
    }

    /// <summary>
    /// Builds an input type: the key fields when <paramref name="keys"/>, then one field per value, then the
    /// concurrency token when the entity type has one and <paramref name="refused"/> is given.
    /// </summary>
    private static InputObjectTypeConfiguration InputType(
        GraphQLSchemaModel.Entity entity,
        MutationWording wording,
        string name,
        IReadOnlyList<GraphQLSchemaModel.Scalar> values,
        bool keys,
        string refused)
    {
        var type = new InputObjectTypeConfiguration(name, wording.InputType(entity));
        if (keys)
        {
            foreach (var key in InputFields.Keys(entity))
            {
                type.Fields.Add(key);
            }
        }

        foreach (var scalar in values)
        {
            type.Fields.Add(new InputFieldConfiguration(
                scalar.FieldName,
                scalar.IsNullable ? null : wording.Value!(scalar.FieldName),
                TypeReference.Parse(scalar.TypeName)));
        }

        if (refused.Length > 0 && entity.HasConcurrency)
        {
            type.Fields.Add(InputFields.Token(entity, refused));
        }

        return type;
    }

    private static ObjectTypeConfiguration Payload(
        GraphQLSchemaModel schema,
        GraphQLSchemaModel.Entity entity,
        ILogger logger,
        MutationWording wording,
        string name)
    {
        var type = new ObjectTypeConfiguration(name, wording.Payload(entity));
        AddKeyFields(type, entity, wording.Written);
        if (wording.EntityField is { } description)
        {
            type.Fields.Add(new ObjectFieldConfiguration(
                entity.LookupField,
                description(entity),
                TypeReference.Parse(entity.TypeName),
                resolver: MutationPayloads.ReRead(schema, entity, logger)));
        }

        return type;
    }

    /// <summary>
    /// Adds a payload's key fields, one per key property, which read the key from the payload.
    /// </summary>
    private static void AddKeyFields(ObjectTypeConfiguration type, GraphQLSchemaModel.Entity entity, string written)
    {
        for (var i = 0; i < entity.Keys.Count; i++)
        {
            var key = entity.Keys[i];
            type.Fields.Add(new ObjectFieldConfiguration(
                key.FieldName,
                $"The {key.FieldName} of the {written} {entity.TypeName}.",
                TypeReference.Parse(key.TypeName + "!"),
                pureResolver: MutationPayloads.Key(i)));
        }
    }
}
