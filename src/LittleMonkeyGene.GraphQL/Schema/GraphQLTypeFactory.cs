using HotChocolate;
using HotChocolate.Language;
using HotChocolate.Resolvers;
using HotChocolate.Types;
using HotChocolate.Types.Descriptors;
using HotChocolate.Types.Descriptors.Configurations;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// Builds the Hot Chocolate types of a schema model: the scalars it uses beyond the specification's, an object type per
/// entity type with its scalar and navigation fields (and <c>concurrencyToken</c> when it has concurrency), a
/// connection (with <c>totalCount</c>) and an edge type (with <c>cursor</c>) per entity set, the shared
/// <c>PageInfo</c>, an enum type per CLR enum, the filter input types of <see cref="FilterInputFactory"/>, the sort
/// input types of <see cref="SortInputFactory"/>, and a <c>Query</c> type with a root list field (with <c>where</c>,
/// <c>order</c>, <c>first</c> and <c>after</c>) and a key lookup field per entity set that is not nested-only, and the
/// function fields of <see cref="OperationTypeFactory"/>.
/// </summary>
/// <remarks>
/// Root fields are nullable, so that a root field that fails is null on its own instead of nulling every other root
/// field. Nested fields only read what the root field loaded, so they are pure resolvers, which Hot Chocolate's cost
/// analysis counts as free; nested lists carry <c>@listSize(assumedSize:)</c> and root connections
/// <c>@listSize(slicingArguments: ["first"])</c>, so that the analysis estimates something meaningful.
/// </remarks>
internal static class GraphQLTypeFactory
{
    /// <summary>
    /// Creates the types.
    /// </summary>
    /// <param name="schema">The schema model.</param>
    /// <param name="logger">Receives the server faults of the resolvers.</param>
    /// <returns>The types.</returns>
    internal static IReadOnlyCollection<ITypeSystemMember> Create(GraphQLSchemaModel schema, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(logger);
        var types = new List<ITypeSystemMember>();
        foreach (var model in schema.Enums)
        {
            types.Add(EnumType.CreateUnsafe(Enum(model)));
        }

        types.AddRange(GraphQLScalars.Create(schema.Entities.SelectMany(e => e.Scalars).Select(s => s.TypeName).Concat(schema.OperationScalars)));
        types.AddRange(FilterInputFactory.Create(schema));
        types.AddRange(SortInputFactory.Create(schema));
        types.Add(ObjectType.CreateUnsafe(PageInfo(logger)));
        var query = new ObjectTypeConfiguration("Query");
        foreach (var entity in schema.Entities)
        {
            types.Add(ObjectType.CreateUnsafe(Entity(entity, schema.Options, logger)));
            types.Add(ObjectType.CreateUnsafe(Connection(entity)));
            types.Add(ObjectType.CreateUnsafe(Edge(entity, logger)));

            // A nested-only entity type is reached through navigations alone.
            if (!entity.NestedOnly)
            {
                query.Fields.Add(List(schema, entity, logger));
                query.Fields.Add(Lookup(schema, entity, logger));
            }
        }

        foreach (var field in OperationTypeFactory.QueryFields(schema, logger))
        {
            query.Fields.Add(field);
        }

        types.Add(ObjectType.CreateUnsafe(query));
        return types;
    }

    /// <summary>
    /// Wraps a pure resolver that can fail on a server fault, such as a cursor that cannot be written (an enum value
    /// without a member name in an ordering column), so that the fault is logged and answered as an <c>INTERNAL</c>
    /// error on the field, through <see cref="ProblemErrors.FromException"/>, like the faults of the other resolvers,
    /// instead of Hot Chocolate's generic error.
    /// </summary>
    /// <param name="logger">Receives the fault.</param>
    /// <param name="resolve">The resolver.</param>
    /// <returns>The wrapped resolver.</returns>
    internal static PureFieldDelegate Guarded(ILogger logger, PureFieldDelegate resolve)
        => ctx =>
        {
            try
            {
                return resolve(ctx);
            }
            catch (Exception e) when (e is not GraphQLException)
            {
                throw new GraphQLException(ProblemErrors.FromException(e, ctx.Path, logger));
            }
        };

    /// <summary>
    /// Adds one required argument per key property of an entity type, in key order, as the entity's lookup field and a
    /// function bound to one entity of the type take them.
    /// </summary>
    /// <param name="field">The lookup field, or a bound function's field.</param>
    /// <param name="entity">The entity type whose key the arguments give.</param>
    internal static void AddKeyArguments(ObjectFieldConfiguration field, GraphQLSchemaModel.Entity entity)
    {
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(entity);
        foreach (var key in entity.Keys)
        {
            field.Arguments.Add(new ArgumentConfiguration(
                key.FieldName,
                $"The {key.FieldName} of the {entity.TypeName}.",
                TypeReference.Parse(key.TypeName + "!")));
        }
    }

    /// <summary>
    /// Adds the arguments and the cost directive of a connection field over an entity type: <c>where</c>,
    /// <c>order</c> when the entity type can be ordered, <c>first</c> and <c>after</c>, and
    /// <c>@listSize(slicingArguments: ["first"])</c>.
    /// </summary>
    /// <param name="field">The root list field, or a composable function's field.</param>
    /// <param name="schema">The schema model.</param>
    /// <param name="entity">The entity type of the connection.</param>
    internal static void AddListArguments(ObjectFieldConfiguration field, GraphQLSchemaModel schema, GraphQLSchemaModel.Entity entity)
    {
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(entity);
        field.Arguments.Add(new ArgumentConfiguration(
            GraphQLArguments.Where,
            $"Conditions the {entity.Set.Name} must meet; through navigations they see only what the caller may see.",
            TypeReference.Parse(entity.FilterTypeName)));
        if (SortInputFactory.CanOrder(entity))
        {
            field.Arguments.Add(new ArgumentConfiguration(
                GraphQLArguments.Order,
                $"The order of the {entity.Set.Name}, by their own properties; the key breaks ties.",
                TypeReference.Parse($"[{entity.SortTypeName}!]")));
        }

        field.Arguments.Add(new ArgumentConfiguration(
            GraphQLArguments.First,
            $"The most entities to return; at most and by default {schema.Options.PageSize}.",
            TypeReference.Parse("Int")));
        field.Arguments.Add(new ArgumentConfiguration(
            GraphQLArguments.After,
            "The cursor of the entity after which the page starts, from a page with the same order.",
            TypeReference.Parse("String")));
        field.Directives.Add(new DirectiveConfiguration(new DirectiveNode(
            "listSize",
            new ArgumentNode("slicingArguments", new ListValueNode(new StringValueNode(GraphQLArguments.First))),
            new ArgumentNode("slicingArgumentDefaultValue", schema.Options.PageSize),
            new ArgumentNode("sizedFields", new ListValueNode(new StringValueNode(SelectionBuilder.Edges), new StringValueNode(SelectionBuilder.Nodes))),
            new ArgumentNode("requireOneSlicingArgument", false))));
    }

    private static ObjectFieldConfiguration List(GraphQLSchemaModel schema, GraphQLSchemaModel.Entity entity, ILogger logger)
    {
        var field = new ObjectFieldConfiguration(
            entity.ListField,
            $"The {entity.Set.Name} the caller may see, a page at a time, in the order asked for and then by key.",
            TypeReference.Parse(entity.ConnectionTypeName),
            resolver: FieldResolution.Root(schema, logger, ReadResolvers.List(schema, entity)));
        AddListArguments(field, schema, entity);
        return field;
    }

    private static ObjectFieldConfiguration Lookup(GraphQLSchemaModel schema, GraphQLSchemaModel.Entity entity, ILogger logger)
    {
        var field = new ObjectFieldConfiguration(
            entity.LookupField,
            $"The {entity.TypeName} with the given key, or null when there is none the caller may see.",
            TypeReference.Parse(entity.TypeName),
            resolver: FieldResolution.Root(schema, logger, ReadResolvers.Lookup(schema, entity)));
        AddKeyArguments(field, entity);
        return field;
    }

    private static ObjectTypeConfiguration Entity(GraphQLSchemaModel.Entity entity, GraphQLOptions options, ILogger logger)
    {
        var type = new ObjectTypeConfiguration(entity.TypeName, runtimeType: entity.ClrType);
        foreach (var scalar in entity.Scalars)
        {
            type.Fields.Add(new ObjectFieldConfiguration(
                scalar.FieldName,
                type: TypeReference.Parse(scalar.IsNullable ? scalar.TypeName : scalar.TypeName + "!"),
                pureResolver: ReadResolvers.Scalar(scalar)));
        }

        foreach (var navigation in entity.Navigations)
        {
            var description = navigation.IsCollection
                ? $"The {navigation.FieldName} the caller may see."
                : $"The {navigation.FieldName}, or null when there is none or the caller may not see it.";
            var field = new ObjectFieldConfiguration(
                navigation.FieldName,
                description,
                TypeReference.Parse(navigation.IsCollection ? $"[{navigation.Target.TypeName}!]!" : navigation.Target.TypeName),
                pureResolver: ReadResolvers.Navigation(navigation));
            if (navigation.IsCollection)
            {
                field.Directives.Add(new DirectiveConfiguration(new DirectiveNode(
                    "listSize",
                    new ArgumentNode("assumedSize", options.AssumedNestedListSize))));
            }

            type.Fields.Add(field);
        }

        if (entity.HasConcurrency)
        {
            type.Fields.Add(new ObjectFieldConfiguration(
                GraphQLNames.ConcurrencyToken,
                $"The concurrency token of the {entity.TypeName} as it was read, which an update or a delete can send to change it only if nobody else did in between.",
                TypeReference.Parse("String!"),
                pureResolver: Guarded(logger, ConcurrencyToken)));
        }

        return type;
    }

    /// <summary>
    /// Resolves the <c>concurrencyToken</c> field of an entity type with concurrency: the token the projection read
    /// beside the entity and attached to it, which <see cref="SelectionBuilder"/> asks for at every level whose
    /// selection names the field. The token is the one read when the entity object was projected: an entity object that
    /// a field added by the host caches and serves again carries the token from that read, however old. An entity
    /// object materialized outside a projection has no token attached; its <c>concurrencyToken</c> is then an
    /// <c>INTERNAL</c> error on the field, as a missing token is a fault of the server, not of the request.
    /// </summary>
    private static object? ConcurrencyToken(IResolverContext context)
        => TokenTable.Find(context.Parent<object>())?.ToString()
            ?? throw new InvalidOperationException(
                $"The {context.ObjectType.Name} at {context.Path} was not read with its concurrency token.");

    private static ObjectTypeConfiguration Connection(GraphQLSchemaModel.Entity entity)
    {
        var type = new ObjectTypeConfiguration(entity.ConnectionTypeName, $"A page of {entity.Set.Name}.");
        type.Fields.Add(new ObjectFieldConfiguration(
            SelectionBuilder.Nodes,
            "The entities of the page.",
            TypeReference.Parse($"[{entity.TypeName}!]!"),
            pureResolver: static ctx => ctx.Parent<ConnectionPage>().Nodes));
        type.Fields.Add(new ObjectFieldConfiguration(
            SelectionBuilder.Edges,
            "The edges of the page, one per entity.",
            TypeReference.Parse($"[{entity.EdgeTypeName}!]!"),
            pureResolver: static ctx => ctx.Parent<ConnectionPage>().Edges));
        type.Fields.Add(new ObjectFieldConfiguration(
            "pageInfo",
            "Where the page is among the pages.",
            TypeReference.Parse(GraphQLNames.PageInfo + "!"),
            pureResolver: static ctx => ctx.Parent<ConnectionPage>()));
        type.Fields.Add(new ObjectFieldConfiguration(
            ReadResolvers.TotalCount,
            "How many entities all pages have together, counted on its own when selected; it may differ from the pages when rows change in between.",
            TypeReference.Parse("Int!"),
            pureResolver: static ctx => ctx.Parent<ConnectionPage>().TotalCount
                ?? throw new InvalidOperationException("totalCount was not counted.")));
        return type;
    }

    private static ObjectTypeConfiguration Edge(GraphQLSchemaModel.Entity entity, ILogger logger)
    {
        var type = new ObjectTypeConfiguration(entity.EdgeTypeName, $"An entity of a page of {entity.Set.Name}.");
        type.Fields.Add(new ObjectFieldConfiguration(
            SelectionBuilder.Node,
            "The entity.",
            TypeReference.Parse(entity.TypeName + "!"),
            pureResolver: static ctx => ctx.Parent<ConnectionPage.Edge>().Node));
        type.Fields.Add(new ObjectFieldConfiguration(
            "cursor",
            "The cursor of the entity, for the after argument of the next page.",
            TypeReference.Parse("String!"),
            pureResolver: Guarded(logger, static ctx => ctx.Parent<ConnectionPage.Edge>().Cursor)));
        return type;
    }

    private static ObjectTypeConfiguration PageInfo(ILogger logger)
    {
        var type = new ObjectTypeConfiguration(GraphQLNames.PageInfo, "Where a page is among the pages of a connection.");
        type.Fields.Add(new ObjectFieldConfiguration(
            "hasNextPage",
            "Whether more entities follow the page.",
            TypeReference.Parse("Boolean!"),
            pureResolver: static ctx => ctx.Parent<ConnectionPage>().HasNextPage));
        type.Fields.Add(new ObjectFieldConfiguration(
            "hasPreviousPage",
            "Whether entities come before the page; always false, as pages are only read forwards.",
            TypeReference.Parse("Boolean!"),
            pureResolver: static _ => false));
        type.Fields.Add(new ObjectFieldConfiguration(
            "startCursor",
            "The cursor of the first entity of the page; null when the page is empty.",
            TypeReference.Parse("String"),
            pureResolver: Guarded(logger, static ctx => ctx.Parent<ConnectionPage>().StartCursor)));
        type.Fields.Add(new ObjectFieldConfiguration(
            "endCursor",
            "The cursor of the last entity of the page, the after argument of the next page; null when the page is empty.",
            TypeReference.Parse("String"),
            pureResolver: Guarded(logger, static ctx => ctx.Parent<ConnectionPage>().EndCursor)));
        return type;
    }

    private static EnumTypeConfiguration Enum(GraphQLSchemaModel.EnumModel model)
    {
        var type = new EnumTypeConfiguration(model.Name, runtimeType: model.ClrType);
        foreach (var (name, clrName) in model.Values)
        {
            type.Values.Add(new EnumValueConfiguration(name, runtimeValue: System.Enum.Parse(model.ClrType, clrName)));
        }

        return type;
    }
}
