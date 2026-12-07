using System.Diagnostics.CodeAnalysis;
using HotChocolate;
using HotChocolate.Language;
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
            ResultShape.Entity or ResultShape.EntityList => context => ReadResolvers.ResolveAsync(context, logger, state =>
            {
                state.EnterRootField(schema.Options.MaxRootFieldsPerRequest);
                return EntitiesAsync(op, schema, context, state, Call(op, context, schema.Options), logger);
            }),
            _ => context => ReadResolvers.ResolveAsync(context, logger, state =>
            {
                state.EnterRootField(schema.Options.MaxRootFieldsPerRequest);
                return ValueAsync(context, state, Call(op, context, schema.Options));
            }),
        };
    }

    /// <summary>
    /// Gives the resolver of an action's field. The action runs once, as one unit of work of the caller: the key of the
    /// entity it is bound to comes from its <c>input</c>, and so does the <c>concurrencyToken</c> the entity was read
    /// with, when the bound type has one. An entity result is answered as the entity type: what the field selects is
    /// checked before the action runs, so that a selection too deep writes nothing, and the entity Core read again
    /// after the commit is charged to the request's entities and, when navigations are selected, read once more by key
    /// with the field's selection; a failure of these after the commit leaves the committed entities answered, with an
    /// error reported on the field. A value is answered as it is, and an action without a result answers
    /// <see langword="true"/>.
    /// </summary>
    /// <param name="op">The action.</param>
    /// <param name="schema">The schema model, whose options apply when the field runs.</param>
    /// <param name="logger">Receives the server faults.</param>
    /// <returns>The resolver.</returns>
    internal static FieldResolverDelegate Action(GraphQLSchemaModel.OperationModel op, GraphQLSchemaModel schema, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(op);
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(logger);
        return op.Core.Shape switch
        {
            ResultShape.Entity or ResultShape.EntityList => context => ReadResolvers.ResolveAsync(context, logger, state =>
            {
                state.EnterRootField(schema.Options.MaxRootFieldsPerRequest);
                return EntitiesAsync(op, schema, context, state, ActionCall(op, context, schema.Options), logger);
            }),
            ResultShape.None => context => ReadResolvers.ResolveAsync(context, logger, async state =>
            {
                state.EnterRootField(schema.Options.MaxRootFieldsPerRequest);
                await ValueAsync(context, state, ActionCall(op, context, schema.Options)).ConfigureAwait(false);
                return true;
            }),
            _ => context => ReadResolvers.ResolveAsync(context, logger, state =>
            {
                state.EnterRootField(schema.Options.MaxRootFieldsPerRequest);
                return ValueAsync(context, state, ActionCall(op, context, schema.Options));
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
    /// Gives the call of an action: <see cref="Call"/>, with the <c>concurrencyToken</c> of its input when it is bound
    /// to one entity of a type with concurrency, the only input that has the field.
    /// </summary>
    private static OperationCall ActionCall(GraphQLSchemaModel.OperationModel op, IResolverContext context, GraphQLOptions options)
    {
        var call = Call(op, context, options);
        if (op.Core.Binding != BindingKind.Entity || op.Bound is not { HasConcurrency: true })
        {
            return call;
        }

        // Call has read the input as an object already.
        var input = (ObjectValueNode)context.ArgumentLiteral<IValueNode>(MutationInputs.Argument);
        return call with { Expected = MutationInputs.Token(input) };
    }

    /// <summary>
    /// Invokes an operation with a value result, or none, and answers the value as it is.
    /// </summary>
    private static async Task<object?> ValueAsync(IResolverContext context, GraphQLRequestState state, OperationCall call)
    {
        var caller = state.Caller(context.Path);
        var result = await OperationGate.RunAsync(
            state,
            () => caller.InvokeAsync(call, context.RequestAborted),
            context.RequestAborted).ConfigureAwait(false);
        return result.IsSuccess
            ? result.Value.Value
            : throw new GraphQLException(ProblemErrors.ToError(result.Problem!, state.User, context.Path));
    }

    /// <summary>
    /// Invokes an operation with an entity or entity-list result, within the request's entities: one is reserved before
    /// the operation runs, and what it answers is charged after, with the field's cap. What refuses the field before
    /// an action has committed stays a refusal; once it has committed, a failure of what follows (the read with the
    /// field's selection, the request's or the field's cap) does not null the field, which answers the entities Core
    /// read again after the commit, without their navigations, and reports one <c>INVALID</c> error on its path.
    /// </summary>
    private static async Task<object?> EntitiesAsync(
        GraphQLSchemaModel.OperationModel op,
        GraphQLSchemaModel schema,
        IResolverContext context,
        GraphQLRequestState state,
        OperationCall call,
        ILogger logger)
    {
        var options = schema.Options;
        var entity = op.ResultEntity!;

        // Built before the operation runs, so that a selection too deep is refused before anything is read or written.
        var selection = SelectionBuilder.Build(entity, context.Selection, context, options.MaxSelectionDepth);
        var caller = state.Caller(context.Path);

        // Set once an action has committed: what Core read again after the commit, and why the field's selection of it
        // could not be answered, if it could not.
        IReadOnlyList<object>? committed = null;
        string? reason = null;
        ApiResult<IReadOnlyList<object>> result;
        try
        {
            result = await OperationGate.RunAsync(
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
                        if (op.IsMutation)
                        {
                            committed = items;
                        }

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
                                if (committed is null)
                                {
                                    return (read, (IReadOnlyList<object>)[], (IReadOnlyList<object>)[]);
                                }

                                // The committed entities are answered instead, and charged as such.
                                reason = read.Problem!.Message;
                                return (ApiResult<IReadOnlyList<object>>.Success(committed), committed, (IReadOnlyList<object>)[]);
                            }

                            items = read.Value;
                        }

                        return (ApiResult<IReadOnlyList<object>>.Success(items), items, (IReadOnlyList<object>)[]);
                    }),
                context.RequestAborted).ConfigureAwait(false);
        }
        catch (Exception e) when (committed is not null && !(e is OperationCanceledException && context.RequestAborted.IsCancellationRequested))
        {
            // A cap refusal gives its message; a server fault is logged and gives none of its detail.
            reason ??= ProblemErrors.FromException(e, context.Path, logger).Message;
            result = ApiResult<IReadOnlyList<object>>.Success(committed);
        }

        if (!result.IsSuccess)
        {
            throw new GraphQLException(ProblemErrors.ToError(result.Problem!, state.User, context.Path));
        }

        var answered = result.Value;
        if (reason is not null)
        {
            answered = committed!;
            context.ReportError(ErrorBuilder.New()
                .SetMessage($"The action {op.Core.Name} has committed, but its selection could not be read in full: {reason}")
                .SetCode(GraphQLErrorCodes.Invalid)
                .SetPath(context.Path)
                .Build());
        }

        return op.Core.Shape == ResultShape.Entity ? answered.FirstOrDefault() : answered;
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
