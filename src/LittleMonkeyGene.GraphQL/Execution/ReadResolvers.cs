using System.Diagnostics.CodeAnalysis;
using HotChocolate;
using HotChocolate.Language;
using HotChocolate.Resolvers;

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
    /// <returns>The resolver, for <see cref="FieldResolution.Root"/>, which answers a <see cref="ConnectionPage"/>.</returns>
    internal static RootResolver List(GraphQLSchemaModel schema, GraphQLSchemaModel.Entity entity)
        => (context, state) => PageAsync(context, state, schema, entity, entity.Access);

    /// <summary>
    /// Answers a root list field whose root is not the set but the query <paramref name="root"/> starts, such as a
    /// composable function's: a page as <see cref="List"/> gives it, with the same <c>where</c>, <c>order</c>,
    /// <c>first</c>, <c>after</c> and <c>totalCount</c>, every read starting from the root. The caller has entered the
    /// root field and read its own arguments.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="context">The field's resolver context.</param>
    /// <param name="state">The request's state.</param>
    /// <param name="schema">The schema model, whose options apply.</param>
    /// <param name="entity">The field's entity type, of <typeparamref name="T"/>.</param>
    /// <param name="access">The adapter's access to the entity type's set.</param>
    /// <param name="root">Starts the query on the request's caller.</param>
    /// <returns>The <see cref="ConnectionPage"/>.</returns>
    /// <exception cref="GraphQLException">An operation was stopped by a problem.</exception>
    /// <exception cref="GraphQLBadRequestException">An argument is refused or a cap was reached.</exception>
    internal static Task<object?> ListAsync<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(
        IResolverContext context,
        GraphQLRequestState state,
        GraphQLSchemaModel schema,
        GraphQLSchemaModel.Entity entity,
        GraphQLSetAccess<T> access,
        Func<IApiCaller, ApiQuery<T>> root)
        where T : class
        => PageAsync(context, state, schema, entity, new GraphQLComposedSet<T>(access, root, context.Selection.Field.Name));

    /// <summary>
    /// Gives the resolver of a root lookup field: the entity whose key the arguments give, one argument per key
    /// property, or <see langword="null"/> when it is missing or hidden.
    /// </summary>
    /// <param name="schema">The schema model, whose options apply when the field runs.</param>
    /// <param name="entity">The field's entity type.</param>
    /// <returns>The resolver, for <see cref="FieldResolution.Root"/>.</returns>
    internal static RootResolver Lookup(GraphQLSchemaModel schema, GraphQLSchemaModel.Entity entity)
        => async (context, state) =>
        {
            var options = schema.Options;
            var caller = state.Caller(context.Path);

            // The key arguments cannot be null, so the message for a missing one is never given.
            var key = MutationInputs.Key(entity, name => context.ArgumentLiteral<IValueNode>(name), MutationInputs.KeyFieldRequired(entity));
            var selection = SelectionBuilder.Build(entity, context.Selection, context, options.MaxSelectionDepth);
            return await FindAsync(state, entity, caller, key, selection, schema, context).ConfigureAwait(false);
        };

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
        IReadOnlyList<(EntityProperty Property, object? Value)> key,
        EntitySelection selection,
        GraphQLSchemaModel schema,
        IResolverContext context)
    {
        return await OperationGate.RequireAsync(
            context,
            state,
            () => EntityLoads.LoadAsync(
                state,
                schema,
                entity,
                selection,
                1,
                async () =>
                {
                    var found = await entity.Set.FindAsync(caller, key, selection, EntityLoads.CollectionLimit(schema), context.RequestAborted).ConfigureAwait(false);
                    IReadOnlyList<object> items = found is { IsSuccess: true, Value: { } item } ? [item] : [];
                    return (found, items, (IReadOnlyList<object>)[]);
                })).ConfigureAwait(false);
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
    /// Reads a page of a root list field from its source, as <see cref="List"/> describes.
    /// </summary>
    private static async Task<object?> PageAsync(
        IResolverContext context,
        GraphQLRequestState state,
        GraphQLSchemaModel schema,
        GraphQLSchemaModel.Entity entity,
        IGraphQLListSource source)
    {
        var options = schema.Options;
        var first = context.ArgumentValue<int?>(GraphQLArguments.First);
        if (first < 0)
        {
            throw new GraphQLBadRequestException($"The argument '{GraphQLArguments.First}' must not be negative.");
        }

        var size = Math.Min(first ?? options.PageSize, options.PageSize);
        var caller = state.Caller(context.Path);

        // Every argument is read before the operation runs, so that a refused one reaches no hook.
        var where = context.ArgumentLiteral<IValueNode>(GraphQLArguments.Where);
        var predicate = where is NullValueNode ? null : entity.Access.Where(entity, where, options);
        var (columns, ordered) = SortInputFactory.Read(
            entity,
            SortInputFactory.CanOrder(entity) ? context.ArgumentLiteral<IValueNode>(GraphQLArguments.Order) : NullValueNode.Default);
        var signature = CursorCodec.Signature(columns.Select(c => (c.Column.FieldName, c.Descending)));
        var after = context.ArgumentValue<string?>(GraphQLArguments.After) is { } cursor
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
        var rows = await OperationGate.RequireAsync(
            context,
            state,
            () => EntityLoads.LoadAsync(
                state,
                schema,
                entity,
                selection,
                take,
                async () =>
                {
                    var loaded = await source.ListAsync(
                        caller,
                        predicate,
                        [.. columns.Select(c => (c.Column.Descriptor, c.Descending))],
                        ordered,
                        after,
                        selection,
                        take,
                        EntityLoads.CollectionLimit(schema),
                        context.RequestAborted).ConfigureAwait(false);
                    IReadOnlyList<object> extra = [];
                    if (loaded.IsSuccess)
                    {
                        nodes = loaded.Value.Count > size ? [.. loaded.Value.Take(size)] : loaded.Value;
                        extra = loaded.Value.Count > size ? [.. loaded.Value.Skip(size)] : [];
                    }

                    return (loaded, nodes, extra);
                })).ConfigureAwait(false);

        int? total = null;
        if (SelectionBuilder.Selects(context.Selection, context, TotalCount))
        {
            // Its own operation, with the same where and no cursor or paging.
            total = await OperationGate.RequireAsync(
                context,
                state,
                () => source.CountAsync(caller, predicate, context.RequestAborted)).ConfigureAwait(false);
        }

        return new ConnectionPage(
            nodes,
            rows.Count > size,
            node => CursorCodec.Encode(signature, [.. columns.Select(c => c.Column.Descriptor.GetValue(node))]),
            total);
    }
}
