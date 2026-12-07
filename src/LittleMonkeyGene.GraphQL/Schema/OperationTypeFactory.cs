using HotChocolate;
using HotChocolate.Resolvers;
using HotChocolate.Types;
using HotChocolate.Types.Descriptors;
using HotChocolate.Types.Descriptors.Configurations;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// Builds what the operations of a schema model add to the schema: a <c>Query</c> field per function and a
/// <c>Mutation</c> field per action, named and typed as <see cref="GraphQLSchemaModel.OperationModel"/> says, an object type
/// per record an operation returns, an input type per record an operation takes, and an input type per action that
/// takes an <c>input</c>.
/// </summary>
/// <remarks>
/// A function takes its parameters as flat arguments, after one argument per key field when it is bound to an entity,
/// as the lookup field takes them; a composable one adds the arguments of the set's list field. An action takes one
/// <c>input</c> with the key fields of the entity it is bound to, its parameters, and <c>concurrencyToken</c> when that
/// entity type has concurrency; an action without parameters that is not bound to an entity takes no argument.
/// </remarks>
internal static class OperationTypeFactory
{
    /// <summary>
    /// Creates the record object types, the record input types and the actions' input types.
    /// </summary>
    /// <param name="schema">The schema model.</param>
    /// <param name="logger">Receives the server faults of the record fields' resolvers.</param>
    /// <returns>The types.</returns>
    internal static IReadOnlyList<ITypeSystemMember> Create(GraphQLSchemaModel schema, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(logger);
        var types = new List<ITypeSystemMember>();
        foreach (var record in schema.Records)
        {
            if (record.Fields is { } fields)
            {
                types.Add(ObjectType.CreateUnsafe(RecordObject(record, fields, logger)));
            }

            if (record.InputFields is { } inputFields)
            {
                var input = new InputObjectTypeConfiguration(record.InputTypeName, $"A {record.TypeName}.");
                foreach (var field in inputFields)
                {
                    input.Fields.Add(new InputFieldConfiguration(field.FieldName, description: null, TypeReference.Parse(field.Type)));
                }

                types.Add(InputObjectType.CreateUnsafe(input));
            }
        }

        foreach (var operation in schema.Operations.Where(o => o.InputTypeName is not null))
        {
            types.Add(InputObjectType.CreateUnsafe(ActionInput(operation)));
        }

        return types;
    }

    /// <summary>
    /// Creates the fields of the functions, for the <c>Query</c> type.
    /// </summary>
    /// <param name="schema">The schema model.</param>
    /// <param name="logger">Receives the server faults of the resolvers.</param>
    /// <returns>The fields, in the order of the operations.</returns>
    internal static IEnumerable<ObjectFieldConfiguration> QueryFields(GraphQLSchemaModel schema, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(logger);
        foreach (var operation in schema.Operations.Where(o => !o.IsMutation))
        {
            var field = Field(operation, OperationResolver.Function(operation, schema, logger));
            if (operation.Bound is { } bound && operation.Core.Binding == BindingKind.Entity)
            {
                foreach (var key in bound.Keys)
                {
                    field.Arguments.Add(new ArgumentConfiguration(
                        key.FieldName,
                        $"The {key.FieldName} of the {bound.TypeName}.",
                        TypeReference.Parse(key.TypeName + "!")));
                }
            }

            foreach (var argument in operation.Arguments)
            {
                field.Arguments.Add(new ArgumentConfiguration(argument.FieldName, description: null, TypeReference.Parse(argument.Type)));
            }

            if (operation.Core.Shape == ResultShape.Query)
            {
                GraphQLTypeFactory.AddListArguments(field, schema, operation.ResultEntity!);
            }

            yield return field;
        }
    }

    /// <summary>
    /// Creates the fields of the actions, for the <c>Mutation</c> type.
    /// </summary>
    /// <param name="schema">The schema model.</param>
    /// <param name="logger">Receives the server faults of the resolvers.</param>
    /// <returns>The fields, in the order of the operations.</returns>
    internal static IEnumerable<ObjectFieldConfiguration> MutationFields(GraphQLSchemaModel schema, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(logger);
        foreach (var operation in schema.Operations.Where(o => o.IsMutation))
        {
            var field = Field(operation, NotServed(operation, logger));
            if (operation.InputTypeName is { } input)
            {
                field.Arguments.Add(new ArgumentConfiguration(
                    MutationInputs.Argument,
                    $"The arguments of {operation.Core.Name}.",
                    TypeReference.Parse(input + "!")));
            }

            yield return field;
        }
    }

    private static ObjectFieldConfiguration Field(GraphQLSchemaModel.OperationModel operation, FieldResolverDelegate resolver)
    {
        var kind = operation.IsMutation ? "action" : "function";
        var binding = operation.Bound is not { } bound
            ? string.Empty
            : operation.Core.Binding == BindingKind.Entity
                ? $", on the {bound.TypeName} with the given key"
                : $", on the {bound.Set.Name} the caller may see";
        return new ObjectFieldConfiguration(
            operation.FieldName,
            $"Invokes the {kind} {operation.Core.Name}{binding}.",
            TypeReference.Parse(operation.ResultTypeName),
            resolver: resolver);
    }

    /// <summary>
    /// Answers every call with an <c>INTERNAL</c> error until the action resolvers serve the field.
    /// </summary>
    private static FieldResolverDelegate NotServed(GraphQLSchemaModel.OperationModel operation, ILogger logger)
        => context => throw new GraphQLException(ProblemErrors.FromException(
            new NotSupportedException($"The field {operation.FieldName} of operation {operation.Core.Name} is not served yet."),
            context.Path,
            logger));

    private static InputObjectTypeConfiguration ActionInput(GraphQLSchemaModel.OperationModel operation)
    {
        var type = new InputObjectTypeConfiguration(operation.InputTypeName!, $"The arguments of {operation.Core.Name}.");
        var bound = operation.Core.Binding == BindingKind.Entity ? operation.Bound : null;
        foreach (var key in bound?.Keys ?? [])
        {
            type.Fields.Add(new InputFieldConfiguration(key.FieldName, $"The {key.FieldName} of the {bound!.TypeName}.", TypeReference.Parse(key.TypeName + "!")));
        }

        foreach (var argument in operation.Arguments)
        {
            type.Fields.Add(new InputFieldConfiguration(argument.FieldName, description: null, TypeReference.Parse(argument.Type)));
        }

        if (bound is { HasConcurrency: true })
        {
            type.Fields.Add(new InputFieldConfiguration(
                GraphQLNames.ConcurrencyToken,
                $"The {GraphQLNames.ConcurrencyToken} the {bound.TypeName} was read with; when given, the action is refused with PRECONDITION_FAILED if the {bound.TypeName} has changed since. Left out or null, nothing is compared.",
                TypeReference.Parse("String")));
        }

        return type;
    }

    private static ObjectTypeConfiguration RecordObject(GraphQLSchemaModel.RecordModel record, IReadOnlyList<GraphQLSchemaModel.RecordField> fields, ILogger logger)
    {
        var type = new ObjectTypeConfiguration(record.TypeName, runtimeType: record.Entry.ClrType);
        foreach (var field in fields)
        {
            var index = field.Index;
            var entry = record.Entry;
            type.Fields.Add(new ObjectFieldConfiguration(
                field.FieldName,
                type: TypeReference.Parse(field.Value.TypeReference),
                pureResolver: GraphQLTypeFactory.Guarded(logger, ctx => entry.Read(ctx.Parent<object>(), index))));
        }

        return type;
    }
}
