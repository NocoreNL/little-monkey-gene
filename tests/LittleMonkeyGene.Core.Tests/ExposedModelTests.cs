using System.Linq.Expressions;
using LittleMonkeyGene.Core.Tests.Exposure;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene.Core.Tests;

public class ExposedModelTests
{
    private static readonly TestSet Products = new(
        "Products",
        typeof(Product),
        [new("Id", typeof(int)), new("CategoryId", typeof(int)), new("Name", typeof(string)), new("Price", typeof(decimal))],
        [new("Category", typeof(Category), IsCollection: false)]);

    private static readonly TestSet Tags = new("Tags", typeof(Tag), [new("Id", typeof(int)), new("Name", typeof(string))], []);

    private static readonly TestSet Categories = new(
        "Categories",
        typeof(Category),
        [new("Id", typeof(int)), new("Name", typeof(string))],
        [new("Products", typeof(Product), IsCollection: true)]);

    [Fact]
    public void Exposes_properties_keys_and_navigations()
    {
        var exposed = Build([Products, Categories]);

        var product = exposed.Find(typeof(Product))!;
        product.Properties.Select(p => p.Property.Name).Should().Equal("Id", "CategoryId", "Name");
        product.Property("Price").Should().BeNull();
        product.Property("Created").Should().BeNull();
        product.Keys.Should().ContainSingle().Which.Property.Name.Should().Be("Id");
        product.Keys[0].IsKey.Should().BeTrue();
        product.Keys[0].IsSetByServer.Should().BeTrue();
        product.Navigations.Should().ContainSingle().Which.Target.Set.Name.Should().Be("Categories");
        product.Navigation("Category").Should().BeSameAs(Products.Navigation("Category"));
        exposed.Entities.Select(e => e.Set.Name).Should().Equal("Products", "Categories");
    }

    [Fact]
    public void Warnings_are_in_the_order_met()
    {
        var exposed = Build([Products, Categories]);

        exposed.Warnings.Should().Equal(
            "Property 'Created' of entity type Product has no descriptor (a shadow property?); it is left out.",
            "Property 'Price' of entity type Product has type Decimal, which the test refuses; it is left out.",
            "Owned reference 'Address' of entity type Category is not supported; it is left out.",
            "Entity type Tag has no entity set; it is left out.");
    }

    [Fact]
    public void A_refused_key_property_throws()
    {
        var build = () => Build([Categories], new TestRules([typeof(int)], []));

        build.Should().Throw<InvalidOperationException>().WithMessage(
            "The key of entity type Category includes property 'Id', which has type Int32, which the test refuses, so the test cannot address it.");
    }

    [Fact]
    public void A_navigation_to_a_refused_set_is_left_out()
    {
        var exposed = Build([Products, Categories], new TestRules([typeof(decimal)], ["Categories"]));

        exposed.Find(typeof(Product))!.Navigations.Should().BeEmpty();
        exposed.Find(typeof(Category)).Should().BeNull();
        exposed.Warnings.Should().Contain("Entity set 'Categories' is refused.");
        exposed.Warnings.Should().Contain(
            "Navigation 'Category' of entity type Product leads to Category, which the test leaves out; it is left out.");
    }

    [Fact]
    public void An_unregistered_navigation_is_left_out()
    {
        var exposed = Build([Products, Categories], canNavigate: (_, _, _, _) => false);

        exposed.Find(typeof(Product))!.Navigations.Should().BeEmpty();
        exposed.Warnings.Should().Contain(
            "Navigation 'Category' of entity type Product is not registered in the API model; it is left out.");
    }

    [Fact]
    public void Configured_omissions_are_left_out_without_a_warning()
    {
        var configured = new ApiModelBuilder()
            .Entity<Category>("Categories", _ => { })
            .Entity<Product>("Products", _ => { })
            .Entity<Tag>("Tags", _ => { })
            .Reference<Product, Category>("Category", p => p.Category)
            .Collection<Category, Product>("Products", c => c.Products)
            .Configure(static r => new ApiConfiguration<ExposureContext>(r).Hide(db => db.Categories).NestedOnly(db => db.Products))
            .Build();

        var exposed = Build([Products, Categories, Tags], canNavigate: configured.CanNavigate, configured: configured);

        exposed.Find(typeof(Category)).Should().BeNull();
        exposed.Find(typeof(Product))!.Navigations.Should().BeEmpty();
        exposed.Find(typeof(Product))!.NestedOnly.Should().BeTrue();
        exposed.Find(typeof(Tag))!.NestedOnly.Should().BeFalse();
        exposed.Warnings.Should().NotContain(w => w.Contains("Category", StringComparison.Ordinal));
    }

    [Fact]
    public void An_unconfigured_omission_still_warns_next_to_configured_ones()
    {
        // Category.Products is hidden by name and Tags as a set; Product.Category is simply not registered.
        var configured = new ApiModelBuilder()
            .Entity<Category>("Categories", _ => { })
            .Entity<Product>("Products", _ => { })
            .Entity<Tag>("Tags", _ => { })
            .Collection<Category, Product>("Products", c => c.Products)
            .Configure(static r => new ApiConfiguration<ExposureContext>(r).Hide(db => db.Tags).Hide<Category>(c => c.Products))
            .Build();

        var exposed = Build([Products, Categories, Tags], canNavigate: configured.CanNavigate, configured: configured);

        exposed.Find(typeof(Tag)).Should().BeNull();
        exposed.Find(typeof(Category))!.Navigations.Should().BeEmpty();
        exposed.Find(typeof(Product))!.Navigations.Should().BeEmpty();
        exposed.Warnings.Should().Contain("Navigation 'Category' of entity type Product is not registered in the API model; it is left out.");
        exposed.Warnings.Should().NotContain(w => w.Contains("Tag", StringComparison.Ordinal) || w.Contains("'Products'", StringComparison.Ordinal));
    }

    [Fact]
    public void A_hidden_navigation_to_a_type_without_a_set_is_left_out_without_a_warning()
    {
        // As generated, Product has no descriptor for Category when Category has no set of its own.
        var productsAlone = new TestSet(
            "Products",
            typeof(Product),
            [new("Id", typeof(int)), new("CategoryId", typeof(int)), new("Name", typeof(string)), new("Price", typeof(decimal))],
            []);
        var configured = new ApiModelBuilder()
            .Entity<Product>("Products", _ => { })
            .Entity<Tag>("Tags", _ => { })
            .Configure(static r => new ApiConfiguration<ExposureContext>(r).Hide<Product>(p => p.Category))
            .Build();

        var plain = Build([productsAlone, Tags]);
        var exposed = Build([productsAlone, Tags], canNavigate: configured.CanNavigate, configured: configured);

        plain.Warnings.Should().Contain("Navigation 'Category' of entity type Product has no descriptor; it is left out.");
        exposed.Find(typeof(Product))!.Navigations.Should().BeEmpty();
        exposed.Warnings.Should().NotContain(w => w.StartsWith("Navigation 'Category'", StringComparison.Ordinal));
    }

    [Fact]
    public void A_derived_type_of_a_hidden_hierarchy_is_left_out_without_a_warning()
    {
        var configured = new ApiModelBuilder()
            .Entity<Animal>("Animals", _ => { })
            .Configure(static r => new ApiConfiguration<HierarchyContext>(r).Hide(db => db.Animals))
            .Build();
        var animals = new TestSet("Animals", typeof(Animal), [new("Id", typeof(int))], []);
        using var context = new HierarchyContext();

        var plain = ExposedModelBuilder.Build(context.Model, [animals], new TestRules([], []), null);
        var exposed = ExposedModelBuilder.Build(context.Model, [animals], new TestRules([], []), null, configured);

        plain.Warnings.Should().ContainSingle().Which.Should().StartWith("Entity type Dog derives from Animal");
        exposed.Entities.Should().BeEmpty();
        exposed.Warnings.Should().BeEmpty();
    }

    [Fact]
    public void A_navigation_to_a_derived_type_of_a_hidden_hierarchy_is_left_out_without_a_warning()
    {
        // As generated, Keeper has no descriptor for Puppies: Puppy has no set of its own, and Pets is hidden.
        var configured = new ApiModelBuilder()
            .Entity<Keeper>("Keepers", _ => { })
            .Entity<Pet>("Pets", _ => { })
            .Configure(static r => new ApiConfiguration<KennelContext>(r).Hide(db => db.Pets))
            .Build();
        var keepers = new TestSet("Keepers", typeof(Keeper), [new("Id", typeof(int))], []);
        var pets = new TestSet("Pets", typeof(Pet), [new("Id", typeof(int))], []);
        using var context = new KennelContext();

        var plain = ExposedModelBuilder.Build(context.Model, [keepers, pets], new TestRules([], []), null);
        var exposed = ExposedModelBuilder.Build(context.Model, [keepers, pets], new TestRules([], []), configured.CanNavigate, configured);

        plain.Warnings.Should().Contain("Navigation 'Puppies' of entity type Keeper has no descriptor; it is left out.");
        exposed.Find(typeof(Keeper))!.Navigations.Should().BeEmpty();
        exposed.Warnings.Should().BeEmpty();
    }

    [Fact]
    public void A_descriptor_of_the_wrong_type_throws()
    {
        var products = new TestSet("Products", typeof(Product), [new("Id", typeof(int)), new("Name", typeof(int))], []);

        var build = () => Build([products]);

        build.Should().Throw<InvalidOperationException>().WithMessage(
            "The descriptor of 'Name' of entity type Product has type Int32, but the EF Core model maps it as String.");
    }

    [Fact]
    public void KeyPredicate_joins_parts_with_AndAlso()
    {
        IReadOnlyList<(IPropertyDescriptor Property, object? Value)> key =
            [(new TestProperty("Id", typeof(int)), 1), (new TestProperty("Name", typeof(string)), "Tools")];

        var predicate = KeyPredicate.Of<Category>(key);

        predicate.Body.NodeType.Should().Be(ExpressionType.AndAlso);
        predicate.Compile()(new Category { Id = 1, Name = "Tools" }).Should().BeTrue();
        predicate.Compile()(new Category { Id = 1, Name = "Saws" }).Should().BeFalse();
        var empty = () => KeyPredicate.Of<Category>([]);
        empty.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Two_sets_with_one_name_throw()
    {
        var other = new TestSet("Products", typeof(Category), [], []);

        var build = () => Build([Products, other]);

        build.Should().Throw<InvalidOperationException>().WithMessage("Two entity sets are named 'Products'.");
    }

    [Fact]
    public void A_set_for_an_unmapped_type_throws()
    {
        var things = new TestSet("Things", typeof(Thing), [], []);

        var build = () => Build([things]);

        build.Should().Throw<InvalidOperationException>().WithMessage(
            "Entity set 'Things' is for Thing, which the EF Core model does not map as an entity type.");
    }

    [Theory]
    [InlineData("Id", true)]
    [InlineData("Plain", false)]
    [InlineData("Defaulted", false)]
    [InlineData("Stamped", false)]
    [InlineData("Revision", true)]
    [InlineData("Total", true)]
    public void Set_by_server_is_what_the_database_always_sets_on_insert(string property, bool setByServer)
    {
        // A generated key, a property generated on insert and update, and a computed column are always set by the
        // database; a non-key database default and a property generated only on update take an insert's value.
        GaugeProperty(property).IsSetByServer.Should().Be(setByServer);
    }

    [Theory]
    [InlineData("Id", false, false, false)]
    [InlineData("Plain", true, true, true)]
    [InlineData("Defaulted", true, false, false)]
    [InlineData("Stamped", true, false, false)]
    [InlineData("Revision", false, false, false)]
    [InlineData("Total", false, false, false)]
    [InlineData("Version", false, false, false)]
    [InlineData("Frozen", false, false, false)]
    [InlineData("Pinned", false, false, false)]
    [InlineData("Code", true, true, false)]
    public void Insert_and_update_take_what_the_write_rules_allow(string property, bool canInsert, bool canUpdate, bool canReplace)
    {
        var exposed = GaugeProperty(property);

        exposed.CanInsert.Should().Be(canInsert);
        exposed.CanUpdate.Should().Be(canUpdate);
        exposed.CanReplace.Should().Be(canReplace);
    }

    [Theory]
    [InlineData("Id", "it is part of the key")]
    [InlineData("Code", "it is part of the key")]
    [InlineData("Version", "it is a concurrency token")]
    [InlineData("Stamped", "its value is generated")]
    [InlineData("Plain", null)]
    public void Update_refusal_names_the_rule(string property, string? reason)
    {
        using var context = new GaugeContext();

        WriteRules.UpdateRefusal(context.Model.FindEntityType(typeof(Gauge))!.FindProperty(property)!).Should().Be(reason);
    }

    [Theory]
    [InlineData("Id", false)]
    [InlineData("Plain", true)]
    [InlineData("Defaulted", false)]
    [InlineData("Stamped", false)]
    [InlineData("Revision", false)]
    [InlineData("Total", false)]
    [InlineData("Version", false)]
    [InlineData("Frozen", true)]
    [InlineData("Pinned", false)]
    [InlineData("Code", false)]
    public void Is_replaced_names_the_replace_rule(string property, bool replaced)
    {
        // Only a property with no update refusal that the database does not set is replaced: an alternate key and a
        // computed column whose value generation was reset keep their database values. Whether the caller can write
        // the property (Frozen) is the exposure's concern, not the rule's.
        using var context = new GaugeContext();

        WriteRules.IsReplaced(context.Model.FindEntityType(typeof(Gauge))!.FindProperty(property)!).Should().Be(replaced);
    }

    private static ExposedProperty<TestProperty> GaugeProperty(string property)
    {
        var gauges = new TestSet(
            "Gauges",
            typeof(Gauge),
            [
                new("Id", typeof(int)), new("Plain", typeof(int)), new("Defaulted", typeof(int)), new("Stamped", typeof(int)),
                new("Revision", typeof(int)), new("Total", typeof(int)), new("Version", typeof(int)),
                new("Frozen", typeof(int), CanWrite: false), new("Pinned", typeof(int)), new("Code", typeof(int)),
            ],
            []);
        using var context = new GaugeContext();

        var exposed = ExposedModelBuilder.Build(context.Model, [gauges], new TestRules([], []), null);

        return exposed.Find(typeof(Gauge))!.Properties.Single(p => p.Property.Name == property);
    }

    private static ExposedModel<TestProperty, TestNavigation> Build(
        IReadOnlyList<TestSet> sets,
        TestRules? rules = null,
        Func<Type, string, Type, bool, bool>? canNavigate = null,
        ApiModel? configured = null)
    {
        using var context = new ExposureContext();
        return ExposedModelBuilder.Build(context.Model, sets, rules ?? new TestRules([typeof(decimal)], []), canNavigate, configured);
    }

    public class Category
    {
        public int Id { get; set; }

        public string Name { get; set; } = string.Empty;

        public Address Address { get; set; } = new();

        public List<Product> Products { get; set; } = [];
    }

    public class Address
    {
        public string Street { get; set; } = string.Empty;
    }

    public class Product
    {
        public int Id { get; set; }

        public string Name { get; set; } = string.Empty;

        public decimal Price { get; set; }

        public int CategoryId { get; set; }

        public Category Category { get; set; } = null!;
    }

    public class Tag
    {
        public int Id { get; set; }

        public string Name { get; set; } = string.Empty;
    }

    public class Animal
    {
        public int Id { get; set; }
    }

    public class Dog : Animal
    {
    }

    public class Keeper
    {
        public int Id { get; set; }

        public List<Puppy> Puppies { get; set; } = [];
    }

    public class Pet
    {
        public int Id { get; set; }
    }

    public class Puppy : Pet
    {
        public int? KeeperId { get; set; }

        public Keeper? Keeper { get; set; }
    }

    public class Thing
    {
        public int Id { get; set; }
    }

    public class Gauge
    {
        public int Id { get; set; }

        public int Plain { get; set; }

        public int Defaulted { get; set; }

        public int Stamped { get; set; }

        public int Revision { get; set; }

        public int Total { get; set; }

        public int Version { get; set; }

        public int Frozen { get; set; }

        public int Pinned { get; set; }

        public int Code { get; set; }
    }

    // Model only: no query reaches the database, so the provider does not matter.
    private sealed class GaugeContext() : DbContext(new DbContextOptionsBuilder<GaugeContext>().UseSqlite("DataSource=:memory:").Options)
    {
        public DbSet<Gauge> Gauges => Set<Gauge>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Gauge>(gauge =>
            {
                gauge.Property(g => g.Defaulted).HasDefaultValue(3);
                gauge.Property(g => g.Stamped).ValueGeneratedOnUpdate();
                gauge.Property(g => g.Revision).ValueGeneratedOnAddOrUpdate();
                gauge.Property(g => g.Total).HasComputedColumnSql("Plain * 2");
                gauge.Property(g => g.Version).IsConcurrencyToken();
                gauge.Property(g => g.Pinned).HasComputedColumnSql("Plain + 1").ValueGeneratedNever();
                gauge.HasAlternateKey(g => g.Code);
            });
    }

    // Model only: no query reaches the database, so the provider does not matter.
    private sealed class HierarchyContext() : DbContext(new DbContextOptionsBuilder<HierarchyContext>().UseSqlite("DataSource=:memory:").Options)
    {
        public DbSet<Animal> Animals => Set<Animal>();

        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<Dog>();
    }

    // Model only: no query reaches the database, so the provider does not matter.
    private sealed class KennelContext() : DbContext(new DbContextOptionsBuilder<KennelContext>().UseSqlite("DataSource=:memory:").Options)
    {
        public DbSet<Keeper> Keepers => Set<Keeper>();

        public DbSet<Pet> Pets => Set<Pet>();

        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<Puppy>();
    }

    // Model only: no query reaches the database, so the provider does not matter.
    private sealed class ExposureContext() : DbContext(new DbContextOptionsBuilder<ExposureContext>().UseSqlite("DataSource=:memory:").Options)
    {
        public DbSet<Category> Categories => Set<Category>();

        public DbSet<Product> Products => Set<Product>();

        public DbSet<Tag> Tags => Set<Tag>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Category>().OwnsOne(c => c.Address);
            modelBuilder.Entity<Product>().Property<DateTime>("Created");
        }
    }
}
