using HotChocolate;
using HotChocolate.Language;
using HotChocolate.Resolvers;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// The resolvers of a delete mutation, <c>delete{Entity}(input:)</c>. The mutation field reads the key and the
/// concurrency token from its input and deletes the entity as one operation of the request's caller, through
/// <see cref="OperationGate"/>, so that the delete hooks, the filters and the core's transaction apply; what stops the
/// delete is one error on the mutation field. A hidden entity and a missing key answer the same, whatever token was
/// sent. The payload's key fields give the key the input named, converted to the key properties' types.
/// </summary>
internal static class DeleteResolver
{
    /// <summary>
    /// Gives the resolver of a delete mutation, which answers a <see cref="MutationPayloads.Payload"/> with the key the
    /// input named. The input is read before the delete, so that a malformed key or token reaches no database.
    /// </summary>
    /// <param name="schema">The schema model, whose options apply when the field runs.</param>
    /// <param name="entity">The entity type to delete from.</param>
    /// <param name="logger">Receives the server faults.</param>
    /// <returns>The resolver.</returns>
    internal static FieldResolverDelegate Delete(
        GraphQLSchemaModel schema,
        GraphQLSchemaModel.Entity entity,
        ILogger logger)
        => context => ReadResolvers.ResolveAsync(context, logger, async state =>
        {
            state.EnterRootField(schema.Options.MaxRootFieldsPerRequest);
            var input = MutationInputs.Object(entity, context.ArgumentLiteral<IValueNode>(MutationInputs.Argument), entity.DeleteInputTypeName);
            var key = MutationInputs.Key(entity, input);

            // Only an entity type with concurrency has the field; the core refuses a token for any other.
            var expected = entity.HasConcurrency ? MutationInputs.Token(input) : null;
            var caller = state.Caller(context.Path);
            var result = await OperationGate.RunAsync(
                state,
                () => entity.Set.DeleteAsync(caller, EntityKeys.Pack(key, entity.Set.Name), expected, context.RequestAborted),
                context.RequestAborted).ConfigureAwait(false);
            return result.IsSuccess
                ? new MutationPayloads.Payload([.. key.Select(k => k.Value)])
                : throw new GraphQLException(ProblemErrors.ToError(result.Problem!, state.User, context.Path));
        });
}
