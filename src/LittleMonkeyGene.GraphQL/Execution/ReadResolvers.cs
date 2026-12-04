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
    /// Gives the resolver of a root list field: a page of at most <c>first</c> entities (default and cap
    /// <see cref="GraphQLApiOptions.PageSize"/>) that meet <c>where</c>, ordered by key, and whether more follow.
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

            // Translated before the operation runs, so that an argument over a limit reaches no hook.
            var where = context.ArgumentLiteral<IValueNode>(WhereTranslator.Argument);
            var predicate = where is NullValueNode ? null : entity.Set.Where(entity, where, options);
            var selection = SelectionBuilder.Build(entity, context.Selection, context, options.MaxSelectionDepth);

            // One more than the page, to know whether another page follows.
            var result = await OperationGate.RunAsync(
                state,
                () => entity.Set.ListAsync(caller, predicate, selection, size == int.MaxValue ? size : size + 1, context.RequestAborted),
                context.RequestAborted).ConfigureAwait(false);
            if (!result.IsSuccess)
            {
                throw new GraphQLException(ProblemErrors.ToError(result.Problem!, state.User, context.Path));
            }

            var rows = result.Value;
            IReadOnlyList<object> nodes = rows.Count > size ? [.. rows.Take(size)] : rows;
            CheckEntityCount(entity, selection, nodes, options.MaxEntitiesPerField);
            return new ConnectionPage(nodes, rows.Count > size);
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

    private static async ValueTask<object?> ResolveAsync(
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
    /// Counts the entities a root field loaded, at every level, and refuses the field when they are more than the cap.
    /// </summary>
    private static void CheckEntityCount(GraphQLSchemaModel.Entity entity, EntitySelection selection, IEnumerable<object> items, int max)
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
