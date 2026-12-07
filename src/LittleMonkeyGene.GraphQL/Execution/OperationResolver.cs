using System.Diagnostics.CodeAnalysis;
using HotChocolate;
using HotChocolate.Resolvers;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// The resolvers of the operations' root fields. Each field is one root field of the request, and one operation of its
/// caller: it reads its arguments first, so that a refused one reaches no hook, then invokes the operation through
/// <see cref="OperationGate"/>. A problem becomes one error on the field, which is then null while its siblings keep
/// their data.
/// </summary>
internal static class OperationResolver
{
    /// <summary>
    /// Gives the resolver of a function's field. A composable function answers a page of its query as the set's list
    /// field does (<see cref="ReadResolvers.ListAsync{T}"/>), with <c>where</c>, <c>order</c>, paging and
    /// <c>totalCount</c> over the composed query. Any other function is invoked once: a value is answered as it is; an
    /// entity or a list of them, which Core read again through the filters, is charged to the request's entities and,
    /// when the field selects navigations, read once more by key with the field's selection, so that its navigations
    /// are loaded through the guarded projection.
    /// </summary>
    /// <param name="op">The function.</param>
    /// <param name="schema">The schema model, whose options apply when the field runs.</param>
    /// <param name="logger">Receives the server faults.</param>
    /// <returns>The resolver.</returns>
    internal static FieldResolverDelegate Function(GraphQLSchemaModel.OperationModel op, GraphQLSchemaModel schema, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(op);
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(logger);
        return op.Core.Shape switch
        {
            ResultShape.Query => context => ReadResolvers.ResolveAsync(context, logger, state =>
            {
                state.EnterRootField(schema.Options.MaxRootFieldsPerRequest);
                var call = Call(op, context, schema.Options);
                return op.ResultEntity!.Set.Accept(new Composed(context, state, schema, op.ResultEntity, call));
            }),
            ResultShape.Entity or ResultShape.EntityList => context => ReadResolvers.ResolveAsync(context, logger, state => EntitiesAsync(op, schema, context, state)),
            _ => context => ReadResolvers.ResolveAsync(context, logger, async state =>
            {
                state.EnterRootField(schema.Options.MaxRootFieldsPerRequest);
                var call = Call(op, context, schema.Options);
                var caller = state.Caller(context.Path);
                var result = await OperationGate.RunAsync(
                    state,
                    () => caller.InvokeAsync(call, context.RequestAborted),
                    context.RequestAborted).ConfigureAwait(false);
                return result.IsSuccess
                    ? result.Value.Value
                    : throw new GraphQLException(ProblemErrors.ToError(result.Problem!, state.User, context.Path));
            }),
        };
    }

    /// <summary>
    /// Reads the arguments of an operation's field and gives the call of the operation: its arguments record, the key
    /// of the entity it is bound to, and the cap of a list result, <see cref="GraphQLOptions.MaxEntitiesPerField"/>.
    /// </summary>
    private static OperationCall Call(GraphQLSchemaModel.OperationModel op, IResolverContext context, GraphQLOptions options)
    {
        var (key, values) = OperationInputs.Read(op, context);
        return new OperationCall(op.Core, OperationInputs.CreateArgs(op, values))
        {
            Key = key,
            ResultCap = options.MaxEntitiesPerField,
        };
    }

    /// <summary>
    /// Invokes a function with an entity or entity-list result, within the request's entities: one is reserved before
    /// the function runs, and what it answers is charged after, with the field's cap.
    /// </summary>
    private static async Task<object?> EntitiesAsync(
        GraphQLSchemaModel.OperationModel op,
        GraphQLSchemaModel schema,
        IResolverContext context,
        GraphQLRequestState state)
    {
        var options = schema.Options;
        state.EnterRootField(options.MaxRootFieldsPerRequest);
        var entity = op.ResultEntity!;
        var call = Call(op, context, options);

        // Built before the function runs, so that a selection too deep is refused before anything is read.
        var selection = SelectionBuilder.Build(entity, context.Selection, context, options.MaxSelectionDepth);
        var caller = state.Caller(context.Path);
        var result = await OperationGate.RunAsync(
            state,
            () => state.Entities.LoadAsync(
                1,
                items => ReadResolvers.CheckEntityCount(entity, selection, items, int.MaxValue),
                options.MaxEntitiesPerField,
                async () =>
                {
                    var invoked = await caller.InvokeAsync(call, context.RequestAborted).ConfigureAwait(false);
                    if (!invoked.IsSuccess)
                    {
                        return (ApiResult<IReadOnlyList<object>>.Failure(invoked.Problem!), (IReadOnlyList<object>)[], (IReadOnlyList<object>)[]);
                    }

                    IReadOnlyList<object> items = invoked.Value.Value switch
                    {
                        null => [],
                        System.Collections.IEnumerable list when op.Core.Shape == ResultShape.EntityList => [.. list.Cast<object>()],
                        { } item => [item],
                    };
                    if (items.Count > 0 && selection.Navigations.Count > 0)
                    {
                        var read = await entity.Set.ReadAgainAsync(
                            caller,
                            [.. entity.Keys.Select(k => k.Descriptor)],
                            items,
                            selection,
                            ReadResolvers.CollectionLimit(schema),
                            context.RequestAborted).ConfigureAwait(false);
                        if (!read.IsSuccess)
                        {
                            return (read, (IReadOnlyList<object>)[], (IReadOnlyList<object>)[]);
                        }

                        items = read.Value;
                    }

                    return (ApiResult<IReadOnlyList<object>>.Success(items), items, (IReadOnlyList<object>)[]);
                }),
            context.RequestAborted).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            throw new GraphQLException(ProblemErrors.ToError(result.Problem!, state.User, context.Path));
        }

        return op.Core.Shape == ResultShape.Entity ? result.Value.FirstOrDefault() : result.Value;
    }

    /// <summary>
    /// Answers a composable function's field with the entity type of its result closed: a page of the query
    /// <see cref="IApiCaller.Compose{T}"/> gives for the call.
    /// </summary>
    private sealed class Composed(
        IResolverContext context,
        GraphQLRequestState state,
        GraphQLSchemaModel schema,
        GraphQLSchemaModel.Entity entity,
        OperationCall call) : IGraphQLSetVisitor<Task<object?>>
    {
        public Task<object?> Visit<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(GraphQLEntitySet<T> set)
            where T : class
            => ReadResolvers.ListAsync(context, state, schema, entity, set, caller => caller.Compose<T>(call));
    }
}
