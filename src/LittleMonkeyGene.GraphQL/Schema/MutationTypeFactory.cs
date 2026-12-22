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
                types.Add(InputObjectType.CreateUnsafe(Input(entity)));
                types.Add(ObjectType.CreateUnsafe(Payload(schema, entity, logger)));
                var field = new ObjectFieldConfiguration(
                    entity.InsertField,
                    $"Inserts a {entity.TypeName} through the insert hooks; null with an error when the insert is refused. Once inserted, the field is not null: a failure to read the new {entity.TypeName} back is an error on its {entity.LookupField} field alone.",
                    TypeReference.Parse(entity.InsertPayloadTypeName),
                    resolver: FieldResolution.Root(schema, logger, MutationResolver.Insert(schema, entity)));
                field.Arguments.Add(new ArgumentConfiguration(
                    MutationInputs.Argument,
                    $"The values of the new {entity.TypeName}.",
                    TypeReference.Parse(entity.InsertInputTypeName + "!")));
                mutation.Fields.Add(field);
            }

            if (entity.CanUpdate)
            {
                types.Add(InputObjectType.CreateUnsafe(UpdateInput(entity)));
                types.Add(ObjectType.CreateUnsafe(UpdatePayload(schema, entity, logger)));
                mutation.Fields.Add(UpdateField(schema, entity, logger));
            }

            types.Add(InputObjectType.CreateUnsafe(DeleteInput(entity)));
            types.Add(ObjectType.CreateUnsafe(DeletePayload(entity)));
            mutation.Fields.Add(DeleteField(schema, entity, logger));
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

    private static ObjectFieldConfiguration UpdateField(GraphQLSchemaModel schema, GraphQLSchemaModel.Entity entity, ILogger logger)
    {
        var precondition = entity.HasConcurrency
            ? $" With a {GraphQLNames.ConcurrencyToken}, the update is refused when the {entity.TypeName} has changed since it was read."
            : string.Empty;
        var field = new ObjectFieldConfiguration(
            entity.UpdateField,
            $"Updates a {entity.TypeName} through the update hooks, changing only the fields the input holds; null with an error when the update is refused, or when no {entity.TypeName} the caller can see has the key.{precondition} Once updated, the field is not null: a failure to read the {entity.TypeName} back is an error on its {entity.LookupField} field alone.",
            TypeReference.Parse(entity.UpdatePayloadTypeName),
            resolver: FieldResolution.Root(schema, logger, MutationResolver.Update(schema, entity)));
        field.Arguments.Add(new ArgumentConfiguration(
            MutationInputs.Argument,
            $"The key of the {entity.TypeName} to update and its new values.",
            TypeReference.Parse(entity.UpdateInputTypeName + "!")));
        return field;
    }

    private static InputObjectTypeConfiguration UpdateInput(GraphQLSchemaModel.Entity entity)
    {
        var type = new InputObjectTypeConfiguration(
            entity.UpdateInputTypeName,
            $"The key of a {entity.TypeName} to update and its new values; a field left out is not changed, and values the database sets are not taken.");
        foreach (var key in entity.Keys)
        {
            type.Fields.Add(new InputFieldConfiguration(key.FieldName, description: null, TypeReference.Parse(key.TypeName + "!")));
        }

        foreach (var scalar in entity.UpdateInputs)
        {
            type.Fields.Add(new InputFieldConfiguration(
                scalar.FieldName,
                scalar.IsNullable ? null : $"Cannot be null; left out, the {scalar.FieldName} is not changed.",
                TypeReference.Parse(scalar.TypeName)));
        }

        if (entity.HasConcurrency)
        {
            type.Fields.Add(new InputFieldConfiguration(
                GraphQLNames.ConcurrencyToken,
                $"The {GraphQLNames.ConcurrencyToken} the {entity.TypeName} was read with; when given, the update is refused with PRECONDITION_FAILED if the {entity.TypeName} has changed since. Left out or null, nothing is compared.",
                TypeReference.Parse("String")));
        }

        return type;
    }

    private static ObjectTypeConfiguration UpdatePayload(GraphQLSchemaModel schema, GraphQLSchemaModel.Entity entity, ILogger logger)
    {
        var type = new ObjectTypeConfiguration(entity.UpdatePayloadTypeName, $"A {entity.TypeName} that was updated.");
        AddKeyFields(type, entity, "updated");

        type.Fields.Add(new ObjectFieldConfiguration(
            entity.LookupField,
            $"The updated {entity.TypeName}, read back as the caller sees it; null when the caller may no longer see it, or with an error when reading it back failed.",
            TypeReference.Parse(entity.TypeName),
            resolver: MutationPayloads.ReRead(schema, entity, logger)));
        return type;
    }

    private static ObjectFieldConfiguration DeleteField(GraphQLSchemaModel schema, GraphQLSchemaModel.Entity entity, ILogger logger)
    {
        var precondition = entity.HasConcurrency
            ? $" With a {GraphQLNames.ConcurrencyToken}, the delete is refused when the {entity.TypeName} has changed since it was read."
            : string.Empty;
        var field = new ObjectFieldConfiguration(
            entity.DeleteField,
            $"Deletes a {entity.TypeName} through the delete hooks; null with an error when the delete is refused, or when no {entity.TypeName} the caller can see has the key.{precondition}",
            TypeReference.Parse(entity.DeletePayloadTypeName),
            resolver: FieldResolution.Root(schema, logger, MutationResolver.Delete(entity)));
        field.Arguments.Add(new ArgumentConfiguration(
            MutationInputs.Argument,
            $"The key of the {entity.TypeName} to delete.",
            TypeReference.Parse(entity.DeleteInputTypeName + "!")));
        return field;
    }

    private static InputObjectTypeConfiguration DeleteInput(GraphQLSchemaModel.Entity entity)
    {
        var type = new InputObjectTypeConfiguration(entity.DeleteInputTypeName, $"The key of a {entity.TypeName} to delete.");
        foreach (var key in entity.Keys)
        {
            type.Fields.Add(new InputFieldConfiguration(key.FieldName, description: null, TypeReference.Parse(key.TypeName + "!")));
        }

        if (entity.HasConcurrency)
        {
            type.Fields.Add(new InputFieldConfiguration(
                GraphQLNames.ConcurrencyToken,
                $"The {GraphQLNames.ConcurrencyToken} the {entity.TypeName} was read with; when given, the delete is refused with PRECONDITION_FAILED if the {entity.TypeName} has changed since. Left out or null, nothing is compared.",
                TypeReference.Parse("String")));
        }

        return type;
    }

    private static ObjectTypeConfiguration DeletePayload(GraphQLSchemaModel.Entity entity)
    {
        var type = new ObjectTypeConfiguration(entity.DeletePayloadTypeName, $"A {entity.TypeName} that was deleted.");
        AddKeyFields(type, entity, "deleted");

        return type;
    }

    private static InputObjectTypeConfiguration Input(GraphQLSchemaModel.Entity entity)
    {
        var type = new InputObjectTypeConfiguration(
            entity.InsertInputTypeName,
            $"The values of a new {entity.TypeName}; a field left out keeps the property's default, and values the database sets are not taken.");
        foreach (var scalar in entity.InsertInputs)
        {
            type.Fields.Add(new InputFieldConfiguration(
                scalar.FieldName,
                scalar.IsNullable ? null : $"Cannot be null; left out, the {scalar.FieldName} keeps its default.",
                TypeReference.Parse(scalar.TypeName)));
        }

        return type;
    }

    private static ObjectTypeConfiguration Payload(GraphQLSchemaModel schema, GraphQLSchemaModel.Entity entity, ILogger logger)
    {
        var type = new ObjectTypeConfiguration(entity.InsertPayloadTypeName, $"A {entity.TypeName} that was inserted.");
        AddKeyFields(type, entity, "new");

        type.Fields.Add(new ObjectFieldConfiguration(
            entity.LookupField,
            $"The new {entity.TypeName}, read back as the caller sees it; null when the caller may not see it, or with an error when reading it back failed.",
            TypeReference.Parse(entity.TypeName),
            resolver: MutationPayloads.ReRead(schema, entity, logger)));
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
