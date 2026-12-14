using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using LittleMonkeyGene.Core.Tests.Shop;

namespace LittleMonkeyGene.Core.Tests.Sets;

/// <summary>
/// <see cref="EntitySets"/> turns Core's neutral entries into the entity sets both adapters read through.
/// </summary>
public sealed class EntitySetsTests
{
    private static IReadOnlyList<EntitySetEntry> Entries { get; } =
    [
        new EntitySetEntry<Category>(
            "Categories",
            null,
            null,
            [
                new PropertyEntry<Category, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Category, string>("Name", e => e.Name, e => e.Name, null),
            ],
            [
                new CollectionEntry<Category, Product>("Products", e => e.Products, e => e.Products),
            ]),
        new EntitySetEntry<Product>(
            "Products",
            () => new Product(),
            () => new Product { Name = "made" },
            [
                new PropertyEntry<Product, double>("Price", e => e.Price, e => e.Price, (e, v) => e.Price = v),
            ],
            [
                new ReferenceEntry<Product, Category>("Category", e => e.Category, e => e.Category),
            ]),
    ];

    [Fact]
    public void Builds_one_set_per_entry_in_order_at_its_entity_type()
    {
        var sets = EntitySets.Build(Entries, TestProtocol.Instance);

        sets.Select(s => (s.Name, s.ClrType)).Should().Equal(("Categories", typeof(Category)), ("Products", typeof(Product)));
        sets[0].Should().BeOfType<EntitySet<Category>>();
        sets[1].Should().BeOfType<EntitySet<Product>>();
    }

    [Fact]
    public void Takes_the_factory_for_inserts_and_the_expression_for_projections()
    {
        var sets = EntitySets.Build(Entries, TestProtocol.Instance);

        var categories = (EntitySet<Category>)sets[0];
        categories.CreateInstance.Should().BeNull();
        categories.CanCreate.Should().BeFalse();
        categories.Create.Should().BeNull();
        categories.CreateExpression.Should().BeNull();
        var products = (EntitySet<Product>)sets[1];
        products.CreateExpression!.Type.Should().Be<Product>();
        products.Create.Should().BeSameAs(((EntitySetEntry<Product>)Entries[1]).Create);
        products.CanCreate.Should().BeTrue();
        products.CreateInstance!().Name.Should().Be("made", "inserts use the precompiled factory, not the expression compiled");
    }

    [Fact]
    public void Factory_without_expression_inserts_but_does_not_project()
    {
        var sets = EntitySets.Build(
        [
            new EntitySetEntry<Product>("Products", null, () => new Product { Name = "made" }, [], []),
        ],
        TestProtocol.Instance);

        var products = (EntitySet<Product>)sets[0];
        products.CanCreate.Should().BeTrue();
        products.CreateInstance!().Name.Should().Be("made");
        products.CreateExpression.Should().BeNull();
    }

    [Fact]
    public void Expression_without_factory_is_compiled_for_inserts()
    {
        var sets = EntitySets.Build(
        [
            new EntitySetEntry<Product>("Products", () => new Product(), null, [], []),
        ],
        TestProtocol.Instance);

        var products = (EntitySet<Product>)sets[0];
        products.CanCreate.Should().BeTrue();
        products.CreateInstance!().Should().BeOfType<Product>();
        products.CreateExpression!.Type.Should().Be<Product>();
    }

    [Fact]
    public void Factory_that_is_not_a_parameterless_constructor_call_inserts_but_does_not_project()
    {
        var entry = new EntitySetEntry<Product>(
            "Products",
            () => Make(),
            Make,
            [new PropertyEntry<Product, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v)],
            []);

        var act = () => EntitySets.Of(entry, TestProtocol.Instance);

        var products = act.Should().NotThrow().Subject;
        products.CanCreate.Should().BeTrue();
        products.CreateInstance!().Name.Should().Be("made");
        products.CreateExpression.Should().BeNull();
        products.Create.Should().NotBeNull();
        products.CanProject(["Id"]).Should().BeFalse();
    }

    [Fact]
    public void Properties_keep_value_type_and_writability()
    {
        var categories = (EntitySet<Category>)EntitySets.Build(Entries, TestProtocol.Instance)[0];

        categories.Properties.Select(p => (p.Name, p.ValueType, p.CanWrite))
            .Should().Equal(("Id", typeof(int), true), ("Name", typeof(string), false));
        var category = new Category { Id = 4 };
        categories.FindProperty("Id")!.Get(category).Should().Be(4);
        categories.FindProperty("Id")!.Set(category, 5);
        category.Id.Should().Be(5);
    }

    [Fact]
    public void Navigations_keep_their_kind_target_and_getter()
    {
        var sets = EntitySets.Build(Entries, TestProtocol.Instance);
        var category = new Category { Id = 1 };
        var product = new Product { Category = category };
        category.Products.Add(product);

        var products = ((EntitySet<Category>)sets[0]).FindNavigation("Products");
        products.Should().BeOfType<EntityCollection<Category, Product>>();
        products!.GetValue(category).Should().BeSameAs(category.Products);
        var reference = ((EntitySet<Product>)sets[1]).FindNavigation("Category");
        reference.Should().BeOfType<EntityReference<Product, Category>>()
            .Which.ReferencePath.Should().NotBeNull();
        reference!.GetValue(product).Should().BeSameAs(category);
    }

    [Fact]
    public void Every_descriptor_converts_with_the_protocol_it_was_built_with()
    {
        var tested = EntitySets.Build(Entries, TestProtocol.Instance);
        var strict = EntitySets.Build(Entries, StrictProtocol.Instance);

        Expression.Lambda<Func<double>>(((EntitySet<Product>)tested[1]).FindProperty("Price")!.Literal(4)).Compile()().Should().Be(4);
        var price = () => ((EntitySet<Product>)strict[1]).FindProperty("Price")!.Literal(4);
        price.Should().Throw<StrictProtocolException>().WithMessage("*Price*");
        Refusals(tested).Should().AllBeOfType<TestProtocolException>().And.HaveCount(4);
        Refusals(strict).Should().AllBeOfType<StrictProtocolException>().And.HaveCount(4);
    }

    [Fact]
    public void Descriptor_finds_every_descriptor_of_the_entry()
    {
        var sets = EntitySets.Build(Entries, TestProtocol.Instance);

        foreach (var set in sets)
        {
            var entry = Entries.Single(e => e.Name == set.Name);
            IEntitySetDescriptor<EntityProperty, EntityNavigation> descriptor = set;
            foreach (var name in PropertyNames(entry))
            {
                set.Descriptor(name).Should().NotBeNull().And.BeSameAs(descriptor.Property(name));
                set.Descriptor(name)!.Name.Should().Be(name);
            }

            foreach (var name in NavigationNames(entry))
            {
                set.NavigationDescriptor(name).Should().NotBeNull().And.BeSameAs(descriptor.Navigation(name));
                set.NavigationDescriptor(name)!.Name.Should().Be(name);
            }

            set.Descriptor("Missing").Should().BeNull();
            set.NavigationDescriptor("Missing").Should().BeNull();
        }
    }

    [Fact]
    public void Set_visitor_closes_the_entity_type()
    {
        var sets = EntitySets.Build(Entries, TestProtocol.Instance);

        sets.Select(s => s.Accept(new SetTypes())).Should().Equal((typeof(Category), sets[0]), (typeof(Product), sets[1]));
    }

    [Fact]
    public void Navigation_visitor_closes_the_target_type()
    {
        var sets = EntitySets.Build(Entries, TestProtocol.Instance);

        ((EntitySet<Category>)sets[0]).FindNavigation("Products")!.Accept(new NavigationTypes<Category>())
            .Should().Be(("collection", typeof(Product)));
        ((EntitySet<Product>)sets[1]).FindNavigation("Category")!.Accept(new NavigationTypes<Product>())
            .Should().Be(("reference", typeof(Category)));
    }

    private static Product Make() => new() { Name = "made" };

    private static IEnumerable<string> PropertyNames(EntitySetEntry entry) => entry switch
    {
        EntitySetEntry<Category> categories => categories.Properties.Select(p => p.Name),
        EntitySetEntry<Product> products => products.Properties.Select(p => p.Name),
        _ => throw new InvalidOperationException(),
    };

    private static IEnumerable<string> NavigationNames(EntitySetEntry entry) => entry switch
    {
        EntitySetEntry<Category> categories => categories.Navigations.Select(n => n.Name),
        EntitySetEntry<Product> products => products.Navigations.Select(n => n.Name),
        _ => throw new InvalidOperationException(),
    };

    /// <summary>
    /// Gives the exception of every value refusal and every reference's <c>Any</c> of the sets: a value nothing
    /// converts for each property, an <c>Any</c> for each reference.
    /// </summary>
    private static List<Exception> Refusals(IReadOnlyList<EntitySet> sets)
    {
        var refusals = new List<Exception>();
        foreach (var set in sets)
        {
            var entry = Entries.Single(e => e.Name == set.Name);
            foreach (var name in PropertyNames(entry))
            {
                refusals.Add(Catch(() => set.Descriptor(name)!.Literal(new object())));
            }

            foreach (var name in NavigationNames(entry))
            {
                var navigation = set.NavigationDescriptor(name)!;
                if (!navigation.IsCollection)
                {
                    refusals.Add(Catch(() => navigation.Any(Expression.Parameter(navigation.TargetType), null)));
                }
            }
        }

        return refusals;
    }

    private static Exception Catch(Action action)
    {
        try
        {
            action();
        }
        catch (Exception e)
        {
            return e;
        }

        throw new InvalidOperationException("Nothing was refused.");
    }

    /// <summary>
    /// A protocol that takes only <see langword="null"/> and an instance of the target type, with its own exception.
    /// </summary>
    private sealed class StrictProtocol : AdapterProtocol
    {
        public static readonly StrictProtocol Instance = new();

        internal override bool TryConvert(object? value, Type target, out object? result)
        {
            result = value;
            return value is null ? !target.IsValueType : target.IsInstanceOfType(value);
        }

        internal override Exception BadValue(string message) => new StrictProtocolException(message);

        internal override Exception NotACollection(string navigation) => new StrictProtocolException(navigation);
    }

    private sealed class StrictProtocolException(string message) : Exception(message);

    private sealed class SetTypes : IEntitySetVisitor<(Type, EntitySet)>
    {
        public (Type, EntitySet) Visit<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(EntitySet<T> set)
            where T : class
            => (typeof(T), set);
    }

    private sealed class NavigationTypes<TParent> : IEntityNavigationVisitor<TParent, (string, Type)>
        where TParent : class
    {
        public (string, Type) VisitReference<[DynamicallyAccessedMembers(Trimming.EntityMembers)] TChild>(EntityReference<TParent, TChild> reference)
            where TChild : class
            => ("reference", typeof(TChild));

        public (string, Type) VisitCollection<[DynamicallyAccessedMembers(Trimming.EntityMembers)] TChild>(EntityCollection<TParent, TChild> collection)
            where TChild : class
            => ("collection", typeof(TChild));
    }
}
