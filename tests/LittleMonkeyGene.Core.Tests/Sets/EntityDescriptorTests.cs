using System.Linq.Expressions;
using System.Security.Claims;
using LittleMonkeyGene.Core.Tests.Shop;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.Core.Tests.Sets;

/// <summary>
/// Core's descriptors of entity sets, properties and navigations, which both adapters read through.
/// </summary>
public sealed class EntityDescriptorTests
{
    private static readonly IReadOnlyList<EntitySetEntry> Entries =
    [
        new EntitySetEntry<Category>(
            "Categories",
            () => new Category(),
            () => new Category(),
            [
                new PropertyEntry<Category, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Category, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v),
            ],
            [
                new CollectionEntry<Category, Product>("Products", e => e.Products, e => e.Products),
            ]),
        new EntitySetEntry<Product>(
            "Products",
            () => new Product(),
            () => new Product(),
            [
                new PropertyEntry<Product, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Product, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v),
                new PropertyEntry<Product, double>("Price", e => e.Price, e => e.Price, (e, v) => e.Price = v),
                new PropertyEntry<Product, bool>("Discontinued", e => e.Discontinued, e => e.Discontinued, (e, v) => e.Discontinued = v),
                new PropertyEntry<Product, int>("TenantId", e => e.TenantId, e => e.TenantId, (e, v) => e.TenantId = v),
                new PropertyEntry<Product, int>("CategoryId", e => e.CategoryId, e => e.CategoryId, (e, v) => e.CategoryId = v),
            ],
            [
                new ReferenceEntry<Product, Category>("Category", e => e.Category, e => e.Category),
            ]),
    ];

    private static readonly IReadOnlyList<EntitySet> Sets = EntitySets.Build(Entries, TestProtocol.Instance);

    private static EntitySet<Category> Categories => (EntitySet<Category>)Sets[0];

    private static EntitySet<Product> Products => (EntitySet<Product>)Sets[1];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Set_exposes_name_type_and_factory()
    {
        Products.Name.Should().Be("Products");
        Products.ClrType.Should().Be<Product>();
        Products.CreateInstance!().Should().BeOfType<Product>();
        Products.Properties.Select(p => p.Name).Should().Contain("Price");
        Products.Navigations.Should().ContainSingle().Which.Should().Match<EntityNavigation<Product>>(
            n => n.Name == "Category" && n.TargetType == typeof(Category) && !n.IsCollection);
    }

    [Fact]
    public void Create_expression_is_kept_only_for_a_parameterless_constructor_call()
    {
        Products.CreateExpression!.Arguments.Should().BeEmpty();
        Expression<Func<Product>> named = () => new Product { Name = "x" };
        var custom = new EntitySet<Product>("Products", named, () => new Product { Name = "x" }, [], []);
        custom.CreateExpression.Should().BeNull();
        custom.Create.Should().BeSameAs(named);
        custom.CreateInstance!().Name.Should().Be("x");
        new EntitySet<Product>("Products", null, null, [], []).CreateInstance.Should().BeNull();
    }

    [Fact]
    public void Two_descriptors_of_one_name_fail()
    {
        var id = new EntityProperty<Product, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v, TestProtocol.Instance);

        var act = () => new EntitySet<Product>("Products", () => new Product(), () => new Product(), [id, id], []);

        act.Should().Throw<ArgumentException>().WithMessage("*'Id'*");
    }

    [Fact]
    public void Property_can_project_only_a_settable_property_read_on_its_parameter()
    {
        var name = new EntityProperty<Product, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v, TestProtocol.Instance);
        var length = new EntityProperty<Product, int>("Length", e => e.Name.Length, e => e.Name.Length, null, TestProtocol.Instance);
        var tenant = new EntityProperty<ITenantOwned, int>("TenantId", e => e.TenantId, e => e.TenantId, null, TestProtocol.Instance);

        name.CanProject.Should().BeTrue();
        name.Template.Should().BeAssignableTo<Expression<Func<Product, string>>>();
        name.GetValue(new Product { Name = "boxed" }).Should().Be("boxed");
        length.CanProject.Should().BeFalse();
        tenant.CanProject.Should().BeFalse("the property has no setter");

        // The templates are what a selection accepts.
        var selection = new EntitySelection(Products.CreateExpression!, [Property("Name").Template], []);
        selection.EntityType.Should().Be<Product>();
        Products.CreateInstance!().Should().BeOfType<Product>();
    }

    [Fact]
    public void Navigation_can_project_only_a_settable_property_read_on_its_parameter()
    {
        var elsewhere = new EntityReference<Product, Category>("Elsewhere", e => e.Category.Products[0].Category, e => e.Category, TestProtocol.Instance);
        var filtered = new EntityCollection<Category, Product>("Filtered", e => e.Products.Where(p => p.Discontinued), e => e.Products);

        Products.FindNavigation("Category")!.CanProject.Should().BeTrue();
        Categories.FindNavigation("Products")!.CanProject.Should().BeTrue("the conversion to a sequence is not a read of its own");
        elsewhere.CanProject.Should().BeFalse();
        filtered.CanProject.Should().BeFalse();
    }

    [Fact]
    public void Collection_navigation_reports_its_target()
    {
        var products = Categories.Navigations.Single();

        products.IsCollection.Should().BeTrue();
        products.TargetType.Should().Be<Product>();
    }

    [Fact]
    public void Access_inlines_the_template()
    {
        var parameter = Expression.Parameter(typeof(Product), "p");

        var access = Property("Price").Access(parameter);

        access.Should().BeAssignableTo<MemberExpression>().Which.Expression.Should().BeSameAs(parameter);
        access.Type.Should().Be<double>();
        access.ToString().Should().Be("p.Price");
        Products.FindNavigation("Category")!.Access(parameter).ToString().Should().Be("p.Category");
    }

    [Fact]
    public void Literal_is_a_member_read_on_a_closure_constant()
    {
        var literal = Property("Id").Literal(5L);

        var member = literal.Should().BeAssignableTo<MemberExpression>("EF must see a closure read, not a constant").Subject;
        member.Expression.Should().BeOfType<ConstantExpression>();
        member.Type.Should().Be<int>();
        Expression.Lambda<Func<int>>(literal).Compile()().Should().Be(5);

        // The guard refuses a captured value whose type is built from an entity type, such as a closure of EntityProperty<Product, int>.
        member.Expression!.Type.GenericTypeArguments.Should().NotContain(typeof(Product));

        // The value is converted to the property type, null included where the type takes it.
        Property("Price").Literal(5).Type.Should().Be<double>();
        Expression.Lambda<Func<double>>(Property("Price").Literal(5)).Compile()().Should().Be(5.0);
        var none = Property("Name").Literal(null);
        none.Should().BeAssignableTo<MemberExpression>();
        Expression.Lambda<Func<string>>(none).Compile()().Should().BeNull();
    }

    [Fact]
    public void Value_the_protocol_cannot_convert_is_refused_with_the_protocols_exception()
    {
        var act = () => Property("Id").Literal("x");

        act.Should().Throw<TestProtocolException>().WithMessage("The value 'x' is not valid for property 'Id' of type Int32.");
    }

    [Fact]
    public void Get_and_set_use_the_typed_delegates()
    {
        var product = new Product { Price = 2.5 };

        Property("Price").Get(product).Should().Be(2.5);
        Property("Price").Set(product, 4);
        product.Price.Should().Be(4);
        Property("Price").CanWrite.Should().BeTrue();
        Property("Price").ValueType.Should().Be<double>();
    }

    [Fact]
    public void Nullable_value_type_property_takes_null_and_a_value()
    {
        var stock = new EntityProperty<Shelf, int?>("Stock", e => e.Stock, e => e.Stock, (e, v) => e.Stock = v, TestProtocol.Instance);
        var shelf = new Shelf { Stock = 3 };

        var five = stock.Literal(5L);
        five.Should().BeAssignableTo<MemberExpression>("EF must see a closure read, not a constant");
        five.Type.Should().Be<int?>();
        Expression.Lambda<Func<int?>>(five).Compile()().Should().Be(5);
        var none = stock.Literal(null);
        none.Should().BeAssignableTo<MemberExpression>();
        none.Type.Should().Be<int?>();
        Expression.Lambda<Func<int?>>(none).Compile()().Should().BeNull();

        stock.Get(shelf).Should().Be(3);
        stock.Set(shelf, null);
        shelf.Stock.Should().BeNull();
        stock.Get(shelf).Should().BeNull();
        stock.Set(shelf, 7L);
        shelf.Stock.Should().Be(7);
        stock.Get(shelf).Should().Be(7);
    }

    [Fact]
    public void Property_without_setter_cannot_be_written()
    {
        var property = new EntityProperty<Product, int>("Id", e => e.Id, e => e.Id, null, TestProtocol.Instance);

        property.CanWrite.Should().BeFalse();
        var act = () => property.Set(new Product(), 1);
        act.Should().Throw<InvalidOperationException>().WithMessage("*Id*");
    }

    [Fact]
    public void Order_refuses_a_path_that_does_not_lead_to_the_declaring_type()
    {
        var query = new ApiQuery<Category>(null!, null!);
        Expression<Func<Category, Category>> wrongTarget = c => c;

        var act = () => Property("Price").Order(query, wrongTarget, descending: false, then: false);

        act.Should().Throw<ArgumentException>().WithMessage("*Price*Category*Product*");
    }

    [Fact]
    public async Task Ordering_by_the_identity_path_sorts_as_the_template()
    {
        using var shop = ShopDb.CreateSeeded();
        var services = new ServiceCollection();
        services.AddScoped(_ => shop.NewContext());
        services.AddSingleton(new ApiModelBuilder()
            .Entity<Category>("Categories", _ => { })
            .Entity<Product>("Products", _ => { })
            .Build());
        services.AddInProcessApi<ShopContext>();
        await using var provider = services.BuildServiceProvider();
        var caller = provider.GetRequiredService<IApi<ShopContext>>().For(new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "user")], "test")));
        var name = (EntityProperty<Product, string>)Property("Name");

        var ordered = await name.Order(caller.Query<Product>(), EntitySet<Product>.Identity, descending: true, then: false).ToListAsync(Ct);
        var sorted = await caller.Query<Product>().Sort((Expression<Func<Product, string>>)name.Template, descending: true, then: false).ToListAsync(Ct);

        ordered.Value.Select(p => p.Name).Should().Equal("Saw", "Hammer", "Drill");
        ordered.Value.Select(p => p.Id).Should().Equal(sorted.Value.Select(p => p.Id));
    }

    [Fact]
    public void Collections_test_any_and_all()
    {
        var parameter = Expression.Parameter(typeof(Category), "c");
        var products = Categories.Navigations.Single();
        var source = products.Access(parameter);

        products.Any(source, null).ToString().Should().Be("c.Products.Any()");
        products.Any(source, p => Expression.Constant(true)).ToString().Should().Be("c.Products.Any(element => True)");
        products.All(source, p => Expression.Constant(true)).ToString().Should().Be("c.Products.All(element => True)");
        var reference = Products.FindNavigation("Category")!;
        var act = () => reference.Any(source, null);
        act.Should().Throw<TestProtocolException>();
    }

    [Fact]
    public void Reference_any_and_all_throw_the_protocols_not_a_collection()
    {
        var reference = Products.FindNavigation("Category")!;
        var source = reference.Access(Expression.Parameter(typeof(Product), "p"));

        var any = () => reference.Any(source, null);
        var all = () => reference.All(source, p => Expression.Constant(true));

        any.Should().Throw<TestProtocolException>().WithMessage("not a collection: Category");
        all.Should().Throw<TestProtocolException>().WithMessage("not a collection: Category");
    }

    [Fact]
    public void Reference_has_a_path_and_a_collection_none()
    {
        var reference = (EntityReference<Product, Category>)Products.FindNavigation("Category")!;

        reference.ReferencePath.Should().BeSameAs(reference.Template);
        Categories.FindNavigation("Products")!.ReferencePath.Should().BeNull();
    }

    private static EntityProperty<Product> Property(string name) => Products.Properties.Single(p => p.Name == name);

    /// <summary>
    /// An entity with a nullable value-type property.
    /// </summary>
    private sealed class Shelf
    {
        public int? Stock { get; set; }
    }
}
