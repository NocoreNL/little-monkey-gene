using HotChocolate;
using HotChocolate.Language;
using HotChocolate.Types;
using HotChocolate.Types.Descriptors;
using HotChocolate.Types.Descriptors.Configurations;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// Builds the Hot Chocolate types of a schema model: an object type per entity type with its scalar and navigation
/// fields, a connection and an edge type per entity set, the shared <c>PageInfo</c>, an enum type per CLR enum, the
/// filter input types of <see cref="FilterInputFactory"/>, and a <c>Query</c> type with a root list field (with
/// <c>where</c> and <c>first</c>) and a key lookup field per entity set.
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

        types.AddRange(FilterInputFactory.Create(schema));
        types.Add(ObjectType.CreateUnsafe(PageInfo()));
        var query = new ObjectTypeConfiguration("Query");
        foreach (var entity in schema.Entities)
        {
            types.Add(ObjectType.CreateUnsafe(Entity(entity, schema.Options)));
            types.Add(ObjectType.CreateUnsafe(Connection(entity)));
            types.Add(ObjectType.CreateUnsafe(Edge(entity)));
            query.Fields.Add(List(schema, entity, logger));
            query.Fields.Add(Lookup(schema, entity, logger));
        }

        types.Add(ObjectType.CreateUnsafe(query));
        return types;
    }

    private static ObjectFieldConfiguration List(GraphQLSchemaModel schema, GraphQLSchemaModel.Entity entity, ILogger logger)
    {
        var field = new ObjectFieldConfiguration(
            entity.ListField,
            $"The {entity.Set.Name} the caller may see, a page at a time, ordered by key.",
            TypeReference.Parse(entity.ConnectionTypeName),
            resolver: ReadResolvers.List(schema, entity, logger));
        field.Arguments.Add(new ArgumentConfiguration(
            WhereTranslator.Argument,
            $"Conditions the {entity.Set.Name} must meet; through navigations they see only what the caller may see.",
            TypeReference.Parse(entity.FilterTypeName)));
        field.Arguments.Add(new ArgumentConfiguration(
            ReadResolvers.First,
            $"The most entities to return; at most and by default {schema.Options.PageSize}.",
            TypeReference.Parse("Int")));
        field.Directives.Add(new DirectiveConfiguration(new DirectiveNode(
            "listSize",
            new ArgumentNode("slicingArguments", new ListValueNode(new StringValueNode(ReadResolvers.First))),
            new ArgumentNode("slicingArgumentDefaultValue", schema.Options.PageSize),
            new ArgumentNode("sizedFields", new ListValueNode(new StringValueNode(SelectionBuilder.Edges), new StringValueNode(SelectionBuilder.Nodes))),
            new ArgumentNode("requireOneSlicingArgument", false))));
        return field;
    }

    private static ObjectFieldConfiguration Lookup(GraphQLSchemaModel schema, GraphQLSchemaModel.Entity entity, ILogger logger)
    {
        var field = new ObjectFieldConfiguration(
            entity.LookupField,
            $"The {entity.TypeName} with the given key, or null when there is none the caller may see.",
            TypeReference.Parse(entity.TypeName),
            resolver: ReadResolvers.Lookup(schema, entity, logger));
        foreach (var key in entity.Keys)
        {
            field.Arguments.Add(new ArgumentConfiguration(
                key.FieldName,
                $"The {key.FieldName} of the {entity.TypeName}.",
                TypeReference.Parse(key.TypeName + "!")));
        }

        return field;
    }

    private static ObjectTypeConfiguration Entity(GraphQLSchemaModel.Entity entity, GraphQLApiOptions options)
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

        return type;
    }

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
        return type;
    }

    private static ObjectTypeConfiguration Edge(GraphQLSchemaModel.Entity entity)
    {
        var type = new ObjectTypeConfiguration(entity.EdgeTypeName, $"An entity of a page of {entity.Set.Name}.");
        type.Fields.Add(new ObjectFieldConfiguration(
            SelectionBuilder.Node,
            "The entity.",
            TypeReference.Parse(entity.TypeName + "!"),
            pureResolver: static ctx => ctx.Parent<ConnectionPage.Edge>().Node));
        return type;
    }

    private static ObjectTypeConfiguration PageInfo()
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
