using System.Xml;
using System.Xml.Linq;
using LittleMonkeyGene.OData.Tests.Http;
using LittleMonkeyGene.OData.Tests.Models;
using LittleMonkeyGene.Testing;
using LittleMonkeyGene.Testing.Models;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.OData.Edm;
using Microsoft.OData.Edm.Csdl;
using Microsoft.OData.Edm.Validation;
using Microsoft.OData.Edm.Vocabularies;

namespace LittleMonkeyGene.OData.Tests;

public sealed record Window(double From);

public sealed class FirstProduct : IFunction<NoArgs, Product>
{
    public Product Invoke(NoArgs args, FunctionContext context) => null!;
}

public sealed class Mark : IBoundAction<Product, NoArgs, NoResult>
{
    public ValueTask<ApiResult<NoResult>> InvokeAsync(Product entity, NoArgs args, ActionContext context, CancellationToken cancellationToken)
        => ValueTask.FromResult<ApiResult<NoResult>>(NoResult.Value);
}

public sealed class Counts : IFunction<NoArgs, IList<int>>
{
    public IList<int> Invoke(NoArgs args, FunctionContext context) => [];
}

public sealed class EdmModelFactoryTests
{
    [Fact]
    public void Builds_sets_keys_properties_and_navigation_bindings()
    {
        var schema = Build(ModelOf.Build<ShopContext>(), ShopOData.Sets);
        var model = schema.Model;

        model.EntityContainer.Name.Should().Be("Container");
        var products = model.FindDeclaredEntitySet("Products");
        var categories = model.FindDeclaredEntitySet("Categories");
        products.Should().NotBeNull();
        categories.Should().NotBeNull();

        var product = products.EntityType;
        product.Namespace.Should().Be("LittleMonkeyGene.OData.Tests.Models");
        product.Key().Select(k => k.Name).Should().Equal("Id");
        var price = product.FindProperty("Price").Type;
        price.FullName().Should().Be("Edm.Double");
        price.IsNullable.Should().BeFalse();
        product.FindProperty("Name").Type.FullName().Should().Be("Edm.String");
        product.FindProperty("Stock").Type.IsNullable.Should().BeTrue();

        var category = (IEdmNavigationProperty)product.FindProperty("Category");
        category.Type.IsCollection().Should().BeFalse();
        products.FindNavigationTarget(category).Should().BeSameAs(categories);

        // The foreign key is required, but a filter can hide the category, so a read can find none.
        category.TargetMultiplicity().Should().Be(EdmMultiplicity.ZeroOrOne);
        category.Type.IsNullable.Should().BeTrue();

        var productList = (IEdmNavigationProperty)categories.EntityType.FindProperty("Products");
        productList.Type.IsCollection().Should().BeTrue();
        categories.FindNavigationTarget(productList).Should().BeSameAs(products);

        schema.FindSet(products)!.ClrType.Should().Be<Product>();
        schema.FindSet(typeof(Category))!.Name.Should().Be("Categories");
        schema.Warnings.Should().BeEmpty();
        model.Validate(out var errors).Should().BeTrue(string.Join("; ", errors));
    }

    [Fact]
    public void Composite_key_from_fluent_configuration()
    {
        var schema = Build(ModelOf.Build<StockContext>(), StockOData.Sets);

        schema.Model.FindDeclaredEntitySet("StockLevels").EntityType.Key().Select(k => k.Name)
            .Should().Equal("ProductId", "Warehouse");
    }

    [Fact]
    public void Generated_keys_are_computed()
    {
        var shop = ModelOf.Build<ShopContext>();
        var stock = ModelOf.Build<StockContext>();

        IsComputed(shop, ShopOData.Sets, typeof(Product), "Id").Should().BeTrue();
        IsComputed(shop, ShopOData.Sets, typeof(Product), "Name").Should().BeFalse();
        IsComputed(stock, StockOData.Sets, typeof(StockLevel), "ProductId").Should().BeFalse("a composite key is not generated");
    }

    [Fact]
    public void Enum_becomes_an_edm_enum_type()
    {
        var schema = Build(ModelOf.Build<ShopContext>(), ShopOData.Sets);

        var status = schema.Model.FindDeclaredEntitySet("Products").EntityType.FindProperty("Status").Type;
        status.IsEnum().Should().BeTrue();
        var enumType = (IEdmEnumType)status.Definition;
        enumType.Name.Should().Be("ProductStatus");
        enumType.Members.Select(m => (m.Name, m.Value.Value)).Should().Equal(("Active", 0L), ("Retired", 1L));
        schema.Model.FindDeclaredType("LittleMonkeyGene.OData.Tests.Models.ProductStatus").Should().BeSameAs(enumType);
    }

    [Fact]
    public void Owned_reference_is_left_out_with_a_warning()
    {
        var schema = Build(ModelOf.Build<SupplierContext>(), SupplierOData.Sets);

        schema.Model.FindDeclaredEntitySet("Suppliers").EntityType.FindProperty("Address").Should().BeNull();
        schema.Model.SchemaElements.OfType<IEdmComplexType>().Should().BeEmpty();
        schema.Warnings.Should().ContainSingle().Which.Should().Contain("Address");
        schema.Model.Validate(out var errors).Should().BeTrue(string.Join("; ", errors));
    }

    [Fact]
    public void Complex_properties_are_left_out_with_a_warning_each()
    {
        var schema = Build(ModelOf.Build<ComplexSupplierContext>(), SupplierOData.Sets);

        var supplier = schema.Model.FindDeclaredEntitySet("Suppliers").EntityType;
        supplier.FindProperty("Address").Should().BeNull();
        supplier.FindProperty("Phones").Should().BeNull();
        schema.Warnings.Should().BeEquivalentTo(
            "Complex property 'Address' of entity type Supplier is not supported; it is left out.",
            "Complex collection 'Phones' of entity type Supplier is not supported; it is left out.");
        schema.Model.Validate(out var errors).Should().BeTrue(string.Join("; ", errors));
    }

    [Fact]
    public void Exposed_descriptors_are_those_in_the_model()
    {
        var notes = (EntitySet<Note>)NoteOData.Sets[0];
        var links = (EntitySet<Link>)LinkOData.Sets[0];
        var ignored = Build(ModelOf.Build<IgnoredContext>(), NoteOData.Sets);
        var unsupported = Build(ModelOf.Build<LinkContext>(), LinkOData.Sets);
        var shop = Build(ModelOf.Build<ShopContext>(), ShopOData.Sets);
        var products = (EntitySet<Product>)ShopOData.Sets[1];

        ignored.ExposedProperties(notes).Select(p => p.Name).Should().Equal("Id");
        ignored.IsExposed(notes, "Text").Should().BeFalse();
        unsupported.ExposedProperties(links).Select(p => p.Name).Should().Equal("Id");
        unsupported.IsExposed(links, "Target").Should().BeFalse();
        shop.IsExposed(products, "Price").Should().BeTrue();
        shop.ExposedNavigations(products).Select(n => n.Name).Should().Equal("Category");
        shop.IsExposed(notes, "Id").Should().BeFalse();
    }

    [Fact]
    public void Exposed_properties_are_the_same_instance_on_every_call()
    {
        var shop = Build(ModelOf.Build<ShopContext>(), ShopOData.Sets);
        var products = (EntitySet<Product>)ShopOData.Sets[1];

        shop.ExposedProperties(products).Should().BeSameAs(shop.ExposedProperties(products));
        shop.ExposedProperties(products).Select(p => p.Name).Should().Contain("Price");
    }

    [Fact]
    public void Exposed_navigations_are_the_same_instance_on_every_call()
    {
        var shop = Build(ModelOf.Build<ShopContext>(), ShopOData.Sets);
        var products = (EntitySet<Product>)ShopOData.Sets[1];

        shop.ExposedNavigations(products).Should().BeSameAs(shop.ExposedNavigations(products));
        shop.ExposedNavigations(products).Select(n => n.Name).Should().Equal("Category");
    }

    [Fact]
    public void Exposed_properties_of_a_set_outside_the_schema_are_empty()
    {
        var shop = Build(ModelOf.Build<ShopContext>(), ShopOData.Sets);
        var notes = (EntitySet<Note>)NoteOData.Sets[0];

        shop.ExposedProperties(notes).Should().BeEmpty();
        shop.ExposedNavigations(notes).Should().BeEmpty();
    }

    [Fact]
    public void Schema_lookups_return_exposed_descriptors_only()
    {
        var notes = (EntitySet<Note>)NoteOData.Sets[0];
        var ignored = Build(ModelOf.Build<IgnoredContext>(), NoteOData.Sets);
        var shop = Build(ModelOf.Build<ShopContext>(), ShopOData.Sets);
        var products = (EntitySet<Product>)ShopOData.Sets[1];

        shop.Property(products, "Price").Should().NotBeNull();
        ignored.Property(notes, "Text").Should().BeNull();
        ignored.Property(notes, "Id").Should().NotBeNull();
        shop.Navigation(products, "Category")!.IsCollection.Should().BeFalse();
        shop.Navigation(products, "Price").Should().BeNull();
        shop.Property(notes, "Id").Should().BeNull("the set is not in the schema");
    }

    [Fact]
    public void Shadow_property_is_left_out_with_a_warning()
    {
        var schema = Build(ModelOf.Build<ShadowContext>(), NoteOData.Sets);

        schema.Model.FindDeclaredEntitySet("Notes").EntityType.FindProperty("ShadowNote").Should().BeNull();
        schema.Warnings.Should().ContainSingle().Which.Should().Contain("ShadowNote");
    }

    [Fact]
    public void Keyless_entity_is_left_out_with_a_warning()
    {
        var schema = Build(ModelOf.Build<KeylessContext>(), KeylessOData.Sets);

        schema.Model.FindDeclaredEntitySet("Reports").Should().BeNull();
        schema.Model.FindDeclaredEntitySet("Notes").Should().NotBeNull();
        schema.FindSet(typeof(Report)).Should().BeNull();
        schema.Warnings.Should().ContainSingle().Which.Should().Contain("Report");
    }

    [Fact]
    public void Owned_collection_is_left_out_with_a_warning()
    {
        var schema = Build(ModelOf.Build<PhoneBookContext>(), SupplierOData.Sets);

        schema.IsExposed(SupplierOData.Sets[0], "Phones").Should().BeFalse();
        schema.Model.FindDeclaredEntitySet("Suppliers").EntityType.FindProperty("Phones").Should().BeNull();
        schema.Warnings.Should().ContainSingle().Which.Should().Contain("Phones");
    }

    [Fact]
    public void Unsupported_property_type_is_left_out_with_a_warning()
    {
        var schema = Build(ModelOf.Build<LinkContext>(), LinkOData.Sets);

        schema.Model.FindDeclaredEntitySet("Links").EntityType.FindProperty("Target").Should().BeNull();
        schema.Warnings.Should().ContainSingle().Which.Should().Contain("Target");
    }

    [Fact]
    public void Derived_type_without_a_set_is_left_out_with_a_warning()
    {
        var schema = Build(ModelOf.Build<ZooContext>(), ZooOData.Sets);

        var animal = schema.Model.FindDeclaredEntitySet("Animals").EntityType;
        animal.FindProperty("Barks").Should().BeNull();
        animal.FindProperty("Name").Should().NotBeNull();
        schema.Model.FindDeclaredType("LittleMonkeyGene.OData.Tests.Models.Dog").Should().BeNull();
        schema.Warnings.Should().ContainSingle().Which.Should().Contain("Dog");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Navigation_hidden_on_the_base_type_is_left_out_of_every_derived_set_without_a_warning(bool generatorShaped)
    {
        // The generator registers the inherited Owner on both types; by hand it may be registered on the derived one only.
        var builder = new ApiModelBuilder()
            .Entity<Keeper>("Keepers", _ => { })
            .Entity<Pet>("Pets", _ => { })
            .Entity<Hound>("Hounds", _ => { })
            .Collection<Keeper, Pet>("Pets", k => k.Pets)
            .Reference<Hound, Keeper>("Owner", h => h.Owner!)
            .Configure(static r => new ApiConfiguration<KennelContext>(r).Hide<Pet>(p => p.Owner));
        if (generatorShaped)
        {
            builder.Reference<Pet, Keeper>("Owner", p => p.Owner!);
        }

        var api = builder.Build();

        var schema = EdmModelFactory.Build(
            ModelOf.Build<KennelContext>(),
            KennelOData.Sets,
            NullLogger.Instance,
            "LittleMonkeyGene.OData.Tests.Models",
            api.CanNavigate,
            configured: api);

        schema.Model.FindDeclaredEntitySet("Pets").EntityType.FindProperty("Owner").Should().BeNull();
        schema.Model.FindDeclaredEntitySet("Hounds").EntityType.FindProperty("Owner").Should().BeNull();
        schema.Model.FindDeclaredEntitySet("Keepers").EntityType.FindProperty("Pets").Should().NotBeNull();
        schema.Warnings.Should().BeEmpty();
    }

    [Fact]
    public void Key_without_descriptor_fails()
    {
        var model = ModelOf.Build<WidgetContext>();

        var act = () => Build(model, WidgetOData.Sets);

        act.Should().Throw<InvalidOperationException>().WithMessage(
            "The key of entity type Widget includes property 'Code', which has no descriptor (a shadow property?), so the entity cannot be addressed.");
    }

    [Fact]
    public void Key_without_edm_type_fails()
    {
        var act = () => Build(ModelOf.Build<LinkKeyContext>(), LinkOData.Sets);

        act.Should().Throw<InvalidOperationException>().WithMessage(
            "The key of entity type Link includes property 'Target', which has type Uri, which has no EDM type, so the entity cannot be addressed.");
    }

    [Fact]
    public void Ignored_property_is_not_in_the_model()
    {
        var schema = Build(ModelOf.Build<IgnoredContext>(), NoteOData.Sets);

        schema.Model.FindDeclaredEntitySet("Notes").EntityType.FindProperty("Text").Should().BeNull();
        schema.Warnings.Should().BeEmpty();
    }

    [Fact]
    public void Namespace_defaults_to_Default()
    {
        var schema = EdmModelFactory.Build(ModelOf.Build<StockContext>(), StockOData.Sets, NullLogger.Instance);

        schema.Model.FindDeclaredEntitySet("StockLevels").EntityType.Namespace.Should().Be("Default");
        schema.Model.EntityContainer.Namespace.Should().Be("Default");
    }

    [Fact]
    public void Set_for_an_unmapped_type_fails()
    {
        var act = () => Build(ModelOf.Build<StockContext>(), NoteOData.Sets);

        act.Should().Throw<InvalidOperationException>().WithMessage("*Note*");
    }

    [Fact]
    public void Entity_type_named_like_the_container_fails()
    {
        var act = () => Build(ModelOf.Build<ContainerContext>(), ContainerOData.Sets);

        act.Should().Throw<InvalidOperationException>().WithMessage("*Container*entity container*");
    }

    [Fact]
    public void Generic_entity_type_fails()
    {
        var act = () => Build(ModelOf.Build<BoxContext>(), BoxOData.Sets);

        act.Should().Throw<InvalidOperationException>().WithMessage("*Box*generic*");
    }

    [Fact]
    public void Concurrency_annotation_lists_exposed_tokens()
    {
        var schema = Build(ModelOf.Build<LedgerContext>(), LedgerOData.Sets);

        var csdl = Csdl(schema.Model);
        XNamespace edm = "http://docs.oasis-open.org/odata/ns/edm";
        IEnumerable<XElement>? Concurrency(string set)
            => csdl.Descendants(edm + "EntitySet").Single(e => (string?)e.Attribute("Name") == set)
                .Elements(edm + "Annotation")
                .SingleOrDefault(a => (string?)a.Attribute("Term") == "Org.OData.Core.V1.OptimisticConcurrency")
                ?.Element(edm + "Collection")!.Elements();

        Concurrency("Accounts").Should().NotBeNull();
        Concurrency("Accounts")!.Select(p => (p.Name.LocalName, p.Value)).Should().Equal(("PropertyPath", "Version"));
        Concurrency("Postings").Should().NotBeNull().And.BeEmpty("its token is a shadow property OData cannot name");
        Concurrency("Memos").Should().BeNull();
        var accounts = schema.FindSet(typeof(Account))!;
        schema.HasConcurrency(accounts).Should().BeTrue();
        IsComputed(ModelOf.Build<LedgerContext>(), LedgerOData.Sets, typeof(Account), "Version").Should().BeTrue();
        IsComputed(ModelOf.Build<LedgerContext>(), LedgerOData.Sets, typeof(Account), "Name").Should().BeFalse();
        schema.HasConcurrency(schema.FindSet(typeof(Memo))!).Should().BeFalse();
        schema.Model.Validate(out var errors).Should().BeTrue(string.Join("; ", errors));
    }

    [Fact]
    public void Tokens_and_generated_properties_are_computed()
    {
        var schema = Build(ModelOf.Build<LedgerContext>(), LedgerOData.Sets);

        var csdl = Csdl(schema.Model);
        XNamespace edm = "http://docs.oasis-open.org/odata/ns/edm";
        bool Computed(string type, string property)
            => csdl.Descendants(edm + "EntityType").Single(e => (string?)e.Attribute("Name") == type)
                .Elements(edm + "Property").Single(p => (string?)p.Attribute("Name") == property)
                .Elements(edm + "Annotation")
                .Any(a => (string?)a.Attribute("Term") == "Org.OData.Core.V1.Computed" && (string?)a.Attribute("Bool") == "true");

        Computed("Account", "Version").Should().BeTrue("it is a concurrency token");
        Computed("Memo", "Revision").Should().BeTrue("the database generates it");
        Computed("Account", "Name").Should().BeFalse();
        Computed("Memo", "Text").Should().BeFalse();
        Computed("Account", "Id").Should().BeTrue("EF Core marks a single integer key as generated");
        Computed("LineItem", "OrderNo").Should().BeFalse("the client gives a composite key");
        Computed("Branch", "Region").Should().BeFalse("it has no setter, but the database does not set it");
        schema.Model.Validate(out var errors).Should().BeTrue(string.Join("; ", errors));
    }

    [Fact]
    public void Generated_properties_carry_the_core_term_of_their_write_rule()
    {
        var schema = Build(ModelOf.Build<LedgerContext>(), LedgerOData.Sets);

        var csdl = Csdl(schema.Model);
        XNamespace edm = "http://docs.oasis-open.org/odata/ns/edm";
        IEnumerable<string> Terms(string type, string property)
            => csdl.Descendants(edm + "EntityType").Single(e => (string?)e.Attribute("Name") == type)
                .Elements(edm + "Property").Single(p => (string?)p.Attribute("Name") == property)
                .Elements(edm + "Annotation")
                .Where(a => (string?)a.Attribute("Bool") == "true")
                .Select(a => (string)a.Attribute("Term")!);

        Terms("Memo", "Revision").Should().Equal("Org.OData.Core.V1.Computed");
        Terms("Memo", "Priority").Should().BeEquivalentTo("Org.OData.Core.V1.ComputedDefaultValue", "Org.OData.Core.V1.Immutable");
        Terms("Memo", "Stamped").Should().Equal("Org.OData.Core.V1.Immutable");
        Terms("Memo", "Text").Should().BeEmpty();
        Terms("Memo", "Id").Should().Equal("Org.OData.Core.V1.Computed");
        Terms("Branch", "Region").Should().BeEmpty("a client cannot provide a value for a property without a setter, database default or not");
        var memos = schema.FindSet(typeof(Memo))!;
        IsComputed(ModelOf.Build<LedgerContext>(), LedgerOData.Sets, typeof(Memo), "Priority").Should().BeFalse("an insert takes a value for a database default");
        IsComputed(ModelOf.Build<LedgerContext>(), LedgerOData.Sets, typeof(Memo), "Stamped").Should().BeFalse("an insert takes a value generated only on update");
        schema.CanInsert(memos, "Priority").Should().BeTrue();
        schema.CanInsert(memos, "Stamped").Should().BeTrue();
        schema.CanUpdate(memos, "Priority").Should().BeFalse();
        schema.CanUpdate(memos, "Stamped").Should().BeFalse();
        schema.CanUpdate(memos, "Text").Should().BeTrue();
        schema.Model.Validate(out var errors).Should().BeTrue(string.Join("; ", errors));
    }

    [Fact]
    public void Properties_without_a_setter_are_read_only()
    {
        var schema = Build(ModelOf.Build<LedgerContext>(), LedgerOData.Sets);

        var csdl = Csdl(schema.Model);
        XNamespace edm = "http://docs.oasis-open.org/odata/ns/edm";
        IEnumerable<string> Permissions(string type, string property)
            => csdl.Descendants(edm + "EntityType").Single(e => (string?)e.Attribute("Name") == type)
                .Elements(edm + "Property").Single(p => (string?)p.Attribute("Name") == property)
                .Elements(edm + "Annotation")
                .Where(a => (string?)a.Attribute("Term") == "Org.OData.Core.V1.Permissions")
                .Select(a => (string?)a.Attribute("EnumMember") ?? a.Element(edm + "EnumMember")?.Value ?? string.Empty);

        Permissions("Branch", "Region").Should().Equal("Org.OData.Core.V1.Permission/Read");
        Permissions("Branch", "Name").Should().BeEmpty();
        Permissions("Account", "Version").Should().BeEmpty("a token has a setter; it is computed, not read-only");
        schema.Model.Validate(out var errors).Should().BeTrue(string.Join("; ", errors));
    }

    [Fact]
    public void A_set_without_a_constructible_type_is_not_insertable()
    {
        var schema = Build(ModelOf.Build<ShopContext>(), ShopOData.SetsWithoutCategoryCreate);
        var model = Reparse(schema);

        var categories = model.EntityContainer.FindEntitySet("Categories");
        var products = model.EntityContainer.FindEntitySet("Products");
        Capabilities.Record(model, categories, "InsertRestrictions").Should().Equal(("Insertable", false));
        Capabilities.Record(model, categories, "UpdateRestrictions").Should().Equal(("Updatable", true));
        Capabilities.Record(model, categories, "DeleteRestrictions").Should().Equal(("Deletable", true));
        Capabilities.Record(model, products, "InsertRestrictions").Should().Equal(("Insertable", true));

        // Without a constructor call, an expansion cannot build a category either: not at the top, nor below a product.
        // Category is a product's only navigation, so no $expand of products is served at all.
        var (expandable, refused) = Capabilities.Expand(model, categories);
        expandable.Should().BeFalse();
        refused.Should().BeEmpty();
        (expandable, refused) = Capabilities.Expand(model, products);
        expandable.Should().BeFalse();
        refused.Should().BeEmpty();
        model.Validate(out var errors).Should().BeTrue(string.Join("; ", errors));
    }

    [Fact]
    public void Operation_with_an_unsupported_parameter_leaves_no_complex_type()
    {
        var window = new RecordEntry<Window>([new RecordMember<Window>("From", typeof(double), false, false, null, w => w.From)], null);

        var schema = BuildWith(
            m => m.Function<Total, NoArgs, int>("Odd"),
            Entry(
                "Odd",
                typeof(Total),
                null,
                [new ParameterEntry("Window", typeof(Window), false, false, typeof(Window)), new ParameterEntry("Link", typeof(Uri), false, false, null)],
                [window]));

        schema.Model.SchemaElements.Should().NotContain(e => e.Name == "Window" || e.Name == "Odd");
        schema.Warnings.Should().Equal("Operation Odd has the parameter Link of type Uri, which has no EDM type; it is left out.");
    }

    [Fact]
    public void List_value_of_any_known_collection_is_a_collection()
    {
        var schema = BuildWith(m => m.Function<Counts, NoArgs, IList<int>>("Counts"), Entry("Counts", typeof(Counts), null, [], []));

        schema.Model.FindDeclaredOperations("LittleMonkeyGene.OData.Tests.Models.Counts").Single().ReturnType.FullName()
            .Should().Be("Collection(Edm.Int32)");
        schema.Warnings.Should().BeEmpty();
    }

    [Fact]
    public void Record_parameter_becomes_a_complex_type()
    {
        var window = new RecordEntry<Window>([new RecordMember<Window>("From", typeof(double), false, false, null, w => w.From)], null);

        var schema = BuildWith(
            m => m.Function<Total, NoArgs, int>("Odd"),
            Entry("Odd", typeof(Total), null, [new ParameterEntry("Window", typeof(Window), true, false, typeof(Window))], [window]));

        var parameter = schema.Model.FindDeclaredOperations("LittleMonkeyGene.OData.Tests.Models.Odd").Single().FindParameter("window");
        parameter.Type.FullName().Should().Be("LittleMonkeyGene.OData.Tests.Models.Window");
        parameter.Type.IsNullable.Should().BeTrue();
        schema.Warnings.Should().BeEmpty();
    }

    [Fact]
    public void Operation_bound_to_a_type_without_a_set_is_left_out()
    {
        var schema = BuildWith(
            m => m.BoundAction<Mark, Product, NoArgs, NoResult>("Mark"),
            Entry("Mark", typeof(Mark), typeof(Product), [], []),
            CategoriesOnly());

        schema.Model.SchemaElements.Should().NotContain(e => e.Name == "Mark");
        schema.Warnings.Should().Contain("Operation Mark bound to Product is bound to Product, which has no entity set; it is left out.");
    }

    [Fact]
    public void Operation_returning_a_type_without_a_set_is_left_out()
    {
        var schema = BuildWith(
            m => m.Function<FirstProduct, NoArgs, Product>("FirstProduct"),
            Entry("FirstProduct", typeof(FirstProduct), null, [], []),
            CategoriesOnly());

        schema.Model.SchemaElements.Should().NotContain(e => e.Name == "FirstProduct");
        schema.Warnings.Should().Contain("Operation FirstProduct returns Product, which has no entity set; it is left out.");
    }

    [Fact]
    public void Operation_named_like_the_container_is_refused()
    {
        var act = () => BuildWith(m => m.Action<Touch, NoArgs, NoResult>("Container"), Entry("Container", typeof(Touch), null, [], []));

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("The operation Container (Touch) has the name of the EDM entity container;*");
    }

    [Fact]
    public void Unbound_operation_named_like_an_entity_set_is_refused()
    {
        var act = () => BuildWith(m => m.Action<Touch, NoArgs, NoResult>("Products"), Entry("Products", typeof(Touch), null, [], []));

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("The unbound operation Products (Touch) has the name of the entity set Products;*");
    }

    [Fact]
    public void Parameters_that_camel_case_alike_are_refused()
    {
        var act = () => BuildWith(
            m => m.Function<Total, NoArgs, int>("Odd"),
            Entry(
                "Odd",
                typeof(Total),
                null,
                [new ParameterEntry("Price", typeof(double), false, false, null), new ParameterEntry("price", typeof(double), false, false, null)],
                []));

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("The operation Odd has two parameters named price in the OData model;*");
    }

    private static OperationEntry<NoArgs> Entry(string name, Type operationType, Type? boundType, IReadOnlyList<ParameterEntry> parameters, IReadOnlyList<RecordEntry> records)
        => new OperationEntry<NoArgs>(name, operationType, boundType, parameters, records, false, _ => NoArgs.Value);

    private static List<EntitySet> CategoriesOnly() => [.. ShopOData.Sets.Where(s => s.Name == "Categories")];

    private static ODataSchema BuildWith(Action<ApiModelBuilder> operations, OperationEntry entry, IReadOnlyList<EntitySet>? sets = null)
    {
        var api = new ApiModelBuilder().Entity<Category>("Categories", _ => { }).Entity<Product>("Products", _ => { });
        operations(api);
        return EdmModelFactory.Build(
            ModelOf.Build<ShopContext>(),
            sets ?? ShopOData.Sets,
            NullLogger.Instance,
            "LittleMonkeyGene.OData.Tests.Models",
            operations: api.Build().Operations,
            entries: [entry]);
    }

    // Written as $metadata writes it and read back, so that the annotations are read as a client reads them.
    private static IEdmModel Reparse(ODataSchema schema)
    {
        using var reader = XmlReader.Create(new MemoryStream(schema.Metadata));
        CsdlReader.TryParse(reader, out var model, out var errors).Should().BeTrue(string.Join("; ", errors ?? []));
        return model;
    }

    private static XDocument Csdl(IEdmModel model)
    {
        using var stream = new MemoryStream();
        using (var writer = XmlWriter.Create(stream))
        {
            CsdlWriter.TryWriteCsdl(model, writer, out var errors).Should().BeTrue(string.Join("; ", errors));
        }

        stream.Position = 0;
        return XDocument.Load(stream);
    }

    // Asks the static rule of the exposed property, as the factory does, of the exposed model the schema is built from.
    private static bool IsComputed(IModel model, IReadOnlyList<EntitySet> sets, Type entity, string property)
    {
        var probe = new EdmTypes(new EdmModel(), "LittleMonkeyGene.OData.Tests.Models", clrType => clrType.Name);
        var exposed = ExposedModelBuilder.Build(model, sets, new ODataExposureRules(probe), null);
        return ODataSchema.IsComputed(exposed.Find(entity)!.Properties.Single(p => p.Property.Name == property));
    }

    private static ODataSchema Build(IModel model, IReadOnlyList<EntitySet> sets)
        => EdmModelFactory.Build(model, sets, NullLogger.Instance, "LittleMonkeyGene.OData.Tests.Models");
}

/// <summary>
/// Reads the Capabilities annotations of an entity set.
/// </summary>
internal static class Capabilities
{
    private const string Namespace = "Org.OData.Capabilities.V1.";

    /// <summary>
    /// Gives the properties of a record-valued annotation, each of which must be a boolean.
    /// </summary>
    internal static IReadOnlyList<(string Name, bool Value)> Record(IEdmModel model, IEdmEntitySet set, string term)
        => Booleans(Annotation(model, set, term));

    /// <summary>
    /// Gives the properties of a record-valued annotation, each of which must be a boolean; none when the set does not
    /// state the term.
    /// </summary>
    internal static IReadOnlyList<(string Name, bool Value)> Optional(IEdmModel model, IEdmEntitySet set, string term)
    {
        var annotations = model.FindVocabularyAnnotations<IEdmVocabularyAnnotation>(set, Namespace + term).ToList();
        annotations.Should().HaveCountLessThanOrEqualTo(1);
        return annotations.Count == 0 ? [] : Booleans(annotations[0].Value);
    }

    /// <summary>
    /// Gives the value of a tag annotation.
    /// </summary>
    internal static bool Tag(IEdmModel model, IEdmEntitySet set, string term)
        => Annotation(model, set, term).Should().BeAssignableTo<IEdmBooleanConstantExpression>().Which.Value;

    /// <summary>
    /// Gives whether the set is expandable and the navigations it states cannot be expanded.
    /// </summary>
    internal static (bool Expandable, IReadOnlyList<string> NonExpandable) Expand(IEdmModel model, IEdmEntitySet set)
    {
        var record = Annotation(model, set, "ExpandRestrictions").Should().BeAssignableTo<IEdmRecordExpression>().Which;
        record.Properties.Select(p => p.Name).Should().BeSubsetOf(["Expandable", "NonExpandableProperties"]);
        var expandable = record.FindProperty("Expandable").Value.Should().BeAssignableTo<IEdmBooleanConstantExpression>().Which.Value;
        var paths = new List<string>();
        if (record.FindProperty("NonExpandableProperties") is { } refused)
        {
            var collection = refused.Value.Should().BeAssignableTo<IEdmCollectionExpression>().Which;
            paths.AddRange(collection.Elements.Cast<IEdmPathExpression>().Select(p => p.Path));
        }

        return (expandable, paths);
    }

    /// <summary>
    /// Gives each restricted navigation with its insert, update and delete restrictions, in that order; none when the
    /// set states no navigation restrictions, which it does when it has no navigation.
    /// </summary>
    internal static IReadOnlyList<(string Navigation, IReadOnlyList<(string Name, bool Value)> Writes)> NavigationRestrictions(IEdmModel model, IEdmEntitySet set)
    {
        var annotations = model.FindVocabularyAnnotations<IEdmVocabularyAnnotation>(set, Namespace + "NavigationRestrictions").ToList();
        annotations.Should().HaveCountLessThanOrEqualTo(1);
        if (annotations.Count == 0)
        {
            return [];
        }

        var record = annotations[0].Value.Should().BeAssignableTo<IEdmRecordExpression>().Which;
        record.Properties.Select(p => p.Name).Should().Equal("RestrictedProperties");
        var restricted = record.FindProperty("RestrictedProperties").Value.Should().BeAssignableTo<IEdmCollectionExpression>().Which;
        var result = new List<(string, IReadOnlyList<(string, bool)>)>();
        foreach (var restriction in restricted.Elements.Cast<IEdmRecordExpression>())
        {
            restriction.Properties.Select(p => p.Name).Should().Equal("NavigationProperty", "InsertRestrictions", "UpdateRestrictions", "DeleteRestrictions");
            var navigation = ((IEdmPathExpression)restriction.FindProperty("NavigationProperty").Value).Path;
            result.Add((navigation, restriction.Properties.Skip(1).SelectMany(p => Booleans(p.Value)).ToList()));
        }

        return result;
    }

    private static IEdmExpression Annotation(IEdmModel model, IEdmEntitySet set, string term)
        => model.FindVocabularyAnnotations<IEdmVocabularyAnnotation>(set, Namespace + term)
            .Should().ContainSingle($"{set.Name} states {term} once").Which.Value;

    private static List<(string Name, bool Value)> Booleans(IEdmExpression value)
        => value.Should().BeAssignableTo<IEdmRecordExpression>().Which.Properties
            .Select(p => (p.Name, p.Value.Should().BeAssignableTo<IEdmBooleanConstantExpression>().Which.Value))
            .ToList();
}
