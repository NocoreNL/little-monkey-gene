using HotChocolate;
using HotChocolate.Language;
using HotChocolate.Resolvers;
using HotChocolate.Types;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// The resolvers of an update mutation, <c>update{Entity}(input:)</c>. The mutation field reads the key, the new values
/// and the concurrency token from its input and updates the entity as one operation of the request's caller, through
/// <see cref="OperationGate"/>, so that the update hooks, the filters and the core's transaction apply; a field left out
/// of the input is a property the update does not change, and what stops the update is one error on the mutation
/// field. A hidden entity and a missing key answer the same, whatever token was sent. Once the update has committed,
/// the mutation field never fails: the payload's key fields come from the updated entity, and the payload's entity field
/// re-reads the entity by key as one more operation, through the read pipeline, so that it holds only what the caller
/// may see (null when the update moved it out of the caller's sight). Any failure of the re-read is one error on that
/// field alone.
/// </summary>
internal static class UpdateResolver
{
    /// <summary>
    /// Gives the resolver of an update mutation, which answers an <see cref="UpdatePayload"/>. Everything that can be
    /// refused without the database is refused before the update, so that nothing is written: the input's key, values
    /// and token, and the depth of what the payload's entity field selects.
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

            // The payload's selection is checked now, so that a selection too deep is refused before anything is
            // written; its re-read builds the same selection again.
            var payload = (ObjectType)context.Selection.Type.NamedType();
            foreach (var child in context.GetSelections(payload, context.Selection))
            {
                if (child.Field.Name == entity.LookupField)
                {
                    SelectionBuilder.Build(entity, child, context, schema.Options.MaxSelectionDepth);
                }
            }

            var input = MutationInputs.Object(entity, context.ArgumentLiteral<IValueNode>(MutationInputs.Argument), entity.UpdateInputTypeName);
            var key = MutationInputs.Key(entity, input);
            var values = MutationInputs.Values(entity, input);

            // Only an entity type with concurrency has the field; the core refuses a token for any other.
            var expected = entity.HasConcurrency ? MutationInputs.Token(input) : null;
            var caller = state.Caller(context.Path);
            var result = await OperationGate.RunAsync(
                state,
                () => entity.Set.UpdateAsync(caller, key, values, expected, context.RequestAborted),
                context.RequestAborted).ConfigureAwait(false);
            return result.IsSuccess
                ? new UpdatePayload(result.Value)
                : throw new GraphQLException(ProblemErrors.ToError(result.Problem!, state.User, context.Path));
        });

    /// <summary>
    /// Gives the resolver of the payload's entity field: the updated entity re-read by key, with what the field
    /// selects, as an operation of its own; <see langword="null"/> when the caller cannot see it.
    /// </summary>
    /// <param name="schema">The schema model, whose options apply when the field runs.</param>
    /// <param name="entity">The updated entity's type.</param>
    /// <param name="logger">Receives the server faults.</param>
    /// <returns>The resolver.</returns>
    internal static FieldResolverDelegate ReRead(GraphQLSchemaModel schema, GraphQLSchemaModel.Entity entity, ILogger logger)
        => context => ReadResolvers.ResolveAsync(context, logger, async state =>
        {
            var options = schema.Options;
            var updated = context.Parent<UpdatePayload>().Item;
            IReadOnlyList<(IGraphQLProperty, object?)> key = [.. entity.Keys.Select(k => (k.Descriptor, k.Descriptor.GetValue(updated)))];
            var selection = SelectionBuilder.Build(entity, context.Selection, context, options.MaxSelectionDepth);
            var caller = state.Caller(context.Path);
            return await ReadResolvers.FindAsync(state, entity, caller, key, selection, schema, context).ConfigureAwait(false);
        });

    /// <summary>
    /// Gives the resolver of a key field of the payload, which reads the key from the updated entity.
    /// </summary>
    /// <param name="key">The key property.</param>
    /// <returns>The resolver.</returns>
    internal static PureFieldDelegate Key(GraphQLSchemaModel.Scalar key)
    {
        var descriptor = key.Descriptor;
        return context => descriptor.GetValue(context.Parent<UpdatePayload>().Item);
    }

    /// <summary>
    /// What an update mutation answers: the updated entity, as the core returned it after the commit, from which the
    /// payload's key fields are read and its entity field re-reads.
    /// </summary>
    /// <param name="Item">The updated entity.</param>
    internal sealed record UpdatePayload(object Item);
}
