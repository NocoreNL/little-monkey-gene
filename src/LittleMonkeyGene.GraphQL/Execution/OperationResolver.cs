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
    /// entity or a list of them, which Core read again through the filters after the body, is charged to the request's
    /// entities. When the field selects navigations, the call carries the field's selection, so that Core's read after
    /// the body loads them through the guarded projection; the adapter reads nothing itself.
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
            ResultShape.Query => RootField(schema, logger, (context, state) =>
                op.ResultEntity!.Set.Accept(new Composed(context, state, schema, op.ResultEntity, Call(op, context, schema.Options)))),
            ResultShape.Entity or ResultShape.EntityList => RootField(schema, logger, (context, state) =>
                EntitiesAsync(op, schema, context, state, Call(op, context, schema.Options), logger)),
            _ => RootField(schema, logger, (context, state) => ValueAsync(context, state, Call(op, context, schema.Options))),
        };
    }

    /// <summary>
    /// Gives the resolver of an action's field. The action runs once, as one unit of work of the caller: the key of the
    /// entity it is bound to comes from its <c>input</c>, and so does the <c>concurrencyToken</c> the entity was read
    /// with, when the bound type has one. An entity result is answered as the entity type: what the field selects is
    /// checked before the action runs, so that a selection too deep writes nothing, and the entity Core read again
    /// after the commit, with the field's selection when it selects navigations, is charged to the request's entities.
    /// A problem of the selected read, or a refusal of the caps, after the commit leaves the committed entities
    /// answered without their navigations, with an error reported on the field; a server fault of the selected read
    /// fails the field. A value is answered as it is, and an action without a result answers <see langword="true"/>.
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
            ResultShape.Entity or ResultShape.EntityList => RootField(schema, logger, (context, state) =>
                EntitiesAsync(op, schema, context, state, ActionCall(op, context, schema.Options), logger)),
            ResultShape.None => RootField(schema, logger, async (context, state) =>
            {
                await ValueAsync(context, state, ActionCall(op, context, schema.Options)).ConfigureAwait(false);
                return true;
            }),
            _ => RootField(schema, logger, (context, state) => ValueAsync(context, state, ActionCall(op, context, schema.Options))),
        };
    }

    /// <summary>
    /// Gives the resolver of an operation's root field: it counts against the request's root fields
    /// (<see cref="GraphQLOptions.MaxRootFieldsPerRequest"/>), then resolves the field, its errors mapped as
    /// <see cref="ReadResolvers.ResolveAsync"/> maps them.
    /// </summary>
    private static FieldResolverDelegate RootField(
        GraphQLSchemaModel schema,
        ILogger logger,
        Func<IResolverContext, GraphQLRequestState, Task<object?>> resolve)
        => context => ReadResolvers.ResolveAsync(context, logger, state =>
        {
            state.EnterRootField(schema.Options.MaxRootFieldsPerRequest);
            return resolve(context, state);
        });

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
    /// the operation runs, and what it answers is charged after, with the field's cap. When the field selects
    /// navigations, the call carries the field's selection and the collection limit, and Core reads the result once,
    /// projected, after the body or the commit; the adapter reads nothing of its own. What refuses the field before an
    /// action has committed stays a refusal; once it has committed, a problem of the selected read
    /// (<see cref="OperationOutcome.SelectionProblem"/>) or a refusal of the request's or the field's cap does not null
    /// the field, which answers the committed entities without their navigations and reports one <c>INVALID</c> error
    /// on its path. A server fault of the selected read is thrown by the call, before anything has been answered, and
    /// fails the field.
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
        var selected = selection.Navigations.Count > 0;
        if (selected)
        {
            call = call with { Selection = selection, CollectionLimit = ReadResolvers.CollectionLimit(schema) };
        }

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
                    items => ReadResolvers.CountEntities(entity, selection, items),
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

                            // A problem of the selected read leaves the entities Core read without the selection.
                            reason = invoked.Value.SelectionProblem?.Message;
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
            // What Core read with the selection carries the navigations that could not be answered in full. A copy at the
            // set's entity type is enough: a set is exposed as one object type, without interface or union types.
            answered = selected ? entity.Set.WithoutNavigations(committed!) : committed!;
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
    /// <see cref="IOperationCaller.Compose{T}"/> gives for the call.
    /// </summary>
    private sealed class Composed(
        IResolverContext context,
        GraphQLRequestState state,
        GraphQLSchemaModel schema,
        GraphQLSchemaModel.Entity entity,
        OperationCall call) : IEntitySetVisitor<Task<object?>>
    {
        public Task<object?> Visit<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(EntitySet<T> set)
            where T : class

            // The visit only closes T, for the cast of entity.Access. The page starts every read on the caller it is
            // given, which is always the request's ApiCaller, the same instance state.Caller returns, and which the list
            // reads as a caller of queries only.
            => ReadResolvers.ListAsync(context, state, schema, entity, (GraphQLSetAccess<T>)entity.Access, caller => ((IOperationCaller)caller).Compose<T>(call));
    }
}
