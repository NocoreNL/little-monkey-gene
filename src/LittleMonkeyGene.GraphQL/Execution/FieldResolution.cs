using HotChocolate;
using HotChocolate.Resolvers;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// Runs the adapter's resolvers that use the request's state, turning every failure but a cancelled request into one
/// error on the field, which is then null while its siblings keep their data. Every root field of the adapter is built
/// with <see cref="Root"/>, so that each counts against the request's root fields before anything else.
/// </summary>
internal static class FieldResolution
{
    /// <summary>
    /// Gives the resolver of a root field: it counts against the request's root fields
    /// (<see cref="GraphQLOptions.MaxRootFieldsPerRequest"/>) first, so that a field refused later still uses one, then
    /// resolves the field, its errors mapped as <see cref="NestedAsync"/> maps them.
    /// </summary>
    /// <param name="schema">The schema model, whose options apply when the field runs.</param>
    /// <param name="logger">Receives the server faults.</param>
    /// <param name="resolve">Resolves the field once it is counted.</param>
    /// <returns>The resolver.</returns>
    internal static FieldResolverDelegate Root(GraphQLSchemaModel schema, ILogger logger, RootResolver resolve)
        => context => NestedAsync(context, logger, state =>
        {
            state.EnterRootField(schema.Options.MaxRootFieldsPerRequest);
            return resolve(context, state);
        });

    /// <summary>
    /// Runs a resolver of the adapter with the request's state, turning every failure but a cancelled request into one
    /// error on the field: a <see cref="GraphQLException"/> as it is, anything else through
    /// <see cref="ProblemErrors.FromException"/>. A field that is not a root field, such as a mutation payload's entity,
    /// uses it as it is.
    /// </summary>
    /// <param name="context">The field's resolver context.</param>
    /// <param name="logger">Receives the server faults.</param>
    /// <param name="resolve">Resolves the field.</param>
    /// <returns>The field's value.</returns>
    internal static async ValueTask<object?> NestedAsync(
        IResolverContext context,
        ILogger logger,
        Func<GraphQLRequestState, Task<object?>> resolve)
    {
        try
        {
            // A request without state (a host interceptor replaced the adapter's, or the WebSocket transport) fails
            // here, as a logged server fault.
            return await resolve(GraphQLRequestState.Get(context)).ConfigureAwait(false);
        }
        catch (GraphQLException)
        {
            throw;
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            throw new GraphQLException(ProblemErrors.FromException(e, context.Path, logger));
        }
    }
}
