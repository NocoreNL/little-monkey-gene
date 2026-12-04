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
    /// <see cref="GraphQLApiOptions.PageSize"/>) that meet <c>where</c> and follow the <c>after</c> cursor, in the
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
            var first = context.ArgumentValue<int?>(First);
            if (first < 0)
            {
                throw new GraphQLArgumentException($"The argument '{First}' must not be negative.");
            }

            var size = Math.Min(first ?? options.PageSize, options.PageSize);
            var caller = state.Caller;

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

            // One more than the page, to know whether another page follows.
            var result = await OperationGate.RunAsync(
                state,
                () => entity.Set.ListAsync(
                    caller,
                    predicate,
                    [.. columns.Select(c => (c.Column.Descriptor, c.Descending))],
                    ordered,
                    after,
                    selection,
                    size == int.MaxValue ? size : size + 1,
                    context.RequestAborted),
                context.RequestAborted).ConfigureAwait(false);
            if (!result.IsSuccess)
            {
                throw new GraphQLException(ProblemErrors.ToError(result.Problem!, state.User, context.Path));
            }

            var rows = result.Value;
            IReadOnlyList<object> nodes = rows.Count > size ? [.. rows.Take(size)] : rows;
            CheckEntityCount(entity, selection, nodes, options.MaxEntitiesPerField);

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
            var caller = state.Caller;
            IReadOnlyList<(IGraphQLProperty, object?)> key =
                [.. entity.Keys.Select(k => (k.Descriptor, context.ArgumentValue<object?>(k.FieldName)))];
            var selection = SelectionBuilder.Build(entity, context.Selection, context, options.MaxSelectionDepth);
            var result = await OperationGate.RunAsync(
                state,
                () => entity.Set.FindAsync(caller, key, selection, context.RequestAborted),
                context.RequestAborted).ConfigureAwait(false);
            if (!result.IsSuccess)
            {
                throw new GraphQLException(ProblemErrors.ToError(result.Problem!, state.User, context.Path));
            }

            if (result.Value is { } item)
            {
                CheckEntityCount(entity, selection, [item], options.MaxEntitiesPerField);
            }

            return result.Value;
        });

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
    /// <param name="max">The cap, <see cref="GraphQLApiOptions.MaxEntitiesPerField"/>.</param>
    /// <exception cref="GraphQLArgumentException">The field loaded more than <paramref name="max"/> entities.</exception>
    internal static void CheckEntityCount(GraphQLSchemaModel.Entity entity, EntitySelection selection, IEnumerable<object> items, int max)
    {
        var count = 0;
        Count(entity, selection, items, ref count, max);
    }

    private static void Count(GraphQLSchemaModel.Entity entity, EntitySelection selection, IEnumerable items, ref int count, int max)
    {
        foreach (var item in items)
        {
            if (++count > max)
            {
                throw new GraphQLArgumentException(
                    $"The selection loads more than {max} entities, the most one root field may load; select fewer nested lists or ask for fewer with '{First}'.");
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
