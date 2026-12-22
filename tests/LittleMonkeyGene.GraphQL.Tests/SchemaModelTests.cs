using HotChocolate.Execution;
using LittleMonkeyGene.GraphQL.Tests.Models;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace LittleMonkeyGene.GraphQL.Tests;

public sealed class SchemaModelTests
{
    [Fact]
    public void Names_follow_hot_chocolate_conventions()
    {
        var schema = Build(ModelOf.Build<ShopContext>(), ShopGraphQL.Sets);

        schema.Entities.Select(e => (e.TypeName, e.ListField, e.LookupField)).Should().Equal(
            ("Category", "categories", "category"),
            ("Product", "products", "product"),
            ("StockLevel", "stockLevels", "stockLevel"));
        var stock = schema.Find(typeof(StockLevel))!;
        stock.Keys.Select(k => k.FieldName).Should().Equal("productId", "warehouse");
        stock.Keys.Select(k => k.TypeName).Should().Equal("Int", "String");
        schema.Find(typeof(Product))!.Keys.Select(k => k.FieldName).Should().Equal("id");
        schema.Find(typeof(Product))!.Scalars.Select(s => s.FieldName).Should().Contain(["categoryId", "price", "status"]);
        schema.FindByTypeName("Product")!.Set.Should().BeSameAs(ShopGraphQL.Products);
        schema.FindByTypeName("Products").Should().BeNull();
        schema.Find(typeof(Note)).Should().BeNull();
        schema.Warnings.Should().BeEmpty();
    }

    [Fact]
    public void Navigations_have_targets_and_nullability()
    {
        var schema = Build(ModelOf.Build<ShopContext>(), ShopGraphQL.Sets);
        var product = schema.Find(typeof(Product))!;

        var category = product.Navigations.Single(n => n.Name == "Category");
        category.FieldName.Should().Be("category");
        category.IsCollection.Should().BeFalse();
        category.IsNullable.Should().BeTrue("a filter can hide a required reference");
        category.Target.Should().BeSameAs(schema.Find(typeof(Category)));

        var levels = product.Navigations.Single(n => n.Name == "StockLevels");
        levels.FieldName.Should().Be("stockLevels");
        levels.IsCollection.Should().BeTrue();
        levels.IsNullable.Should().BeFalse();
        levels.Target.TypeName.Should().Be("StockLevel");
    }

    [Fact]
    public void Scalars_map_to_hot_chocolate_built_ins()
    {
        var schema = Build(ModelOf.Build<SampleContext>(), SampleGraphQL.Sets);

        schema.Find(typeof(Sample))!.Scalars.ToDictionary(s => s.Name, s => s.TypeName).Should().BeEquivalentTo(
            new Dictionary<string, string>
            {
                ["Id"] = "Int",
                ["Long"] = "Long",
                ["Short"] = "Short",
                ["Byte"] = "UnsignedByte",
                ["Decimal"] = "Decimal",
                ["Double"] = "Float",
                ["Single"] = "Float",
                ["Bool"] = "Boolean",
                ["Text"] = "String",
                ["Guid"] = "UUID",
                ["When"] = "DateTime",
                ["Day"] = "Date",
                ["Time"] = "LocalTime",
                ["Span"] = "Duration",
                ["Bytes"] = "Base64String",
                ["Status"] = "ProductStatus",
                ["MaybeInt"] = "Int",
                ["MaybeStatus"] = "ProductStatus",
            });
        schema.Warnings.Should().BeEmpty();
    }

    [Fact]
    public void Nullability_comes_from_the_ef_model()
    {
        var scalars = Build(ModelOf.Build<SampleContext>(), SampleGraphQL.Sets).Find(typeof(Sample))!.Scalars;

        scalars.Single(s => s.Name == "MaybeInt").IsNullable.Should().BeTrue();
        scalars.Single(s => s.Name == "Id").IsNullable.Should().BeFalse();
        scalars.Single(s => s.Name == "Text").IsNullable.Should().BeFalse();
    }

    [Fact]
    public void Enum_becomes_a_graphql_enum_with_upper_snake_case_values()
    {
        var schema = Build(ModelOf.Build<ShopContext>(), ShopGraphQL.Sets);

        var status = schema.Find(typeof(Product))!.Scalars.Single(s => s.Name == "Status");
        status.Enum.Should().NotBeNull();
        status.Enum!.Name.Should().Be("ProductStatus");
        status.Enum.ClrType.Should().Be<ProductStatus>();
        status.Enum.Values.Should().Equal(("ACTIVE", "Active"), ("OUT_OF_STOCK", "OutOfStock"));
        schema.Enums.Should().ContainSingle().Which.Should().BeSameAs(status.Enum);
    }

    [Fact]
    public void Insert_inputs_leave_out_generated_computed_and_read_only_properties()
    {
        var schema = Build(ModelOf.Build<ShopContext>(), ShopGraphQL.Sets);

        var product = schema.Find(typeof(Product))!;
        product.CanInsert.Should().BeTrue();
        product.InsertInputs.Select(p => p.Name).Should().BeEquivalentTo("Name", "Price", "Status", "Stock", "CategoryId");
        product.Scalars.Select(p => p.Name).Should().Contain(["Id", "Total", "Version"]);

        var stock = schema.Find(typeof(StockLevel))!;
        stock.InsertInputs.Select(p => p.Name).Should().BeEquivalentTo("ProductId", "Warehouse", "Quantity");
    }

    [Fact]
    public void Entity_without_a_factory_cannot_be_inserted()
    {
        var schema = Build(ModelOf.Build<ShopContext>(), ShopGraphQL.SetsWithoutStockLevelFactory);

        schema.Find(typeof(StockLevel))!.CanInsert.Should().BeFalse();
        schema.Find(typeof(Product))!.CanInsert.Should().BeTrue();
    }

    [Fact]
    public void Hand_written_entry_with_only_the_expression_can_be_inserted()
    {
        var sets = EntitySets.Build(
            [
                new EntitySetEntry<StockLevel>(
                    "StockLevels",
                    () => new StockLevel(),
                    null,
                    [
                        new PropertyEntry<StockLevel, int>("ProductId", e => e.ProductId, e => e.ProductId, (e, v) => e.ProductId = v),
                        new PropertyEntry<StockLevel, string>("Warehouse", e => e.Warehouse, e => e.Warehouse, (e, v) => e.Warehouse = v),
                        new PropertyEntry<StockLevel, int>("Quantity", e => e.Quantity, e => e.Quantity, (e, v) => e.Quantity = v),
                    ],
                    []),
            ],
            GraphQLProtocol.Instance);

        var schema = Build(ModelOf.Build<ShopContext>(), sets);

        schema.Find(typeof(StockLevel))!.CanInsert.Should().BeTrue();
    }

    [Fact]
    public void Entity_without_a_template_is_left_out_with_a_warning()
    {
        var schema = Build(ModelOf.Build<ShopContext>(), ShopGraphQL.SetsWithoutCategoryCreate);

        schema.Find(typeof(Category)).Should().BeNull();
        schema.Find(typeof(Product))!.Navigations.Select(n => n.Name).Should().Equal("StockLevels");
        schema.Warnings.Should().Equal(
            "Entity type Category has no constructor without parameters that the generated code can call, so it cannot be projected; entity set 'Categories' is left out.",
            "Navigation 'Category' of entity type Product leads to Category, which is not in the GraphQL schema; it is left out.");
    }

    [Fact]
    public void Entity_whose_create_is_not_a_parameterless_constructor_call_is_left_out_with_a_warning()
    {
        var sets = EntitySets.Build(
            [
                new EntitySetEntry<Category>(
                    "Categories",
                    () => MakeCategory(),
                    null,
                    ((EntitySetEntry<Category>)ShopGraphQL.Entries[0]).Properties,
                    ((EntitySetEntry<Category>)ShopGraphQL.Entries[0]).Navigations),
                ShopGraphQL.Entries[1],
                ShopGraphQL.Entries[2],
            ],
            GraphQLProtocol.Instance);

        var schema = Build(ModelOf.Build<ShopContext>(), sets);

        schema.Find(typeof(Category)).Should().BeNull();
        schema.Warnings.Should().Contain(
            "Entity type Category has no constructor without parameters that the generated code can call, so it cannot be projected; entity set 'Categories' is left out.");
        schema.Warnings.Should().Contain(
            "Navigation 'Category' of entity type Product leads to Category, which is not in the GraphQL schema; it is left out.");
    }

    [Fact]
    public void Keyless_entity_is_left_out_with_a_warning()
    {
        var schema = Build(ModelOf.Build<KeylessContext>(), KeylessGraphQL.Sets);

        schema.Find(typeof(Report)).Should().BeNull();
        schema.Find(typeof(Note)).Should().NotBeNull();
        schema.Warnings.Should().Equal("Entity type Report has no key; entity set 'Reports' is left out.");
    }

    [Fact]
    public void Derived_type_without_a_set_is_left_out_with_a_warning()
    {
        var schema = Build(ModelOf.Build<ZooContext>(), ZooGraphQL.Sets);

        schema.Find(typeof(Animal))!.Scalars.Select(s => s.Name).Should().NotContain("Barks");
        schema.Find(typeof(Dog)).Should().BeNull();
        schema.Warnings.Should().Equal(
            "Entity type Dog derives from Animal and has no entity set of its own; it is left out, and its rows are returned as Animal.");
    }

    [Fact]
    public void Owned_reference_is_left_out_with_a_warning()
    {
        var schema = Build(ModelOf.Build<SupplierContext>(), SupplierGraphQL.Sets);

        schema.Find(typeof(Supplier))!.Scalars.Select(s => s.Name).Should().Equal("Id");
        schema.Warnings.Should().Equal("Owned reference 'Address' of entity type Supplier is not supported; it is left out.");
    }

    [Fact]
    public void Owned_collection_is_left_out_with_a_warning()
    {
        var schema = Build(ModelOf.Build<PhoneBookContext>(), SupplierGraphQL.Sets);

        schema.Find(typeof(Supplier))!.Scalars.Select(s => s.Name).Should().Equal("Id");
        schema.Warnings.Should().Equal("Owned collection 'Phones' of entity type Supplier is not supported; it is left out.");
    }

    [Fact]
    public void DateTime_flags_enum_and_unsupported_types_are_left_out_with_a_warning_each()
    {
        var schema = Build(ModelOf.Build<MeetingContext>(), MeetingGraphQL.Sets);

        schema.Find(typeof(Meeting))!.Scalars.Select(s => s.Name).Should().Equal("Id");
        schema.Enums.Should().BeEmpty();
        schema.Warnings.Should().BeEquivalentTo(
            "Property 'At' of entity type Meeting has type DateTime, which the GraphQL schema does not support (use DateTimeOffset); it is left out.",
            "Property 'Until' of entity type Meeting has type DateTime (nullable), which the GraphQL schema does not support (use DateTimeOffset); it is left out.",
            "Property 'Finish' of entity type Meeting has type Finish, a flags enum, which a GraphQL enum cannot represent; it is left out.",
            "Property 'Link' of entity type Meeting has type Uri, which has no GraphQL scalar; it is left out.");
    }

    [Fact]
    public void Shadow_property_is_left_out_with_a_warning()
    {
        var schema = Build(ModelOf.Build<ShadowContext>(), NoteGraphQL.Sets);

        schema.Find(typeof(Note))!.Scalars.Select(s => s.Name).Should().BeEquivalentTo("Id", "Text");
        schema.Warnings.Should().Equal("Property 'ShadowNote' of entity type Note has no descriptor (a shadow property?); it is left out.");
    }

    [Fact]
    public void Property_without_a_setter_is_left_out_with_a_warning()
    {
        var schema = Build(ModelOf.Build<TagContext>(), TagGraphQL.Sets);

        schema.Find(typeof(Tag))!.Scalars.Select(s => s.Name).Should().Equal("Id");
        schema.Warnings.Should().Equal("Property 'Code' of entity type Tag has no setter, so it cannot be projected; it is left out.");
    }

    [Fact]
    public void Navigation_of_an_unsupported_collection_type_is_left_out_with_a_warning()
    {
        var schema = Build(ModelOf.Build<LibraryContext>(), LibraryGraphQL.Sets);

        schema.Find(typeof(Shelf))!.Navigations.Should().BeEmpty();
        schema.Warnings.Should().Equal(
            "Navigation 'Books' of entity type Shelf has type HashSet<Book>, which the projection cannot build (use List<T>, IList<T>, ICollection<T>, IEnumerable<T>, IReadOnlyList<T> or IReadOnlyCollection<T>); it is left out.");
    }

    [Fact]
    public void Navigation_without_a_setter_is_left_out_with_a_warning()
    {
        var schema = Build(ModelOf.Build<StoreContext>(), StoreGraphQL.Sets);

        schema.Find(typeof(Rack))!.Navigations.Should().BeEmpty();
        schema.Find(typeof(Crate))!.Navigations.Should().BeEmpty();
        schema.Warnings.Should().BeEquivalentTo(
            "Navigation 'Crates' of entity type Rack has no setter, so it cannot be projected; it is left out.",
            "Navigation 'Rack' of entity type Crate has no setter, so it cannot be projected; it is left out.");
    }

    [Fact]
    public void Navigation_without_a_descriptor_is_left_out_with_a_warning()
    {
        var sets = EntitySets.Build(
            [
                ShopGraphQL.Entries[0],
                new EntitySetEntry<Product>("Products", () => new Product(), () => new Product(), ((EntitySetEntry<Product>)ShopGraphQL.Entries[1]).Properties, []),
                ShopGraphQL.Entries[2],
            ],
            GraphQLProtocol.Instance);

        var schema = Build(ModelOf.Build<ShopContext>(), sets);

        schema.Find(typeof(Product))!.Navigations.Should().BeEmpty();
        schema.Warnings.Should().BeEquivalentTo(
            "Navigation 'Category' of entity type Product has no descriptor; it is left out.",
            "Navigation 'StockLevels' of entity type Product has no descriptor; it is left out.");
    }

    [Fact]
    public void Key_without_descriptor_fails()
    {
        var act = () => Build(ModelOf.Build<WidgetContext>(), WidgetGraphQL.Sets);

        act.Should().Throw<InvalidOperationException>().WithMessage("*Widget*Code*");
    }

    [Fact]
    public void DateTime_key_fails_suggesting_DateTimeOffset()
    {
        var act = () => Build(ModelOf.Build<TimedMeetingContext>(), MeetingGraphQL.Sets);

        act.Should().Throw<InvalidOperationException>().WithMessage(
            "The key of entity type Meeting includes property 'At', which has type DateTime, which the GraphQL schema does not support (use DateTimeOffset), so the entity cannot be looked up or projected.");
    }

    [Fact]
    public void Root_field_collision_fails_naming_both_sets()
    {
        var act = () => Build(ModelOf.Build<CrowdContext>(), CrowdGraphQL.Sets);

        act.Should().Throw<InvalidOperationException>().WithMessage("*'people'*'People'*'Groups'*");
    }

    [Fact]
    public void Type_named_like_a_built_in_scalar_fails()
    {
        var act = () => Build(ModelOf.Build<CalendarContext>(), CalendarGraphQL.Sets);

        act.Should().Throw<InvalidOperationException>().WithMessage("*Date*");
    }

    [Fact]
    public void Type_named_PageInfo_fails()
    {
        var act = () => Build(ModelOf.Build<PageInfoContext>(), PageInfoGraphQL.Sets);

        act.Should().Throw<InvalidOperationException>().WithMessage("*PageInfo*built-in*");
    }

    [Fact]
    public void Type_named_like_a_connection_type_fails_naming_the_set()
    {
        var act = () => Build(ModelOf.Build<GadgetContext>(), GadgetGraphQL.Sets);

        act.Should().Throw<InvalidOperationException>().WithMessage("*connection type of entity set 'Gadgets'*GadgetsConnection*");
    }

    [Fact]
    public void Type_named_like_an_insert_payload_type_fails_naming_the_entity_type()
    {
        var act = () => Build(ModelOf.Build<GizmoContext>(), GizmoGraphQL.Sets);

        act.Should().Throw<InvalidOperationException>().WithMessage("*insert payload type of entity type Gizmo*CreateGizmoPayload*");
    }

    [Fact]
    public void Insert_mutation_and_its_types_are_named_after_the_entity_type()
    {
        var schema = Build(ModelOf.Build<ShopContext>(), ShopGraphQL.Sets);
        var product = schema.Find(typeof(Product))!;

        (product.InsertField, product.InsertInputTypeName, product.InsertPayloadTypeName)
            .Should().Be(("createProduct", "CreateProductInput", "CreateProductPayload"));
    }

    [Fact]
    public void Connection_and_edge_types_are_named_after_the_set()
    {
        var schema = Build(ModelOf.Build<ShopContext>(), ShopGraphQL.Sets);

        schema.Entities.Select(e => (e.ConnectionTypeName, e.EdgeTypeName)).Should().Equal(
            ("CategoriesConnection", "CategoriesEdge"),
            ("ProductsConnection", "ProductsEdge"),
            ("StockLevelsConnection", "StockLevelsEdge"));
    }

    [Fact]
    public void Scalars_and_navigations_carry_their_descriptors()
    {
        var schema = Build(ModelOf.Build<ShopContext>(), ShopGraphQL.Sets);
        var product = schema.Find(typeof(Product))!;

        product.Scalars.Should().OnlyContain(s => s.Descriptor.Name == s.Name);
        product.Navigations.Should().OnlyContain(n => n.Descriptor.Name == n.Name);
        product.Scalars.Single(s => s.Name == "Name").Descriptor
            .Should().BeSameAs(ShopGraphQL.Products.FindProperty("Name"));
    }

    [Fact]
    public void Set_for_an_unmapped_type_fails()
    {
        var act = () => Build(ModelOf.Build<ZooContext>(), NoteGraphQL.Sets);

        act.Should().Throw<InvalidOperationException>().WithMessage("*Note*");
    }

    [Fact]
    public void Invalid_options_fail()
    {
        var act = () => GraphQLSchemaModel.Build(
            ModelOf.Build<ShopContext>(), ShopGraphQL.Sets, new GraphQLOptions { PageSize = 0 }, NullLogger.Instance);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void Warnings_are_logged()
    {
        var logger = new ListLogger();

        GraphQLSchemaModel.Build(ModelOf.Build<KeylessContext>(), KeylessGraphQL.Sets, new GraphQLOptions(), logger);

        logger.Messages.Should().Equal(
            "GraphQL schema: Entity type Report has no key; entity set 'Reports' is left out.",
            "GraphQL schema: nested lists limited in the database: False (provider unknown is not in LateralJoinProviders, LimitNestedCollectionsInDatabase default)");
    }

    [Fact]
    public void Navigation_that_the_api_model_does_not_register_is_left_out_with_a_warning()
    {
        var logger = new ListLogger();

        var schema = GraphQLSchemaModel.Build(
            ModelOf.Build<ShopContext>(),
            ShopGraphQL.Sets,
            new GraphQLOptions(),
            logger,
            canNavigate: (parent, name, _, _) => !(parent == typeof(Category) && name == "Products"));

        schema.Find(typeof(Category))!.Navigations.Should().NotContain(n => n.FieldName == "products");
        schema.Find(typeof(Product))!.Navigations.Should().Contain(n => n.FieldName == "category");
        schema.Warnings.Should().Equal("Navigation 'Products' of entity type Category is not registered in the API model; it is left out.");
        logger.Messages.Should().Contain("GraphQL schema: Navigation 'Products' of entity type Category is not registered in the API model; it is left out.");
    }

    [Fact]
    public void Options_have_the_documented_defaults()
    {
        var options = new GraphQLOptions();

        options.MaxSelectionDepth.Should().Be(3);
        options.PageSize.Should().Be(100);
        options.MaxEntitiesPerField.Should().Be(10_000);
        options.MaxEntitiesPerRequest.Should().Be(50_000);
        options.MaxRootFieldsPerRequest.Should().Be(32);
        options.MaxConcurrentOperations.Should().Be(4);
        options.AssumedNestedListSize.Should().Be(50);
        options.MaxFilterDepth.Should().Be(32);
        options.MaxFilterNodes.Should().Be(200);
        options.MaxFilterNavigations.Should().Be(16);
        options.EnforceCostLimits.Should().BeFalse();
        options.LimitNestedCollectionsInDatabase.Should().BeNull();
        options.LateralJoinProviders.Should().BeEquivalentTo("Microsoft.EntityFrameworkCore.SqlServer", "Npgsql.EntityFrameworkCore.PostgreSQL");
        options.Validate();
    }

    [Theory]
    [InlineData(null, "Microsoft.EntityFrameworkCore.SqlServer", true)]
    [InlineData(null, "Npgsql.EntityFrameworkCore.PostgreSQL", true)]
    [InlineData(null, "Microsoft.EntityFrameworkCore.Sqlite", false)]
    [InlineData(null, "Pomelo.EntityFrameworkCore.MySql", false)]
    [InlineData(null, "microsoft.entityframeworkcore.sqlserver", false)]
    [InlineData(null, null, false)]
    [InlineData(true, "Pomelo.EntityFrameworkCore.MySql", true)]
    [InlineData(true, "Microsoft.EntityFrameworkCore.Sqlite", true)]
    [InlineData(false, "Microsoft.EntityFrameworkCore.SqlServer", false)]
    public void Nested_lists_limiting_follows_the_option_then_the_lateral_join_providers(bool? option, string? provider, bool limited)
    {
        var logs = new Http.LogCollector();
        var schema = GraphQLSchemaModel.Build(
            ModelOf.Build<SampleContext>(),
            SampleGraphQL.Sets,
            new GraphQLOptions { LimitNestedCollectionsInDatabase = option },
            logs.CreateLogger("test"),
            provider);

        schema.LimitsNestedCollectionsInDatabase.Should().Be(limited);
        var listed = provider is "Microsoft.EntityFrameworkCore.SqlServer" or "Npgsql.EntityFrameworkCore.PostgreSQL" ? "is in" : "is not in";
        logs.Entries.Should().ContainSingle(e => e.Message.Contains("nested lists limited in the database", StringComparison.Ordinal))
            .Which.Message.Should().Be(
                $"GraphQL schema: nested lists limited in the database: {limited} (provider {provider ?? "unknown"} {listed} LateralJoinProviders, LimitNestedCollectionsInDatabase {option?.ToString() ?? "default"})");
    }

    [Fact]
    public void Added_lateral_join_provider_limits_nested_lists_in_the_database()
    {
        var options = new GraphQLOptions();
        options.LateralJoinProviders.Add("Pomelo.EntityFrameworkCore.MySql");

        var schema = GraphQLSchemaModel.Build(ModelOf.Build<SampleContext>(), SampleGraphQL.Sets, options, NullLogger.Instance, "Pomelo.EntityFrameworkCore.MySql");

        schema.LimitsNestedCollectionsInDatabase.Should().BeTrue();
    }

    [Fact]
    public void Removed_lateral_join_provider_loads_nested_lists_in_full()
    {
        var options = new GraphQLOptions();
        options.LateralJoinProviders.Remove("Microsoft.EntityFrameworkCore.SqlServer");

        var schema = GraphQLSchemaModel.Build(ModelOf.Build<SampleContext>(), SampleGraphQL.Sets, options, NullLogger.Instance, "Microsoft.EntityFrameworkCore.SqlServer");

        schema.LimitsNestedCollectionsInDatabase.Should().BeFalse();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void Blank_lateral_join_provider_is_refused(string? provider)
    {
        var options = new GraphQLOptions();
        options.LateralJoinProviders.Add(provider!);

        var act = options.Validate;

        act.Should().Throw<ArgumentException>().WithMessage("*GraphQLOptions.LateralJoinProviders*")
            .Which.ParamName.Should().Be(nameof(GraphQLOptions.LateralJoinProviders));
    }

    [Theory]
    [InlineData(nameof(GraphQLOptions.MaxSelectionDepth))]
    [InlineData(nameof(GraphQLOptions.PageSize))]
    [InlineData(nameof(GraphQLOptions.MaxEntitiesPerField))]
    [InlineData(nameof(GraphQLOptions.MaxEntitiesPerRequest))]
    [InlineData(nameof(GraphQLOptions.MaxRootFieldsPerRequest))]
    [InlineData(nameof(GraphQLOptions.MaxConcurrentOperations))]
    [InlineData(nameof(GraphQLOptions.AssumedNestedListSize))]
    [InlineData(nameof(GraphQLOptions.MaxFilterDepth))]
    [InlineData(nameof(GraphQLOptions.MaxFilterNodes))]
    [InlineData(nameof(GraphQLOptions.MaxFilterNavigations))]
    public void Options_must_be_positive(string option)
    {
        var options = new GraphQLOptions();
        switch (option)
        {
            case nameof(GraphQLOptions.MaxSelectionDepth): options.MaxSelectionDepth = 0; break;
            case nameof(GraphQLOptions.PageSize): options.PageSize = 0; break;
            case nameof(GraphQLOptions.MaxEntitiesPerField): options.MaxEntitiesPerField = -1; break;
            case nameof(GraphQLOptions.MaxEntitiesPerRequest): options.MaxEntitiesPerRequest = 0; break;
            case nameof(GraphQLOptions.MaxRootFieldsPerRequest): options.MaxRootFieldsPerRequest = 0; break;
            case nameof(GraphQLOptions.MaxConcurrentOperations): options.MaxConcurrentOperations = 0; break;
            case nameof(GraphQLOptions.AssumedNestedListSize): options.AssumedNestedListSize = 0; break;
            case nameof(GraphQLOptions.MaxFilterDepth): options.MaxFilterDepth = 0; break;
            case nameof(GraphQLOptions.MaxFilterNodes): options.MaxFilterNodes = 0; break;
            default: options.MaxFilterNavigations = 0; break;
        }

        var act = options.Validate;

        act.Should().Throw<ArgumentOutOfRangeException>().Which.ParamName.Should().Be(option);
    }

    [Fact]
    public void Page_size_must_not_exceed_the_entities_per_field()
    {
        var act = new GraphQLOptions { PageSize = 101, MaxEntitiesPerField = 100 }.Validate;

        act.Should().Throw<ArgumentOutOfRangeException>().Which.ParamName.Should().Be(nameof(GraphQLOptions.PageSize));
    }

    [Fact]
    public void Entities_per_request_must_not_be_less_than_the_entities_per_field()
    {
        var act = new GraphQLOptions { MaxEntitiesPerField = 100, MaxEntitiesPerRequest = 99 }.Validate;

        act.Should().Throw<ArgumentOutOfRangeException>().Which.ParamName.Should().Be(nameof(GraphQLOptions.MaxEntitiesPerRequest));
    }

    [Fact]
    public void Members_named_like_filter_fields_cannot_be_filtered_on()
    {
        var schema = Build(ModelOf.Build<ClauseContext>(), ClauseGraphQL.Sets);

        schema.Warnings.Should().BeEquivalentTo(
            "Field 'or' of Clause has the name of a field of every filter input; it cannot be filtered on.",
            "Field 'eq' of Clause has the name of a field of ClauseReferenceFilterInput; it cannot be filtered on through a reference.");
        schema.Find(typeof(Clause))!.Scalars.Select(s => s.FieldName).Should().Contain(["or", "eq"], "they can still be selected");
    }

    [Fact]
    public void Filter_type_names_are_reserved()
    {
        var schema = Build(ModelOf.Build<ShopContext>(), ShopGraphQL.Sets);
        var product = schema.Find(typeof(Product))!;

        (product.FilterTypeName, product.ReferenceFilterTypeName, product.ListFilterTypeName)
            .Should().Be(("ProductFilterInput", "ProductReferenceFilterInput", "ProductListFilterInput"));
        GraphQLNames.OperationFilter("Int").Should().Be("IntOperationFilterInput");
    }

    [Fact]
    public void HasConcurrency_follows_the_tokens()
    {
        var schema = Build(ModelOf.Build<LedgerContext>(), LedgerGraphQL.Sets);

        schema.Find(typeof(Account))!.HasConcurrency.Should().BeTrue();
        schema.Find(typeof(Account))!.ConcurrencyTokenNames.Should().BeEquivalentTo(["Version"]);
        schema.Find(typeof(Posting))!.HasConcurrency.Should().BeTrue();
        schema.Find(typeof(Posting))!.ConcurrencyTokenNames.Should().BeEquivalentTo(["Stamp"], "a shadow token counts");
        schema.Find(typeof(Memo))!.HasConcurrency.Should().BeFalse();
        schema.Find(typeof(Memo))!.ConcurrencyTokenNames.Should().BeEmpty();
        schema.Find(typeof(LineItem))!.HasConcurrency.Should().BeFalse();
        schema.Find(typeof(LineItem))!.Keys.Select(k => k.Name).Should().Equal("OrderNo", "LineNo");
    }

    [Theory]
    [InlineData(false, "Ticket")]
    [InlineData(true, "Lane")]
    public void Field_named_concurrencyToken_fails_at_startup(bool navigation, string type)
    {
        var sets = navigation ? ClashGraphQL.NavigationSets : ClashGraphQL.PropertySets;

        var act = () => Build(ModelOf.Build<ClashContext>(), sets);

        act.Should().Throw<InvalidOperationException>().WithMessage(
            $"Entity type {type} has concurrency, and its member 'ConcurrencyToken' has the field name 'concurrencyToken' the token field takes; rename the member.");
    }

    [Fact]
    public async Task Reserved_names_cover_the_created_types()
    {
        // Products insert, update and delete; stock levels, without a factory, only update and delete; categories are
        // nested-only. Every one is the target of a navigation.
        var api = new ApiModelBuilder()
            .Entity<Category>("Categories", _ => { })
            .Entity<Product>("Products", _ => { })
            .Entity<StockLevel>("StockLevels", _ => { })
            .Configure(static r => new ApiConfiguration<ShopContext>(r).NestedOnly(db => db.Categories))
            .Build();
        var model = GraphQLSchemaModel.Build(
            ModelOf.Build<ShopContext>(),
            ShopGraphQL.SetsWithoutStockLevelFactory,
            new GraphQLOptions(),
            NullLogger.Instance,
            configured: api);
        var builder = new ServiceCollection().AddGraphQLServer();
        foreach (var type in GraphQLTypeFactory.Create(model, NullLogger.Instance).Concat(MutationTypeFactory.Create(model, NullLogger.Instance)))
        {
            builder.AddType((HotChocolate.Types.ITypeDefinition)type);
        }

        var schema = await builder.BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);
        var mutationFields = schema.MutationType!.Fields.Select(f => f.Name).ToList();
        var ignored = new HashSet<string>(StringComparer.Ordinal) { "Query", MutationTypeFactory.Mutation, GraphQLNames.PageInfo, SortInputFactory.Direction };
        ignored.UnionWith(model.Entities.Select(e => e.TypeName));
        ignored.UnionWith(model.Enums.Select(e => e.Name));
        ignored.UnionWith(model.Entities.SelectMany(e => e.Scalars).Select(s => GraphQLNames.OperationFilter(s.TypeName)));
        var generated = schema.Types
            .Where(t => t is not HotChocolate.Types.ScalarType && !t.Name.StartsWith("__", StringComparison.Ordinal) && !ignored.Contains(t.Name))
            .Select(t => t.Name)
            .ToList();

        model.Find(typeof(Product))!.Mutations.Should().Equal(MutationKind.Insert, MutationKind.Update, MutationKind.Delete);
        model.Find(typeof(StockLevel))!.Mutations.Should().Equal(MutationKind.Update, MutationKind.Delete);
        model.Find(typeof(Category))!.NestedOnly.Should().BeTrue();
        model.Find(typeof(Category))!.Mutations.Should().BeEmpty();
        generated.Should().Contain(["CategoriesConnection", "CreateProductPayload", "UpdateStockLevelInput"]).And.NotContain(["CreateStockLevelInput", "DeleteCategoryInput"]);
        generated.Should().BeSubsetOf(model.Entities.SelectMany(e => e.ReservedTypeNames).Select(r => r.Name));
        foreach (var entity in model.Entities)
        {
            var reserved = entity.ReservedTypeNames.Select(r => r.Name).ToList();
            reserved.Should().OnlyHaveUniqueItems();
            reserved.Should().HaveCount(6 + (2 * entity.Mutations.Count));
            string[] prefixes = [entity.TypeName, entity.Set.Name, "Create" + entity.TypeName, "Update" + entity.TypeName, "Delete" + entity.TypeName];
            generated.Where(n => prefixes.Any(p => n.StartsWith(p, StringComparison.Ordinal))).Should().BeSubsetOf(reserved, entity.TypeName);
            string[] named = [entity.InsertField, entity.UpdateField, entity.DeleteField];
            mutationFields.Where(named.Contains).Should().Equal(
                entity.Mutations.Select(m => m switch
                {
                    MutationKind.Insert => entity.InsertField,
                    MutationKind.Update => entity.UpdateField,
                    _ => entity.DeleteField,
                }),
                entity.TypeName);
        }
    }

    private static GraphQLSchemaModel Build(IModel model, IReadOnlyList<EntitySet> sets)
        => GraphQLSchemaModel.Build(model, sets, new GraphQLOptions(), NullLogger.Instance);

    private static Category MakeCategory() => new();

    private sealed class ListLogger : ILogger
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
            => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Messages.Add(formatter(state, exception));
    }
}
