using System.Collections;
using HotChocolate;
using HotChocolate.Language;
using HotChocolate.Resolvers;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// The resolvers of reads. Root fields each run one operation of the request's caller, through
/// <see cref="OperationGate"/>, with the guarded projection of what they selected; every failure becomes one error on
/// the root field, which is then null while its siblings keep their data. Nested fields only read what the root field
/// loaded, through the descriptors of the schema model, and never query.
/// </summary>
internal static class ReadResolvers
{
    /// <summary>
    /// The argument of a root list field that sets the page size.
    /// </summary>
    internal const string First = "first";

    /// <summary>
    /// The argument of a root list field that takes the cursor after which the page starts.
    /// </summary>
    internal const string After = "after";

    /// <summary>
    /// The field of a connection that counts the entities of all its pages.
    /// </summary>
    internal const string TotalCount = "totalCount";

    /// <summary>
    /// Gives the resolver of a root list field: a page of at most <c>first</c> entities (default and cap
    /// <see cref="GraphQLOptions.PageSize"/>) that meet <c>where</c> and follow the <c>after</c> cursor, in the
    /// ordering of <c>order</c> and then by key; whether more follow; and, when selected, <c>totalCount</c>, counted
    /// with the same <c>where</c> as a second operation.
    /// </summary>
    /// <param name="schema">The schema model, whose options apply when the field runs.</param>
    /// <param name="entity">The field's entity type.</param>
    /// <param name="logger">Receives the server faults.</param>
    /// <returns>The resolver, which answers a <see cref="ConnectionPage"/>.</returns>
    internal static FieldResolverDelegate List(GraphQLSchemaModel schema, GraphQLSchemaModel.Entity entity, ILogger logger)
        => context => ResolveAsync(context, logger, async state =>
        {
            var options = schema.Options;
            state.EnterRootField(options.MaxRootFieldsPerRequest);
            var first = context.ArgumentValue<int?>(First);
            if (first < 0)
            {
                throw new GraphQLBadRequestException($"The argument '{First}' must not be negative.");
            }

            var size = Math.Min(first ?? options.PageSize, options.PageSize);
            var caller = state.Caller(context.Path);

            // Every argument is read before the operation runs, so that a refused one reaches no hook.
            var where = context.ArgumentLiteral<IValueNode>(WhereTranslator.Argument);
            var predicate = where is NullValueNode ? null : entity.Set.Where(entity, where, options);
            var (columns, ordered) = SortInputFactory.Read(
                entity,
                SortInputFactory.CanOrder(entity) ? context.ArgumentLiteral<IValueNode>(SortInputFactory.Argument) : NullValueNode.Default);
            var signature = CursorCodec.Signature(columns.Select(c => (c.Column.FieldName, c.Descending)));
            var after = context.ArgumentValue<string?>(After) is { } cursor
                ? CursorCodec.Decode(cursor, signature, [.. columns.Select(c => c.Column.Descriptor.ValueType)])
                : null;

            // The cursor's columns are root scalars, loaded with the page through the guarded projection whether
            // selected or not, so a cursor holds nothing the caller could not have selected.
            var selection = SelectionBuilder.Build(entity, context.Selection, context, options.MaxSelectionDepth, columns.Select(c => c.Column));

            // One more than the page, to know whether another page follows. The request's cap is reserved before the
            // load and charged after it while the operation holds the request's lock, so that root fields running side
            // by side cannot all load past it.
            var take = size == int.MaxValue ? size : size + 1;
            IReadOnlyList<object> nodes = [];
            var result = await OperationGate.RunAsync(
                state,
                () => LoadWithinCapAsync(state, entity, selection, options, take, async () =>
                {
                    var loaded = await entity.Set.ListAsync(
                        caller,
                        predicate,
                        [.. columns.Select(c => (c.Column.Descriptor, c.Descending, c.Column.IsNullable))],
                        ordered,
                        after,
                        selection,
                        take,
                        CollectionLimit(schema),
                        context.RequestAborted).ConfigureAwait(false);
                    IReadOnlyList<object> extra = [];
                    if (loaded.IsSuccess)
                    {
                        nodes = loaded.Value.Count > size ? [.. loaded.Value.Take(size)] : loaded.Value;
                        extra = loaded.Value.Count > size ? [.. loaded.Value.Skip(size)] : [];
                    }

                    return (loaded, nodes, extra);
                }),
                context.RequestAborted).ConfigureAwait(false);
            if (!result.IsSuccess)
            {
                throw new GraphQLException(ProblemErrors.ToError(result.Problem!, state.User, context.Path));
            }

            var rows = result.Value;

            int? total = null;
            if (SelectionBuilder.Selects(context.Selection, context, TotalCount))
            {
                // Its own operation, with the same where and no cursor or paging.
                var count = await OperationGate.RunAsync(
                    state,
                    () => entity.Set.CountAsync(caller, predicate, context.RequestAborted),
                    context.RequestAborted).ConfigureAwait(false);
                total = count.IsSuccess
                    ? count.Value
                    : throw new GraphQLException(ProblemErrors.ToError(count.Problem!, state.User, context.Path));
            }

            return new ConnectionPage(
                nodes,
                rows.Count > size,
                node => CursorCodec.Encode(signature, [.. columns.Select(c => c.Column.Descriptor.GetValue(node))]),
                total);
        });

    /// <summary>
    /// Gives the resolver of a root lookup field: the entity whose key the arguments give, one argument per key
    /// property, or <see langword="null"/> when it is missing or hidden.
    /// </summary>
    /// <param name="schema">The schema model, whose options apply when the field runs.</param>
    /// <param name="entity">The field's entity type.</param>
    /// <param name="logger">Receives the server faults.</param>
    /// <returns>The resolver.</returns>
    internal static FieldResolverDelegate Lookup(GraphQLSchemaModel schema, GraphQLSchemaModel.Entity entity, ILogger logger)
        => context => ResolveAsync(context, logger, async state =>
        {
            var options = schema.Options;
            state.EnterRootField(options.MaxRootFieldsPerRequest);
            var caller = state.Caller(context.Path);
            IReadOnlyList<(IGraphQLProperty, object?)> key =
                [.. entity.Keys.Select(k => (k.Descriptor, context.ArgumentValue<object?>(k.FieldName)))];
            var selection = SelectionBuilder.Build(entity, context.Selection, context, options.MaxSelectionDepth);
            return await FindAsync(state, entity, caller, key, selection, schema, context).ConfigureAwait(false);
        });

    /// <summary>
    /// Finds one entity by key as one operation of the request, for a lookup field or a mutation payload's re-read,
    /// reserving one entity of the request's <see cref="GraphQLOptions.MaxEntitiesPerRequest"/> before the load and
    /// counting what it loaded against <see cref="GraphQLOptions.MaxEntitiesPerField"/> and that cap after it.
    /// </summary>
    /// <param name="state">The request's state.</param>
    /// <param name="entity">The entity type.</param>
    /// <param name="caller">The request's caller.</param>
    /// <param name="key">The key's values, one per key property.</param>
    /// <param name="selection">What to load of the entity.</param>
    /// <param name="schema">The schema model, whose options and nested list limit apply.</param>
    /// <param name="context">The field's resolver context.</param>
    /// <returns>The entity, or <see langword="null"/> when it is missing or hidden.</returns>
    /// <exception cref="GraphQLException">The operation was stopped by a problem.</exception>
    /// <exception cref="GraphQLBadRequestException">A cap was reached.</exception>
    internal static async Task<object?> FindAsync(
        GraphQLRequestState state,
        GraphQLSchemaModel.Entity entity,
        IApiCaller caller,
        IReadOnlyList<(IGraphQLProperty Property, object? Value)> key,
        EntitySelection selection,
        GraphQLSchemaModel schema,
        IResolverContext context)
    {
        var options = schema.Options;
        var result = await OperationGate.RunAsync(
            state,
            () => LoadWithinCapAsync(state, entity, selection, options, 1, async () =>
            {
                var found = await entity.Set.FindAsync(caller, key, selection, CollectionLimit(schema), context.RequestAborted).ConfigureAwait(false);
                IReadOnlyList<object> items = found is { IsSuccess: true, Value: { } item } ? [item] : [];
                return (found, items, (IReadOnlyList<object>)[]);
            }),
            context.RequestAborted).ConfigureAwait(false);
        return result.IsSuccess
            ? result.Value
            : throw new GraphQLException(ProblemErrors.ToError(result.Problem!, state.User, context.Path));
    }

    /// <summary>
    /// Gives the resolver of a scalar field of an entity type, which reads the loaded value.
    /// </summary>
    /// <param name="scalar">The property.</param>
    /// <returns>The resolver.</returns>
    internal static PureFieldDelegate Scalar(GraphQLSchemaModel.Scalar scalar)
    {
        var descriptor = scalar.Descriptor;
        return context => descriptor.GetValue(context.Parent<object>());
    }

    /// <summary>
    /// Gives the resolver of a navigation field of an entity type, which reads the loaded related entity (null when
    /// missing, hidden or not loaded) or entities (empty when not loaded).
    /// </summary>
    /// <param name="navigation">The navigation.</param>
    /// <returns>The resolver.</returns>
    internal static PureFieldDelegate Navigation(GraphQLSchemaModel.Navigation navigation)
    {
        var descriptor = navigation.Descriptor;
        return navigation.IsCollection
            ? context => descriptor.GetValue(context.Parent<object>()) ?? Array.Empty<object>()
            : context => descriptor.GetValue(context.Parent<object>());
    }

    /// <summary>
    /// Runs a resolver of the adapter with the request's state, turning every failure but a cancelled request into one
    /// error on the field: a <see cref="GraphQLException"/> as it is, anything else through
    /// <see cref="ProblemErrors.FromException"/>.
    /// </summary>
    /// <param name="context">The field's resolver context.</param>
    /// <param name="logger">Receives the server faults.</param>
    /// <param name="resolve">Resolves the field.</param>
    /// <returns>The field's value.</returns>
    internal static async ValueTask<object?> ResolveAsync(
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

    /// <summary>
    /// Counts the entities a field loaded, at every level, and refuses the field when they are more than the cap.
    /// </summary>
    /// <param name="entity">The field's entity type.</param>
    /// <param name="selection">What the field loaded of each entity.</param>
    /// <param name="items">The entities the field loaded.</param>
    /// <param name="max">The cap, <see cref="GraphQLOptions.MaxEntitiesPerField"/>.</param>
    /// <returns>The number of entities.</returns>
    /// <exception cref="GraphQLBadRequestException">The field loaded more than <paramref name="max"/> entities.</exception>
    internal static int CheckEntityCount(GraphQLSchemaModel.Entity entity, EntitySelection selection, IEnumerable<object> items, int max)
    {
        var count = 0;
        Count(entity, selection, items, ref count, max);
        return count;
    }

    /// <summary>
    /// Runs a field's load within the request's cap: reserves <paramref name="wanted"/> entities of it (or what is
    /// left) before the load, refusing the field when nothing is left. After a successful load it charges everything
    /// the field loaded (the answered entities and the look-ahead row of a page, with their nested entities) against
    /// the reservation, giving back what it did not use, and only then checks what the field answers against the
    /// field's cap: a field refused by its own cap is charged what it loaded all the same. A field whose load does not
    /// fit what is left of the request's cap exhausts it, so that every later root field of the request is refused
    /// before it loads. Only a failed load (a problem, or an exception before the charge) gives the reservation back.
    /// </summary>
    /// <typeparam name="TResult">The type of the load's result.</typeparam>
    /// <param name="state">The request's state.</param>
    /// <param name="entity">The field's entity type.</param>
    /// <param name="selection">What the field loads of each entity.</param>
    /// <param name="options">The schema's options.</param>
    /// <param name="wanted">The entities to reserve: one more than a page, or one.</param>
    /// <param name="load">
    /// Loads, giving the result, the entities the field answers (none when it failed) and those it loaded beyond them
    /// (the look-ahead row of a page).
    /// </param>
    /// <returns>The load's result.</returns>
    /// <exception cref="GraphQLBadRequestException">A cap was reached.</exception>
    private static async Task<TResult> LoadWithinCapAsync<TResult>(
        GraphQLRequestState state,
        GraphQLSchemaModel.Entity entity,
        EntitySelection selection,
        GraphQLOptions options,
        int wanted,
        Func<Task<(TResult Result, IReadOnlyList<object> Answered, IReadOnlyList<object> Extra)>> load)
    {
        var reserved = state.Reserve(wanted, options.MaxEntitiesPerRequest);
        var charged = false;
        try
        {
            var (result, answered, extra) = await load().ConfigureAwait(false);
            if (answered.Count + extra.Count > 0)
            {
                // Everything the field loaded counts against the request's cap, even when the field is then refused by
                // its own cap, which applies to what it answers.
                var answeredCount = CheckEntityCount(entity, selection, answered, int.MaxValue);
                var count = answeredCount + CheckEntityCount(entity, selection, extra, int.MaxValue);

                // Charge settles the reservation, or, when the load does not fit, exhausts the request's cap: either
                // way the reservation is used up and is not given back.
                charged = true;
                state.Charge(reserved, count, options.MaxEntitiesPerRequest);
                if (answeredCount > options.MaxEntitiesPerField)
                {
                    throw FieldCapExceeded(options.MaxEntitiesPerField);
                }
            }

            return result;
        }
        finally
        {
            if (!charged)
            {
                state.Release(reserved);
            }
        }
    }

    /// <summary>
    /// Gives the most elements the database reads of each nested list, per parent, when the schema limits nested lists
    /// in the database: one more than <see cref="GraphQLOptions.MaxEntitiesPerField"/>, so that a list cut there is
    /// always over the field's cap (it and its parent are more than the cap) and the field is refused instead of
    /// answered truncated. <see langword="null"/> when the provider cannot limit them in one statement, and nested
    /// lists are loaded in full and counted afterwards.
    /// </summary>
    private static int? CollectionLimit(GraphQLSchemaModel schema)
        => schema.LimitsNestedCollectionsInDatabase
            ? (schema.Options.MaxEntitiesPerField == int.MaxValue ? int.MaxValue : schema.Options.MaxEntitiesPerField + 1)
            : null;

    private static GraphQLBadRequestException FieldCapExceeded(int max)
        => new($"The selection loads more than {max} entities, the most one root field may load; select fewer nested lists or ask for fewer with '{First}'.");

    private static void Count(GraphQLSchemaModel.Entity entity, EntitySelection selection, IEnumerable items, ref int count, int max)
    {
        foreach (var item in items)
        {
            if (++count > max)
            {
                throw FieldCapExceeded(max);
            }

            foreach (var selected in selection.Navigations)
            {
                var navigation = entity.Navigations.First(n => n.Name == selected.Name);
                switch (navigation.Descriptor.GetValue(item))
                {
                    case null:
                        break;
                    case IEnumerable children when navigation.IsCollection:
                        Count(navigation.Target, selected.Child, children, ref count, max);
                        break;
                    case { } child:
                        Count(navigation.Target, selected.Child, new[] { child }, ref count, max);
                        break;
                }
            }
        }
    }
}
