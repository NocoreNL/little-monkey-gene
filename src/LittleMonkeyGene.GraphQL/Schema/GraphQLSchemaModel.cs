using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// What the GraphQL schema of one database context exposes, built once from EF Core's <see cref="IModel"/> and Core's
/// entity sets with the same rules as the OData EDM model: the EF model decides the shape (keys, ignored properties),
/// the sets' descriptors supply the typed access, and whatever has no descriptor or no GraphQL equivalent is left out
/// with one warning. Each entity type holds its set, through which the resolvers look up and write entities, and the
/// adapter's <see cref="GraphQLSetAccess"/> to it, through which they read pages. Names follow Hot Chocolate's
/// conventions.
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
        bool limitsNestedCollectionsInDatabase,
        BuiltOperations operations)
    {
        Options = options;
        Operations = operations.Operations;
        Records = operations.Records;
        OperationScalars = operations.Scalars;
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
    /// Gets the operations in the schema, functions as <c>Query</c> fields and actions as <c>Mutation</c> fields, in
    /// the order of the API model; none when the context has no operation table.
    /// </summary>
    internal IReadOnlyList<OperationModel> Operations { get; }

    /// <summary>
    /// Gets a value indicating whether the <c>Query</c> type has a field: the root fields of an entity set that is not
    /// nested-only, or a function.
    /// </summary>
    internal bool HasQueryFields => Entities.Any(e => !e.NestedOnly) || Operations.Any(o => !o.IsMutation);

    /// <summary>
    /// Gets the records the operations take or return, in the order they were first met.
    /// </summary>
    internal IReadOnlyList<RecordModel> Records { get; }

    /// <summary>
    /// Gets the names of the scalars the operations' arguments and results use, which the schema registers beside
    /// those of the entity types.
    /// </summary>
    internal IReadOnlyCollection<string> OperationScalars { get; }

    /// <summary>
    /// Builds the schema model and logs its warnings.
    /// </summary>
    /// <param name="model">The EF Core model.</param>
    /// <param name="sets">Core's entity sets, one per <c>DbSet</c>, built with <see cref="GraphQLProtocol"/>.</param>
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
    /// <param name="operations">The operations of the API model; <see langword="null"/> for none.</param>
    /// <param name="entries">
    /// The entries of the context's operation table, which describe the operations' parameters and records;
    /// <see langword="null"/> when the context has no table, which leaves every operation out.
    /// </param>
    /// <param name="configured">
    /// The API model whose configuration applies: hidden sets and navigations are left out without a warning, and a
    /// nested-only set keeps its object type, for the navigations that lead to it, but gets no root fields and no
    /// mutations. <see langword="null"/> applies no configuration.
    /// </param>
    /// <returns>The schema model.</returns>
    /// <exception cref="ArgumentOutOfRangeException">An option is out of range.</exception>
    /// <exception cref="ArgumentException">An entry of <see cref="GraphQLOptions.LateralJoinProviders"/> is <see langword="null"/> or blank.</exception>
    /// <exception cref="InvalidOperationException">
    /// A descriptor does not match the EF model; a key property has no descriptor, no GraphQL scalar or no setter; or
    /// two types or two root fields would have the same name; or a member of an entity type with concurrency has the
    /// field name <c>concurrencyToken</c>; or an operation has a field name that is not a GraphQL name, a parameter or
    /// result type without a GraphQL scalar, enum or record, or a parameter whose field name another argument or input
    /// field of the operation takes (a key field, <c>concurrencyToken</c>, a list argument or another parameter).
    /// </exception>
    internal static GraphQLSchemaModel Build(
        IModel model,
        IReadOnlyList<EntitySet> sets,
        GraphQLOptions options,
        ILogger logger,
        string? providerName = null,
        Func<Type, string, Type, bool, bool>? canNavigate = null,
        IReadOnlyList<OperationBinding>? operations = null,
        IReadOnlyList<OperationEntry>? entries = null,
        ApiModel? configured = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(sets);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);
        options.Validate();

        var builder = new GraphQLSchemaBuilder(model, sets, canNavigate, configured);
        var entities = builder.Build(operations ?? [], entries);
        var limit = LimitsInDatabase(options, providerName);
        var schema = new GraphQLSchemaModel(options, entities, builder.Enums, builder.Warnings, limit, builder.Operations);
        foreach (var warning in schema.Warnings)
        {
            GraphQLLog.SchemaWarning(logger, warning);
        }

        var listed = IsLateralJoinProvider(options, providerName) ? "is in" : "is not in";
        var option = options.LimitNestedCollectionsInDatabase?.ToString() ?? "default";
        GraphQLLog.NestedListLimit(logger, limit, providerName ?? "unknown", listed, option);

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
        private readonly Dictionary<string, Scalar> _scalarsByField;
        private readonly Dictionary<string, Scalar> _insertInputsByField;
        private readonly Dictionary<string, Scalar> _updateInputsByField;
        private readonly HashSet<string> _keyFields;
        private Dictionary<string, Navigation> _navigationsByField = new(StringComparer.Ordinal);
        private Dictionary<string, Navigation> _navigationsByClrName = new(StringComparer.Ordinal);
        private IReadOnlyList<MutationKind>? _mutations;
        private IReadOnlyList<(string Name, string What)>? _reservedTypeNames;

        /// <summary>
        /// Initializes a new instance of the <see cref="Entity"/> class.
        /// </summary>
        /// <param name="set">The entity set, as Core built it with <see cref="GraphQLProtocol"/>.</param>
        /// <param name="access">What the adapter does with the set, at its entity type.</param>
        /// <param name="keys">The key properties, in the order of the EF Core key.</param>
        /// <param name="scalars">The scalar properties, keys included, in the order of the EF Core model.</param>
        /// <param name="insertInputs">The properties an insert takes.</param>
        /// <param name="updateInputs">The properties an update takes.</param>
        /// <param name="concurrencyTokenNames">
        /// The names of the entity type's concurrency-token properties in the EF Core model, shadow ones included.
        /// </param>
        internal Entity(
            EntitySet set,
            GraphQLSetAccess access,
            IReadOnlyList<Scalar> keys,
            IReadOnlyList<Scalar> scalars,
            IReadOnlyList<Scalar> insertInputs,
            IReadOnlyList<Scalar> updateInputs,
            IReadOnlySet<string> concurrencyTokenNames)
        {
            Set = set;
            Access = access;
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
            _scalarsByField = ByName(scalars, s => s.FieldName);
            _insertInputsByField = ByName(insertInputs, s => s.FieldName);
            _updateInputsByField = ByName(updateInputs, s => s.FieldName);
            _keyFields = new HashSet<string>(keys.Select(k => k.FieldName), StringComparer.Ordinal);

            // An input object type needs at least one field.
            CanInsert = set.CanCreate && insertInputs.Count > 0;
        }

        /// <summary>
        /// Gets the entity set, Core's descriptor of the entity type's properties and navigations, through which the
        /// lookup field, the mutations and the committed fallback reach the caller.
        /// </summary>
        internal EntitySet Set { get; }

        /// <summary>
        /// Gets what the adapter does with the set beyond what the set does itself: the reads of the root list field
        /// and the translation of a <c>where</c>, at the set's entity type.
        /// </summary>
        internal GraphQLSetAccess Access { get; }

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
        /// Gets a value indicating whether the API configuration makes the entity type nested-only: its object type is
        /// reached through navigations alone, so it has no root list or lookup field and no mutations.
        /// </summary>
        internal bool NestedOnly { get; init; }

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
        /// Gets the properties an update takes (<see cref="ExposedProperty{TProperty}.CanUpdate"/>): those an insert takes
        /// that are not part of the primary key and whose value the database never generates (the core refuses to
        /// change a property generated on insert or on update, or a computed one). An alternate key is taken, and the
        /// core refuses to change it.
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
        /// Gets the mutations the entity type has, in the order they are written: none when it is nested-only;
        /// otherwise an insert when it <see cref="CanInsert"/>, an update when it <see cref="CanUpdate"/>, and always a
        /// delete. Computed on first read, as <see cref="NestedOnly"/> is set after the constructor.
        /// </summary>
        internal IReadOnlyList<MutationKind> Mutations => _mutations ??= ListMutations();

        /// <summary>
        /// Gets the type names the schema reserves for the entity type besides its object type's, each with how a clash
        /// names it, in the order they are reserved: the connection, edge, filter, reference filter, list filter and
        /// sort types, then the input and payload types of each of its <see cref="Mutations"/>. The reference filter,
        /// list filter and sort names are reserved even when their types are not created. Computed on first read, as
        /// <see cref="NestedOnly"/> is set after the constructor.
        /// </summary>
        internal IReadOnlyList<(string Name, string What)> ReservedTypeNames => _reservedTypeNames ??= ListReservedTypeNames();

        /// <summary>
        /// Sets the navigations, once every entity type exists.
        /// </summary>
        /// <param name="navigations">The navigations.</param>
        internal void SetNavigations(IReadOnlyList<Navigation> navigations)
        {
            Navigations = navigations;
            _navigationsByField = ByName(navigations, n => n.FieldName);
            _navigationsByClrName = ByName(navigations, n => n.Name);
        }

        /// <summary>
        /// Gives the name of the field of one of the entity type's mutations.
        /// </summary>
        /// <param name="kind">The mutation.</param>
        /// <returns><see cref="InsertField"/>, <see cref="UpdateField"/> or <see cref="DeleteField"/>.</returns>
        internal string MutationField(MutationKind kind) => kind switch
        {
            MutationKind.Insert => InsertField,
            MutationKind.Update => UpdateField,
            _ => DeleteField,
        };

        /// <summary>
        /// Gives the name of the input type of one of the entity type's mutations.
        /// </summary>
        /// <param name="kind">The mutation.</param>
        /// <returns><see cref="InsertInputTypeName"/>, <see cref="UpdateInputTypeName"/> or <see cref="DeleteInputTypeName"/>.</returns>
        internal string InputTypeName(MutationKind kind) => kind switch
        {
            MutationKind.Insert => InsertInputTypeName,
            MutationKind.Update => UpdateInputTypeName,
            _ => DeleteInputTypeName,
        };

        /// <summary>
        /// Gives the name of the payload type of one of the entity type's mutations.
        /// </summary>
        /// <param name="kind">The mutation.</param>
        /// <returns><see cref="InsertPayloadTypeName"/>, <see cref="UpdatePayloadTypeName"/> or <see cref="DeletePayloadTypeName"/>.</returns>
        internal string PayloadTypeName(MutationKind kind) => kind switch
        {
            MutationKind.Insert => InsertPayloadTypeName,
            MutationKind.Update => UpdatePayloadTypeName,
            _ => DeletePayloadTypeName,
        };

        /// <summary>
        /// Finds a scalar property by its GraphQL field name.
        /// </summary>
        /// <param name="fieldName">The field name.</param>
        /// <returns>The scalar property, or <see langword="null"/> when no scalar property has that field name.</returns>
        internal Scalar? ScalarByField(string fieldName) => _scalarsByField.GetValueOrDefault(fieldName);

        /// <summary>
        /// Finds a navigation by its GraphQL field name.
        /// </summary>
        /// <param name="fieldName">The field name.</param>
        /// <returns>The navigation, or <see langword="null"/> when no navigation has that field name.</returns>
        internal Navigation? NavigationByField(string fieldName) => _navigationsByField.GetValueOrDefault(fieldName);

        /// <summary>
        /// Finds a navigation by its name in the EF Core model and its descriptor.
        /// </summary>
        /// <param name="clrName">The navigation's name.</param>
        /// <returns>The navigation, or <see langword="null"/> when no navigation has that name.</returns>
        internal Navigation? NavigationByClrName(string clrName) => _navigationsByClrName.GetValueOrDefault(clrName);

        /// <summary>
        /// Finds a property an insert takes by its GraphQL field name.
        /// </summary>
        /// <param name="fieldName">The field name.</param>
        /// <returns>The property, or <see langword="null"/> when an insert takes none with that field name.</returns>
        internal Scalar? InsertInput(string fieldName) => _insertInputsByField.GetValueOrDefault(fieldName);

        /// <summary>
        /// Finds a property an update takes by its GraphQL field name.
        /// </summary>
        /// <param name="fieldName">The field name.</param>
        /// <returns>The property, or <see langword="null"/> when an update takes none with that field name.</returns>
        internal Scalar? UpdateInput(string fieldName) => _updateInputsByField.GetValueOrDefault(fieldName);

        /// <summary>
        /// Tells whether a GraphQL field name is the field name of a key property.
        /// </summary>
        /// <param name="fieldName">The field name.</param>
        /// <returns><see langword="true"/> when a key property has that field name.</returns>
        internal bool IsKeyField(string fieldName) => _keyFields.Contains(fieldName);

        private static Dictionary<string, T> ByName<T>(IEnumerable<T> items, Func<T, string> name)
        {
            // The first with a name wins, as a scan from the start would find it.
            var byName = new Dictionary<string, T>(StringComparer.Ordinal);
            foreach (var item in items)
            {
                byName.TryAdd(name(item), item);
            }

            return byName;
        }

        private List<MutationKind> ListMutations()
        {
            var mutations = new List<MutationKind>(3);
            if (NestedOnly)
            {
                return mutations;
            }

            if (CanInsert)
            {
                mutations.Add(MutationKind.Insert);
            }

            if (CanUpdate)
            {
                mutations.Add(MutationKind.Update);
            }

            mutations.Add(MutationKind.Delete);
            return mutations;
        }

        private List<(string Name, string What)> ListReservedTypeNames()
        {
            var names = new List<(string Name, string What)>
            {
                (ConnectionTypeName, $"the connection type of entity set '{Set.Name}'"),
                (EdgeTypeName, $"the edge type of entity set '{Set.Name}'"),
                (FilterTypeName, $"the filter input type of entity type {TypeName}"),
                (ReferenceFilterTypeName, $"the reference filter input type of entity type {TypeName}"),
                (ListFilterTypeName, $"the list filter input type of entity type {TypeName}"),
                (SortTypeName, $"the sort input type of entity type {TypeName}"),
            };
            foreach (var kind in Mutations)
            {
                var verb = kind switch
                {
                    MutationKind.Insert => "insert",
                    MutationKind.Update => "update",
                    _ => "delete",
                };
                names.Add((InputTypeName(kind), $"the {verb} input type of entity type {TypeName}"));
                names.Add((PayloadTypeName(kind), $"the {verb} payload type of entity type {TypeName}"));
            }

            return names;
        }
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
    /// <param name="Descriptor">
    /// The property's descriptor, through which every read, comparison and write of the property goes, so that a
    /// property the schema left out can never be reached.
    /// </param>
    internal sealed record Scalar(string Name, string FieldName, Type ClrType, bool IsNullable, string TypeName, EnumModel? Enum, EntityProperty Descriptor);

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
    internal sealed record Navigation(string Name, string FieldName, bool IsCollection, Entity Target, EntityNavigation Descriptor)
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

    /// <summary>
    /// The operations of a schema model and what they need besides the entity types.
    /// </summary>
    /// <param name="Operations">The operations.</param>
    /// <param name="Records">The records they take or return.</param>
    /// <param name="Scalars">The names of the scalars their arguments and results use.</param>
    internal sealed record BuiltOperations(IReadOnlyList<OperationModel> Operations, IReadOnlyList<RecordModel> Records, IReadOnlyCollection<string> Scalars);

    /// <summary>
    /// An operation in the schema: a root field of <c>Query</c> for a function and of <c>Mutation</c> for an action.
    /// </summary>
    internal sealed class OperationModel
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="OperationModel"/> class.
        /// </summary>
        /// <param name="core">Core's operation.</param>
        /// <param name="entry">The operation's entry in the operation table.</param>
        /// <param name="fieldName">The root field's name.</param>
        /// <param name="bound">The entity type the operation is bound to, or <see langword="null"/> when it is unbound.</param>
        /// <param name="resultEntity">The entity type of the result, or <see langword="null"/> when it returns no entities.</param>
        /// <param name="arguments">The parameters, as arguments of a function's field or fields of an action's input.</param>
        /// <param name="inputTypeName">The name of the action's input type, or <see langword="null"/>.</param>
        /// <param name="resultTypeName">The type of the root field.</param>
        /// <param name="resultValue">The value result, or <see langword="null"/> when the result is not a value.</param>
        internal OperationModel(
            OperationBinding core,
            OperationEntry entry,
            string fieldName,
            Entity? bound,
            Entity? resultEntity,
            IReadOnlyList<OperationArgument> arguments,
            string? inputTypeName,
            string resultTypeName,
            ValueModel? resultValue)
        {
            Core = core;
            Entry = entry;
            FieldName = fieldName;
            Bound = bound;
            ResultEntity = resultEntity;
            Arguments = arguments;
            InputTypeName = inputTypeName;
            ResultTypeName = resultTypeName;
            ResultValue = resultValue;
        }

        /// <summary>
        /// Gets Core's operation, which is invoked.
        /// </summary>
        internal OperationBinding Core { get; }

        /// <summary>
        /// Gets the operation's entry in the operation table, which builds its arguments record.
        /// </summary>
        internal OperationEntry Entry { get; }

        /// <summary>
        /// Gets the root field's name: the operation's name in camelCase, followed by the entity type's name when it is
        /// bound to an entity (<c>discontinueProduct</c>), or by the set's name when it is bound to a collection and its
        /// name does not already end with it (<c>archiveDiscontinuedProducts</c>, <c>cheapProducts</c>).
        /// </summary>
        internal string FieldName { get; }

        /// <summary>
        /// Gets a value indicating whether the field is a field of <c>Mutation</c>, as an action's is.
        /// </summary>
        internal bool IsMutation => Core.Kind == OperationKind.Action;

        /// <summary>
        /// Gets the entity type the operation is bound to, or <see langword="null"/> when it is unbound.
        /// </summary>
        internal Entity? Bound { get; }

        /// <summary>
        /// Gets the entity type of the result (a connection, an entity or a list of them), or <see langword="null"/>
        /// when the operation returns no entities.
        /// </summary>
        internal Entity? ResultEntity { get; }

        /// <summary>
        /// Gets the parameters: the field's arguments for a function, after the key arguments of one bound to an entity;
        /// the input's fields for an action, after the key fields of one bound to an entity.
        /// </summary>
        internal IReadOnlyList<OperationArgument> Arguments { get; }

        /// <summary>
        /// Gets the name of the input type of an action (<c>DiscontinueProductInput</c>), the field's name in
        /// PascalCase followed by <c>Input</c>; <see langword="null"/> for a function, and for an action without
        /// parameters that is not bound to an entity, which takes no <c>input</c>.
        /// </summary>
        internal string? InputTypeName { get; }

        /// <summary>
        /// Gets the type of the root field as Hot Chocolate parses it (<c>ProductsConnection</c>, <c>Int</c>,
        /// <c>[Int!]</c>): always nullable at the field, like every root field, so that a failed operation is null with
        /// its error alone; <c>Boolean</c> for an action without a result. The C# nullability of a value result applies
        /// to its list elements and record members.
        /// </summary>
        internal string ResultTypeName { get; }

        /// <summary>
        /// Gets the value the operation returns, or <see langword="null"/> when it returns entities or nothing.
        /// </summary>
        internal ValueModel? ResultValue { get; }
    }

    /// <summary>
    /// A parameter of an operation, as an argument of a function's field or a field of an action's input, or a member
    /// of an argument record, as a field of its input type.
    /// </summary>
    /// <param name="FieldName">The GraphQL name, the member's name in camelCase.</param>
    /// <param name="MemberName">The member's name, under which the operation table takes its value.</param>
    /// <param name="Value">The value's type.</param>
    internal sealed record OperationArgument(string FieldName, string MemberName, ValueModel Value)
    {
        /// <summary>
        /// Gets the argument's GraphQL type as Hot Chocolate parses it (<c>Float!</c>, <c>[WindowInput!]</c>).
        /// </summary>
        internal string Type => Value.TypeReference;
    }

    /// <summary>
    /// A member of a result record, as a field of its object type.
    /// </summary>
    /// <param name="FieldName">The GraphQL name, the member's name in camelCase.</param>
    /// <param name="Index">The member's index in the record entry's members, which reads it.</param>
    /// <param name="Value">The value's type.</param>
    internal sealed record RecordField(string FieldName, int Index, ValueModel Value);

    /// <summary>
    /// The type of a value an operation takes or returns: a scalar, an enum or a record, or a list of one of them.
    /// </summary>
    /// <param name="ClrType">The CLR type of one value, not <see cref="Nullable{T}"/> (the element type of a list).</param>
    /// <param name="IsNullable">Whether the value, or the list, may be <see langword="null"/> or left out.</param>
    /// <param name="IsCollection">Whether the value is a list.</param>
    /// <param name="ElementIsNullable">Whether an element of the list may be <see langword="null"/>.</param>
    /// <param name="NamedType">
    /// The name of the GraphQL type of one value: the scalar's, the enum's, or the record's object type for a result
    /// and its input type for an argument.
    /// </param>
    /// <param name="Enum">The enum type, when the value is an enum.</param>
    /// <param name="Record">The record, when the value is one.</param>
    internal sealed record ValueModel(
        Type ClrType,
        bool IsNullable,
        bool IsCollection,
        bool ElementIsNullable,
        string NamedType,
        EnumModel? Enum,
        RecordModel? Record)
    {
        /// <summary>
        /// Gets the GraphQL type as Hot Chocolate parses it.
        /// </summary>
        internal string TypeReference
        {
            get
            {
                var single = IsCollection ? $"[{NamedType}{(ElementIsNullable ? string.Empty : "!")}]" : NamedType;
                return IsNullable ? single : single + "!";
            }
        }
    }

    /// <summary>
    /// A record without a key that an operation takes or returns: an object type named after its CLR type when it is
    /// returned, and an input type named <c>{ClrName}Input</c> when it is taken.
    /// </summary>
    internal sealed class RecordModel
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="RecordModel"/> class.
        /// </summary>
        /// <param name="entry">The record's entry in the operation table.</param>
        internal RecordModel(RecordEntry entry)
        {
            Entry = entry;
            TypeName = entry.ClrType.Name;
            InputTypeName = entry.ClrType.Name + "Input";
        }

        /// <summary>
        /// Gets the record's entry in the operation table, which builds and reads it.
        /// </summary>
        internal RecordEntry Entry { get; }

        /// <summary>
        /// Gets the name of the object type, the CLR type's name (<c>CategoryStats</c>).
        /// </summary>
        internal string TypeName { get; }

        /// <summary>
        /// Gets the name of the input type, the CLR type's name followed by <c>Input</c>.
        /// </summary>
        internal string InputTypeName { get; }

        /// <summary>
        /// Gets the fields of the object type, or <see langword="null"/> when no operation returns the record.
        /// </summary>
        internal IReadOnlyList<RecordField>? Fields { get; private set; }

        /// <summary>
        /// Gets the fields of the input type, or <see langword="null"/> when no operation takes the record.
        /// </summary>
        internal IReadOnlyList<OperationArgument>? InputFields { get; private set; }

        /// <summary>
        /// Sets the fields of the object type, once.
        /// </summary>
        /// <param name="fields">The fields.</param>
        internal void SetFields(IReadOnlyList<RecordField> fields) => Fields = fields;

        /// <summary>
        /// Sets the fields of the input type, once.
        /// </summary>
        /// <param name="fields">The fields.</param>
        internal void SetInputFields(IReadOnlyList<OperationArgument> fields) => InputFields = fields;
    }
}
