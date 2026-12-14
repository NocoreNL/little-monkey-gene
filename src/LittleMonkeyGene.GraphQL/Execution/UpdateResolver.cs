using HotChocolate;
using HotChocolate.Language;
using HotChocolate.Resolvers;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// The resolvers of an update mutation, <c>update{Entity}(input:)</c>. The mutation field reads the key, the new values
/// and the concurrency token from its input and updates the entity as one operation of the request's caller, through
/// <see cref="OperationGate"/>, so that the update hooks, the filters and the core's transaction apply; a field left out
/// of the input is a property the update does not change, and what stops the update is one error on the mutation
/// field. A hidden entity and a missing key answer the same, whatever token was sent. Once the update has committed,
/// the mutation field never fails: the payload (<see cref="MutationPayloads"/>) holds the updated entity's key, and its
/// entity field re-reads the entity (null when the update moved it out of the caller's sight).
/// </summary>
internal static class UpdateResolver
{
    /// <summary>
    /// Gives the resolver of an update mutation, which answers a <see cref="MutationPayloads.Payload"/>. Everything that
    /// can be refused without the database is refused before the update, so that nothing is written: the input's key,
    /// values and token, and the depth of what the payload's entity field selects.
    /// </summary>
    /// <param name="schema">The schema model, whose options apply when the field runs.</param>
    /// <param name="entity">The entity type to update, which <see cref="GraphQLSchemaModel.Entity.CanUpdate"/>.</param>
    /// <param name="logger">Receives the server faults.</param>
    /// <returns>The resolver.</returns>
    internal static FieldResolverDelegate Update(
        GraphQLSchemaModel schema,
        GraphQLSchemaModel.Entity entity,
        ILogger logger)
        => context => ReadResolvers.ResolveAsync(context, logger, async state =>
        {
            state.EnterRootField(schema.Options.MaxRootFieldsPerRequest);
            MutationPayloads.CheckSelection(schema, entity, context);
            var input = MutationInputs.Object(entity, context.ArgumentLiteral<IValueNode>(MutationInputs.Argument), entity.UpdateInputTypeName);
            var key = MutationInputs.Key(entity, input);
            var values = MutationInputs.Values(entity, input);

            // Only an entity type with concurrency has the field; the core refuses a token for any other.
            var expected = entity.HasConcurrency ? MutationInputs.Token(input) : null;
            var caller = state.Caller(context.Path);

            // The key was converted before the gate, by MutationInputs.Key. The values are converted inside it, as the
            // update's first step; Pack only checks the key again, which is already converted.
            var result = await OperationGate.RunAsync(
                state,
                () => entity.Set.UpdateAsync(caller, EntityKeys.Pack(key, entity.Set.Name), Changes(values), expected, context.RequestAborted),
                context.RequestAborted).ConfigureAwait(false);
            return result.IsSuccess
                ? MutationPayloads.Of(entity, result.Value.Item)
                : throw new GraphQLException(ProblemErrors.ToError(result.Problem!, state.User, context.Path));
        });

    /// <summary>
    /// Turns the input's values into the changes of the update, each converted to its property's type.
    /// </summary>
    /// <param name="values">Update input properties, from the schema model, with their values as <see cref="MutationInputs.Values"/> gives them.</param>
    /// <returns>The changes, one per value, in the order given.</returns>
    /// <exception cref="GraphQLBadRequestException">A value does not fit its property.</exception>
    private static List<PropertyChange> Changes(IReadOnlyList<(EntityProperty Property, object? Value)> values)
    {
        var changes = new List<PropertyChange>(values.Count);
        foreach (var (property, value) in values)
        {
            changes.Add(new PropertyChange([property.Name], property.ClrValue(value)));
        }

        return changes;
    }
}
