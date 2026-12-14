using System.Diagnostics.CodeAnalysis;
using HotChocolate;
using HotChocolate.Language;
using HotChocolate.Resolvers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// The resolvers of an insert mutation, <c>create{Entity}(input:)</c>. The mutation field builds the entity from its
/// input through the descriptors of the schema model and inserts it as one operation of the request's caller, through
/// <see cref="OperationGate"/>, so that the insert hooks, the item-only rule and the core's transaction apply; what
/// stops the insert is one error on the mutation field. Once the insert has committed, the mutation field never fails:
/// the payload (<see cref="MutationPayloads"/>) holds the inserted entity's key, and its entity field re-reads the
/// entity; a failed mutation would invite a retry, and a retry would insert a duplicate.
/// </summary>
internal static class InsertResolver
{
    /// <summary>
    /// The argument of an insert mutation that holds the new entity's values.
    /// </summary>
    internal const string Input = MutationInputs.Argument;

    /// <summary>
    /// Gives the resolver of an insert mutation, which answers a <see cref="MutationPayloads.Payload"/>. Everything that
    /// can be refused without the database is refused before the insert, so that nothing is written: the input's
    /// values, and the depth of what the payload's entity field selects.
    /// </summary>
    /// <param name="schema">The schema model, whose options apply when the field runs.</param>
    /// <param name="entity">The entity type to insert, which <see cref="GraphQLSchemaModel.Entity.CanInsert"/>.</param>
    /// <param name="logger">Receives the server faults.</param>
    /// <returns>The resolver.</returns>
    internal static FieldResolverDelegate Insert(
        GraphQLSchemaModel schema,
        GraphQLSchemaModel.Entity entity,
        ILogger logger)
        => context => ReadResolvers.ResolveAsync(context, logger, async state =>
        {
            state.EnterRootField(schema.Options.MaxRootFieldsPerRequest);
            MutationPayloads.CheckSelection(schema, entity, context);
            var item = entity.Access.CreateItem(Values(entity, context.ArgumentLiteral<IValueNode>(Input)));
            var caller = state.Caller(context.Path);
            var result = await OperationGate.RunAsync(
                state,
                () => entity.Access.InsertAsync(caller, item, context.RequestAborted),
                context.RequestAborted).ConfigureAwait(false);
            return result.IsSuccess
                ? MutationPayloads.Of(entity, result.Value)
                : throw new GraphQLException(ProblemErrors.ToError(result.Problem!, state.User, context.Path));
        });

    /// <summary>
    /// Reads the input's fields as the properties they set, refusing <c>null</c> for a property that cannot be null.
    /// A field left out is not set, so the property keeps the value the entity's constructor gave it.
    /// </summary>
    private static List<(EntityProperty Property, object? Value)> Values(GraphQLSchemaModel.Entity entity, IValueNode input)
    {
        var fields = MutationInputs.Object(entity, input, entity.InsertInputTypeName);
        var values = new List<(EntityProperty, object?)>();
        foreach (var field in fields.Fields)
        {
            var name = field.Name.Value;
            var scalar = entity.InsertInputs.FirstOrDefault(s => s.FieldName == name)
                ?? throw new GraphQLBadRequestException($"The field '{name}' is not a field of {entity.InsertInputTypeName}.");
            if (field.Value is NullValueNode && !scalar.IsNullable)
            {
                throw new GraphQLBadRequestException($"The property '{scalar.FieldName}' of {entity.TypeName} cannot be null.");
            }

            values.Add((scalar.Descriptor, InputLiterals.Read(entity, scalar, field.Value)));
        }

        return values;
    }
}
