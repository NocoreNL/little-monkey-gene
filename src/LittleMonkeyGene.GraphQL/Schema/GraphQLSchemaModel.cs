using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// What the GraphQL schema of one database context exposes, built once from EF Core's <see cref="IModel"/> and the
/// entity set descriptors with the same rules as the OData EDM model: the EF model decides the shape (keys,
/// ignored properties), the descriptors supply the typed access, and whatever has no descriptor or no GraphQL
/// equivalent is left out with one warning. Names follow Hot Chocolate's conventions.
/// </summary>
internal sealed class GraphQLSchemaModel
{
    private readonly Dictionary<Type, Entity> _byClrType;
    private readonly Dictionary<string, Entity> _byTypeName;

    private GraphQLSchemaModel(
        GraphQLOptions options,
        IReadOnlyList<Entity> entities,
        IReadOnlyList<EnumModel> enums,
        IReadOnlyList<string> warnings,
        bool limitsNestedCollectionsInDatabase)
    {
        Options = options;
        LimitsNestedCollectionsInDatabase = limitsNestedCollectionsInDatabase;
        Entities = entities;
        Enums = enums;
        Warnings = warnings;
        _byClrType = entities.ToDictionary(e => e.ClrType);
        _byTypeName = entities.ToDictionary(e => e.TypeName, StringComparer.Ordinal);
    }

    /// <summary>
    /// Gets the options the schema was built with.
    /// </summary>
    internal GraphQLOptions Options { get; }

    /// <summary>
    /// Gets a value indicating whether the database limits every nested list of a selection to one more than
    /// <see cref="GraphQLOptions.MaxEntitiesPerField"/>: <see cref="GraphQLOptions.LimitNestedCollectionsInDatabase"/>
    /// when it is set, and otherwise whether the context's provider is one of
    /// <see cref="GraphQLOptions.LateralJoinProviders"/>.
    /// </summary>
    internal bool LimitsNestedCollectionsInDatabase { get; }

    /// <summary>
    /// Gets the entity types in the schema, in the order of their sets.
    /// </summary>
    internal IReadOnlyList<Entity> Entities { get; }

    /// <summary>
    /// Gets the enum types in the schema, in the order they were first met.
    /// </summary>
    internal IReadOnlyList<EnumModel> Enums { get; }

    /// <summary>
    /// Gets one warning per thing left out of the schema.
    /// </summary>
    internal IReadOnlyList<string> Warnings { get; }

    /// <summary>
    /// Builds the schema model and logs its warnings.
    /// </summary>
    /// <param name="model">The EF Core model.</param>
    /// <param name="sets">The entity set descriptors, one per <c>DbSet</c>.</param>
    /// <param name="options">The adapter's options.</param>
    /// <param name="logger">Receives one warning per thing left out of the schema.</param>
    /// <param name="providerName">
    /// The EF Core provider of the context (<c>DbContext.Database.ProviderName</c>), which decides whether nested lists
    /// are limited in the database when <see cref="GraphQLOptions.LimitNestedCollectionsInDatabase"/> is not set (see
    /// <see cref="LimitsInDatabase"/>); <see langword="null"/> when unknown, which loads them in full.
    /// </param>
    /// <param name="canNavigate">
    /// Tells whether the API can follow a navigation, given the parent type, the name, the target type and whether it
    /// is a collection; a navigation it cannot follow is left out with a warning. <see langword="null"/> accepts all.
    /// </param>
    /// <returns>The schema model.</returns>
    /// <exception cref="ArgumentOutOfRangeException">An option is out of range.</exception>
    /// <exception cref="ArgumentException">An entry of <see cref="GraphQLOptions.LateralJoinProviders"/> is <see langword="null"/> or blank.</exception>
    /// <exception cref="InvalidOperationException">
    /// A descriptor does not match the EF model; a key property has no descriptor, no GraphQL scalar or no setter; or
    /// two types or two root fields would have the same name; or a member of an entity type with concurrency has the
    /// field name <c>concurrencyToken</c>.
    /// </exception>
    internal static GraphQLSchemaModel Build(
        IModel model,
        IReadOnlyList<GraphQLEntitySet> sets,
        GraphQLOptions options,
        ILogger logger,
        string? providerName = null,
        Func<Type, string, Type, bool, bool>? canNavigate = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(sets);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);
        options.Validate();

        var builder = new GraphQLSchemaBuilder(model, sets, canNavigate);
        var entities = builder.Build();
        var limit = LimitsInDatabase(options, providerName);
        var schema = new GraphQLSchemaModel(options, entities, builder.Enums, builder.Warnings, limit);
        foreach (var warning in schema.Warnings)
        {
            GraphQLLog.SchemaWarning(logger, warning);
        }

        GraphQLLog.NestedListLimit(
            logger,
            limit,
            providerName ?? "unknown",
            IsLateralJoinProvider(options, providerName) ? "is in" : "is not in",
            options.LimitNestedCollectionsInDatabase?.ToString() ?? "default");

        return schema;
    }

    /// <summary>
    /// Tells whether nested lists that select a navigation, which need <c>APPLY</c> or <c>LATERAL</c>, are limited in
    /// the database: as <see cref="GraphQLOptions.LimitNestedCollectionsInDatabase"/> says where it is set, and
    /// otherwise exactly when the provider is one of <see cref="GraphQLOptions.LateralJoinProviders"/>; an unknown
    /// provider loads them in full.
    /// </summary>
    /// <param name="options">The adapter's options.</param>
    /// <param name="providerName">The EF Core provider's name, <c>DbContext.Database.ProviderName</c>, or <see langword="null"/> when it is not known.</param>
    /// <returns><see langword="true"/> when the database limits them, <see langword="false"/> when they are loaded in full and counted afterwards.</returns>
    internal static bool LimitsInDatabase(GraphQLOptions options, string? providerName)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.LimitNestedCollectionsInDatabase ?? IsLateralJoinProvider(options, providerName);
    }

    /// <summary>
    /// Tells whether a provider is one of <see cref="GraphQLOptions.LateralJoinProviders"/>; an unknown one is not.
    /// </summary>
    /// <param name="options">The adapter's options.</param>
    /// <param name="providerName">The EF Core provider's name, or <see langword="null"/> when it is not known.</param>
    /// <returns><see langword="true"/> when the provider is listed.</returns>
    internal static bool IsLateralJoinProvider(GraphQLOptions options, string? providerName)
    {
        ArgumentNullException.ThrowIfNull(options);
        return providerName is not null && options.LateralJoinProviders.Contains(providerName);
    }

    /// <summary>
    /// Finds the entity type of a CLR type.
    /// </summary>
    /// <param name="clrType">The CLR type.</param>
    /// <returns>The entity type, or <see langword="null"/> if it is not in the schema.</returns>
    internal Entity? Find(Type clrType) => _byClrType.GetValueOrDefault(clrType);

    /// <summary>
    /// Finds an entity type by its GraphQL type name.
    /// </summary>
    /// <param name="graphQLTypeName">The GraphQL object type name, such as <c>Product</c>.</param>
    /// <returns>The entity type, or <see langword="null"/> if no entity type has that name.</returns>
    internal Entity? FindByTypeName(string graphQLTypeName) => _byTypeName.GetValueOrDefault(graphQLTypeName);

    /// <summary>
    /// An entity type in the schema, with the GraphQL names of its type, root fields and members.
    /// </summary>
    internal sealed class Entity
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="Entity"/> class.
        /// </summary>
        /// <param name="set">The entity set descriptor.</param>
        /// <param name="keys">The key properties, in the order of the EF Core key.</param>
        /// <param name="scalars">The scalar properties, keys included, in the order of the EF Core model.</param>
        /// <param name="insertInputs">The properties an insert takes.</param>
        /// <param name="updateInputs">The properties an update can change.</param>
        /// <param name="concurrencyTokenNames">
        /// The names of the entity type's concurrency-token properties in the EF Core model, shadow ones included.
        /// </param>
        internal Entity(
            GraphQLEntitySet set,
            IReadOnlyList<Scalar> keys,
            IReadOnlyList<Scalar> scalars,
            IReadOnlyList<Scalar> insertInputs,
            IReadOnlyList<Scalar> updateInputs,
            IReadOnlySet<string> concurrencyTokenNames)
        {
            Set = set;
            TypeName = set.ClrType.Name;
            ListField = GraphQLNames.ToCamelCase(set.Name);
            LookupField = GraphQLNames.ToCamelCase(set.ClrType.Name);
            ConnectionTypeName = set.Name + "Connection";
            EdgeTypeName = set.Name + "Edge";
            FilterTypeName = TypeName + "FilterInput";
            ReferenceFilterTypeName = TypeName + "ReferenceFilterInput";
            ListFilterTypeName = TypeName + "ListFilterInput";
            SortTypeName = TypeName + "SortInput";
            InsertField = "create" + TypeName;
            InsertInputTypeName = "Create" + TypeName + "Input";
            InsertPayloadTypeName = "Create" + TypeName + "Payload";
            UpdateField = "update" + TypeName;
            UpdateInputTypeName = "Update" + TypeName + "Input";
            UpdatePayloadTypeName = "Update" + TypeName + "Payload";
            DeleteField = "delete" + TypeName;
            DeleteInputTypeName = "Delete" + TypeName + "Input";
            DeletePayloadTypeName = "Delete" + TypeName + "Payload";
            Keys = keys;
            Scalars = scalars;
            InsertInputs = insertInputs;
            UpdateInputs = updateInputs;
            ConcurrencyTokenNames = concurrencyTokenNames;

            // An input object type needs at least one field.
            CanInsert = set.CanCreateInstance && insertInputs.Count > 0;
        }

        /// <summary>
        /// Gets the entity set descriptor.
        /// </summary>
        internal GraphQLEntitySet Set { get; }

        /// <summary>
        /// Gets the CLR type of the entities.
        /// </summary>
        internal Type ClrType => Set.ClrType;

        /// <summary>
        /// Gets the name of the GraphQL object type, the CLR type's name (<c>Product</c>).
        /// </summary>
        internal string TypeName { get; }

        /// <summary>
        /// Gets the name of the root list field, the set's name in camelCase (<c>products</c>).
        /// </summary>
        internal string ListField { get; }

        /// <summary>
        /// Gets the name of the root key lookup field, the type's name in camelCase (<c>product</c>).
        /// </summary>
        internal string LookupField { get; }

        /// <summary>
        /// Gets the name of the connection type of the root list field, the set's name followed by <c>Connection</c>
        /// (<c>ProductsConnection</c>).
        /// </summary>
        internal string ConnectionTypeName { get; }

        /// <summary>
        /// Gets the name of the edge type of the connection, the set's name followed by <c>Edge</c> (<c>ProductsEdge</c>).
        /// </summary>
        internal string EdgeTypeName { get; }

        /// <summary>
        /// Gets the name of the input type of a <c>where</c> over the entity type (<c>ProductFilterInput</c>).
        /// </summary>
        internal string FilterTypeName { get; }

        /// <summary>
        /// Gets the name of the input type that filters a reference navigation to the entity type
        /// (<c>ProductReferenceFilterInput</c>): the fields of <see cref="FilterTypeName"/> and <c>eq</c> / <c>neq</c>.
        /// </summary>
        internal string ReferenceFilterTypeName { get; }

        /// <summary>
        /// Gets the name of the input type that filters a collection navigation to the entity type
        /// (<c>ProductListFilterInput</c>), with <c>some</c>, <c>all</c> and <c>none</c>.
        /// </summary>
        internal string ListFilterTypeName { get; }

        /// <summary>
        /// Gets the name of the input type of an <c>order</c> over the entity type (<c>ProductSortInput</c>).
        /// </summary>
        internal string SortTypeName { get; }

        /// <summary>
        /// Gets the name of the insert mutation, <c>create</c> followed by the type's name (<c>createProduct</c>).
        /// </summary>
        internal string InsertField { get; }

        /// <summary>
        /// Gets the name of the input type of the insert mutation (<c>CreateProductInput</c>).
        /// </summary>
        internal string InsertInputTypeName { get; }

        /// <summary>
        /// Gets the name of the payload type of the insert mutation (<c>CreateProductPayload</c>), which holds the new
        /// entity's key fields and the entity itself, under <see cref="LookupField"/>.
        /// </summary>
        internal string InsertPayloadTypeName { get; }

        /// <summary>
        /// Gets the name of the update mutation, <c>update</c> followed by the type's name (<c>updateProduct</c>).
        /// </summary>
        internal string UpdateField { get; }

        /// <summary>
        /// Gets the name of the input type of the update mutation (<c>UpdateProductInput</c>), which holds the key
        /// fields, a field per update input property and, when the entity type has concurrency, the
        /// <c>concurrencyToken</c> field.
        /// </summary>
        internal string UpdateInputTypeName { get; }

        /// <summary>
        /// Gets the name of the payload type of the update mutation (<c>UpdateProductPayload</c>), which holds the
        /// updated entity's key fields and the entity itself, under <see cref="LookupField"/>.
        /// </summary>
        internal string UpdatePayloadTypeName { get; }

        /// <summary>
        /// Gets the name of the delete mutation, <c>delete</c> followed by the type's name (<c>deleteProduct</c>); every
        /// entity type has one, as every entity type has a key.
        /// </summary>
        internal string DeleteField { get; }

        /// <summary>
        /// Gets the name of the input type of the delete mutation (<c>DeleteProductInput</c>), which holds the key
        /// fields and, when the entity type has concurrency, the <c>concurrencyToken</c> field.
        /// </summary>
        internal string DeleteInputTypeName { get; }

        /// <summary>
        /// Gets the name of the payload type of the delete mutation (<c>DeleteProductPayload</c>), which holds the
        /// deleted entity's key fields.
        /// </summary>
        internal string DeletePayloadTypeName { get; }

        /// <summary>
        /// Gets the key properties, in the order of the EF Core key; each is an argument of the lookup field.
        /// </summary>
        internal IReadOnlyList<Scalar> Keys { get; }

        /// <summary>
        /// Gets the scalar properties, keys included, in the order of the EF Core model.
        /// </summary>
        internal IReadOnlyList<Scalar> Scalars { get; }

        /// <summary>
        /// Gets the navigations to other entity types in the schema.
        /// </summary>
        internal IReadOnlyList<Navigation> Navigations { get; private set; } = [];

        /// <summary>
        /// Gets a value indicating whether the entity type gets an insert mutation: its set can create entities and an
        /// insert has at least one property to take.
        /// </summary>
        internal bool CanInsert { get; }

        /// <summary>
        /// Gets the properties an insert takes: those the descriptor can write that the database does not always set itself
        /// (not a generated key, not generated on insert and update, not computed) and that are not concurrency tokens,
        /// which the database or a host hook supplies. A property with a database default, which applies when the input
        /// leaves it out, and one generated only on update are taken.
        /// </summary>
        internal IReadOnlyList<Scalar> InsertInputs { get; }

        /// <summary>
        /// Gets a value indicating whether the entity type gets an update mutation: an update has at least one property
        /// to change.
        /// </summary>
        internal bool CanUpdate => UpdateInputs.Count > 0;

        /// <summary>
        /// Gets the properties an update can change: those the descriptor can write that are not part of the key, not a
        /// concurrency token, and whose value the database never generates (the core refuses to change a property
        /// generated on insert or on update, or a computed one).
        /// </summary>
        internal IReadOnlyList<Scalar> UpdateInputs { get; }

        /// <summary>
        /// Gets the names of the entity type's concurrency-token properties in the EF Core model, shadow ones
        /// included; empty when it has none.
        /// </summary>
        internal IReadOnlySet<string> ConcurrencyTokenNames { get; }

        /// <summary>
        /// Gets a value indicating whether the entity type has concurrency: at least one concurrency token, which its
        /// object type gives as the <c>concurrencyToken</c> field.
        /// </summary>
        internal bool HasConcurrency => ConcurrencyTokenNames.Count > 0;

        /// <summary>
        /// Sets the navigations, once every entity type exists.
        /// </summary>
        /// <param name="navigations">The navigations.</param>
        internal void SetNavigations(IReadOnlyList<Navigation> navigations) => Navigations = navigations;
    }

    /// <summary>
    /// A scalar property in the schema.
    /// </summary>
    /// <param name="Name">The property's name in the EF Core model and its descriptor.</param>
    /// <param name="FieldName">The GraphQL field name, in camelCase.</param>
    /// <param name="ClrType">The CLR type of the property, possibly <see cref="Nullable{T}"/>.</param>
    /// <param name="IsNullable">Whether the EF Core model allows null.</param>
    /// <param name="TypeName">The name of the Hot Chocolate scalar or of the GraphQL enum.</param>
    /// <param name="Enum">The enum type, if the property is an enum.</param>
    /// <param name="IsGenerated">
    /// Whether the database generates the property's value, on insert, on update or both (EF Core's <c>ValueGenerated</c>
    /// is not <c>Never</c>); the core refuses to change such a property in an update.
    /// </param>
    /// <param name="Descriptor">
    /// The property's descriptor, through which every read, comparison and write of the property goes, so that a
    /// property the schema left out can never be reached.
    /// </param>
    internal sealed record Scalar(string Name, string FieldName, Type ClrType, bool IsNullable, string TypeName, EnumModel? Enum, bool IsGenerated, IGraphQLProperty Descriptor);

    /// <summary>
    /// A navigation in the schema.
    /// </summary>
    /// <param name="Name">The navigation's name in the EF Core model and its descriptor.</param>
    /// <param name="FieldName">The GraphQL field name, in camelCase.</param>
    /// <param name="IsCollection">Whether it leads to a list.</param>
    /// <param name="Target">The entity type it leads to.</param>
    /// <param name="Descriptor">
    /// The navigation's descriptor, through which every read of the navigation goes, so that a navigation the schema
    /// left out can never be reached.
    /// </param>
    internal sealed record Navigation(string Name, string FieldName, bool IsCollection, Entity Target, IGraphQLNavigation Descriptor)
    {
        /// <summary>
        /// Gets a value indicating whether the field is nullable: a reference always is, whatever EF Core says,
        /// because the target's filters can hide it; a list never is.
        /// </summary>
        internal bool IsNullable => !IsCollection;
    }

    /// <summary>
    /// A GraphQL enum type for a CLR enum.
    /// </summary>
    /// <param name="Name">The GraphQL type name, the CLR enum's name.</param>
    /// <param name="ClrType">The CLR enum type.</param>
    /// <param name="Values">The GraphQL value names, in UPPER_SNAKE_CASE, with the CLR member names they stand for.</param>
    internal sealed record EnumModel(string Name, Type ClrType, IReadOnlyList<(string Name, string ClrName)> Values);
}
