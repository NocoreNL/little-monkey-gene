using System.ComponentModel.DataAnnotations.Schema;
using System.Linq.Expressions;
using LittleMonkeyGene.Core.Tests.Shop;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene.Core.Tests;

public sealed class ApiModelValidatorTests : IDisposable
{
    // The event id of Log.ReferencedHookUnused in the core, which is internal to it.
    private const int ReferencedHookUnusedEventId = 6;

    // The event id of Log.ReferencedCallerContextUnused in the core.
    private const int ReferencedCallerContextUnusedEventId = 8;

    private readonly ShopDb _db = ShopDb.CreateSeeded();

    public void Dispose() => _db.Dispose();

    [Fact]
    public void Valid_model_passes()
        => Validate(Shop(p => p.ScopedFilter<ActiveOnlyFilter>().BaseFilter<ITenantOwned, TenantFilter>()));

    [Fact]
    public void Unused_referenced_hook_is_logged_once()
    {
        var model = new ApiModelBuilder()
            .Entity<Category>("Categories", _ => { })
            .UnusedReferencedHook("Hooks.SupplierFilter", "Hooks", "ShopContext")
            .Build();
        using var logs = new RecordingLoggerProvider();
        var logger = logs.CreateLogger("Startup");
        using var context = _db.NewContext();

        // Without a logger nothing is claimed, so the adapters that pass one still log; a second adapter logs nothing again.
        ApiModelValidator.Validate(model, context.Model, logger: null);
        ApiModelValidator.Validate(model, context.Model, logger);
        ApiModelValidator.Validate(model, context.Model, logger);

        var entry = logs.Entries.Should().ContainSingle(e => e.EventId.Id == ReferencedHookUnusedEventId).Subject;
        entry.Level.Should().Be(LogLevel.Information);
        entry.Message.Should().Be("Hook Hooks.SupplierFilter from Hooks matches no entity of ShopContext; it is not used.");
    }

    [Fact]
    public void An_unused_referenced_caller_context_is_logged_once()
    {
        var model = new ApiModelBuilder()
            .Entity<Category>("Categories", _ => { })
            .UnusedReferencedCallerContext("Hooks.TenantContext", "Hooks", "ZooContext")
            .Build();
        using var logs = new RecordingLoggerProvider();
        var logger = logs.CreateLogger("Startup");
        using var context = _db.NewContext();

        ApiModelValidator.Validate(model, context.Model, logger);
        ApiModelValidator.Validate(model, context.Model, logger);

        var entry = logs.Entries.Should().ContainSingle(e => e.EventId.Id == ReferencedCallerContextUnusedEventId).Subject;
        entry.Level.Should().Be(LogLevel.Information);
        entry.Message.Should().Be("Caller context class Hooks.TenantContext from Hooks is for other contexts than ZooContext; it is not used.");
        logs.Entries.Should().NotContain(e => e.EventId.Id == ReferencedHookUnusedEventId);
    }

    [Fact]
    public void A_listed_class_with_both_roles_is_logged_for_each()
    {
        var model = new ApiModelBuilder()
            .Entity<Category>("Categories", _ => { })
            .UnusedReferencedHook("Hooks.Both", "Hooks", "ZooContext")
            .UnusedReferencedCallerContext("Hooks.Both", "Hooks", "ZooContext")
            .Build();
        using var logs = new RecordingLoggerProvider();
        using var context = _db.NewContext();

        ApiModelValidator.Validate(model, context.Model, logs.CreateLogger("Startup"));

        logs.Entries.Where(e => e.EventId.Id is ReferencedHookUnusedEventId or ReferencedCallerContextUnusedEventId).Select(e => e.Message).Should().Equal(
            "Hook Hooks.Both from Hooks matches no entity of ZooContext; it is not used.",
            "Caller context class Hooks.Both from Hooks is for other contexts than ZooContext; it is not used.");
    }

    [Fact]
    public void Hand_built_model_logs_no_unused_hook()
    {
        var model = Shop(p => p.ScopedFilter<ActiveOnlyFilter>());
        using var logs = new RecordingLoggerProvider();
        using var context = _db.NewContext();

        ApiModelValidator.Validate(model, context.Model, logs.CreateLogger("Startup"));

        logs.Entries.Should().NotContain(e => e.EventId.Id == ReferencedHookUnusedEventId);
    }

    [Fact]
    public void Entity_missing_from_ef_model_is_reported()
    {
        var model = new ApiModelBuilder().Entity<Unmapped>("Unmapped", _ => { }).Build();
        var error = Errors(model).Should().ContainSingle().Subject;
        error.Should().Contain(nameof(Unmapped));
    }

    [Fact]
    public void Unknown_navigation_is_reported()
    {
        var model = new ApiModelBuilder()
            .Entity<Category>("Categories", _ => { })
            .Entity<Product>("Products", _ => { })
            .Collection<Category, Product>("Items", c => c.Products)
            .Build();
        var error = Errors(model).Should().ContainSingle().Subject;
        error.Should().Contain("Category.Items");
    }

    [Fact]
    public void Navigation_with_wrong_target_is_reported()
    {
        var model = new ApiModelBuilder()
            .Entity<Category>("Categories", _ => { })
            .Entity<Product>("Products", _ => { })
            .Reference<Product, Product>("Category", p => p)
            .Build();
        var error = Errors(model).Should().ContainSingle().Subject;
        error.Should().Contain("Product.Category");
    }

    [Fact]
    public void Scope_on_non_navigation_is_reported()
    {
        // Model only: no query reaches the database, so the provider does not matter.
        using var context = new FeaturedContext(new DbContextOptionsBuilder<FeaturedContext>().UseSqlite("DataSource=:memory:").Options);
        var model = new ApiModelBuilder()
            .Entity<FeaturedCategory>("Categories", _ => { })
            .Entity<FeaturedProduct>("Products", p => p.ScopedFilter<FeaturedOnly>())
            .Build();
        var validate = () => ApiModelValidator.Validate(model, context.Model);

        var error = validate.Should().Throw<ApiModelValidationException>().Which.Errors.Should().ContainSingle().Subject;
        error.Should().Contain("FeaturedCategory.Featured");
        error.Should().Contain(nameof(FeaturedOnly));
    }

    [Fact]
    public void Many_to_many_navigation_passes()
    {
        // Model only: no query reaches the database, so the provider does not matter.
        using var context = new BlogContext(new DbContextOptionsBuilder<BlogContext>().UseSqlite("DataSource=:memory:").Options);
        var model = new ApiModelBuilder()
            .Entity<Post>("Posts", _ => { })
            .Entity<Tag>("Tags", t => t.ScopedFilter<TagsViaPosts>())
            .Collection<Post, Tag>("Tags", p => p.Tags)
            .Build();
        ApiModelValidator.Validate(model, context.Model);
    }

    [Fact]
    public void Base_scope_hop_missing_on_an_entity_fails_validation()
    {
        // Order.Customer reaches customers but no address: on Addresses the hop could never match.
        using var sales = Sales.SalesDb.CreateSeeded();
        using var context = sales.NewContext();
        ApiModelValidator.Validate(TenantViaOrderModel(onAddresses: false), context.Model);

        var model = TenantViaOrderModel(onAddresses: true);
        var validate = () => ApiModelValidator.Validate(model, context.Model);

        var error = validate.Should().Throw<ApiModelValidationException>().Which.Errors.Should().ContainSingle().Subject;
        error.Should().Contain(nameof(TenantViaOrder));
        error.Should().Contain("Order.Customer");
        error.Should().Contain(nameof(Sales.Address));
    }

    [Fact]
    public void All_errors_are_collected()
    {
        var model = new ApiModelBuilder()
            .Entity<Unmapped>("Unmapped", _ => { })
            .Entity<Category>("Categories", _ => { })
            .Entity<Product>("Products", _ => { })
            .Collection<Category, Product>("Items", c => c.Products)
            .Build();
        Errors(model).Should().HaveCount(2);
    }

    [Fact]
    public void Cascade_onto_a_type_with_delete_hooks_is_reported()
    {
        var model = new ApiModelBuilder()
            .Entity<Parent>("Parents", _ => { })
            .Entity<Child>("Children", c => c.BeforeDelete<ChildHooks>())
            .Build();
        var error = CascadeErrors(model, DeleteBehavior.Cascade).Should().ContainSingle().Subject;
        error.Should().Be("Deleting a Parent cascades to Child (relationship Parent.Children) in the database without running the delete hooks of Child (ChildHooks). Use DeleteBehavior.Restrict or NoAction, or move the hook.");
    }

    [Fact]
    public void Cascade_chain_onto_a_type_with_delete_hooks_is_reported()
    {
        var model = new ApiModelBuilder()
            .Entity<Parent>("Parents", _ => { })
            .Entity<Child>("Children", _ => { })
            .Entity<Grandchild>("Grandchildren", g => g.BeforeDelete<GrandchildHooks>())
            .Build();
        var error = CascadeErrors(model, DeleteBehavior.Cascade).Should().ContainSingle().Subject;
        error.Should().Contain("Grandchild").And.Contain("GrandchildHooks");
    }

    [Fact]
    public void SetNull_onto_a_type_with_update_hooks_is_reported()
    {
        var model = new ApiModelBuilder()
            .Entity<Parent>("Parents", _ => { })
            .Entity<Child>("Children", c => c.BeforeUpdate<ChildHooks>())
            .Build();
        var error = CascadeErrors(model, DeleteBehavior.SetNull).Should().ContainSingle().Subject;
        error.Should().Contain("sets the foreign key of Child").And.Contain("update hooks of Child (ChildHooks)");
    }

    [Theory]
    [InlineData(DeleteBehavior.ClientCascade)]
    [InlineData(DeleteBehavior.ClientSetNull)]
    public void Client_behaviours_with_hooks_pass(DeleteBehavior behavior)
    {
        var model = new ApiModelBuilder()
            .Entity<Parent>("Parents", _ => { })
            .Entity<Child>("Children", c => c.BeforeDelete<ChildHooks>().BeforeUpdate<ChildHooks>())
            .Build();
        CascadeErrors(model, behavior).Should().BeEmpty();
    }

    [Fact]
    public void Cascade_onto_a_derived_type_with_delete_hooks_is_reported()
    {
        // Model only: no query reaches the database, so the provider does not matter.
        using var context = new ZooContext(new DbContextOptionsBuilder<ZooContext>().UseSqlite("DataSource=:memory:").Options);
        var model = new ApiModelBuilder()
            .Entity<Owner>("Owners", _ => { })
            .Entity<Animal>("Animals", _ => { })
            .Entity<Dog>("Dogs", d => d.BeforeDelete<DogHooks>())
            .Build();
        var validate = () => ApiModelValidator.Validate(model, context.Model);

        validate.Should().Throw<ApiModelValidationException>().Which.Errors.Should().ContainSingle().Which.Should().Be(
            "Deleting a Owner cascades to Dog (relationship Owner.Animals) in the database without running the delete hooks of Dog (DogHooks). Use DeleteBehavior.Restrict or NoAction, or move the hook.");
    }

    [Fact]
    public void Cascade_onto_a_type_without_hooks_passes()
    {
        var model = new ApiModelBuilder()
            .Entity<Parent>("Parents", _ => { })
            .Entity<Child>("Children", _ => { })
            .Build();
        CascadeErrors(model, DeleteBehavior.Cascade).Should().BeEmpty();
    }

    [Fact]
    public void Restrict_with_delete_hooks_passes()
    {
        var model = new ApiModelBuilder()
            .Entity<Parent>("Parents", _ => { })
            .Entity<Child>("Children", c => c.BeforeDelete<ChildHooks>().BeforeUpdate<ChildHooks>())
            .Build();
        CascadeErrors(model, DeleteBehavior.Restrict).Should().BeEmpty();
    }

    [Fact]
    public void Cascade_cycle_terminates()
    {
        // Model only: no query reaches the database, so the provider does not matter.
        using var context = new CycleContext(new DbContextOptionsBuilder<CycleContext>().UseSqlite("DataSource=:memory:").Options);
        var model = new ApiModelBuilder()
            .Entity<Ping>("Pings", p => p.BeforeDelete<PingHooks>())
            .Entity<Pong>("Pongs", _ => { })
            .Build();
        var validate = () => ApiModelValidator.Validate(model, context.Model);

        validate.Should().Throw<ApiModelValidationException>().Which.Errors.Should().ContainSingle().Which.Should().Contain("Ping");
    }

    private static IReadOnlyList<string> CascadeErrors(ApiModel model, DeleteBehavior behavior)
    {
        // Model only: no query reaches the database, so the provider does not matter.
        var options = new DbContextOptionsBuilder<CascadeContext>()
            .UseSqlite("DataSource=:memory:")
            .ReplaceService<IModelCacheKeyFactory, CascadeModelCacheKeyFactory>()
            .Options;
        using var context = new CascadeContext(options, behavior);
        var validate = () => ApiModelValidator.Validate(model, context.Model);
        try
        {
            validate();
            return [];
        }
        catch (ApiModelValidationException exception)
        {
            return exception.Errors;
        }
    }

    private static ApiModel TenantViaOrderModel(bool onAddresses)
        => new ApiModelBuilder()
            .Entity<Sales.Customer>("Customers", c => c.ScopedBaseFilter<Sales.ITenantOwned, TenantViaOrder>())
            .Entity<Sales.Address>("Addresses", a =>
            {
                if (onAddresses)
                {
                    a.ScopedBaseFilter<Sales.ITenantOwned, TenantViaOrder>();
                }
            })
            .Entity<Sales.Order>("Orders", _ => { })
            .Reference<Sales.Order, Sales.Customer>("Customer", o => o.Customer!)
            .Reference<Sales.Customer, Sales.Address>("Address", c => c.Address!)
            .Build();

    private static ApiModel Shop(Action<EntityBuilder<Product>> product)
        => new ApiModelBuilder()
            .Entity<Category>("Categories", _ => { })
            .Entity<Product>("Products", product)
            .Collection<Category, Product>("Products", c => c.Products)
            .Reference<Product, Category>("Category", p => p.Category)
            .Build();

    private void Validate(ApiModel model)
    {
        using var context = _db.NewContext();
        ApiModelValidator.Validate(model, context.Model);
    }

    private IReadOnlyList<string> Errors(ApiModel model)
    {
        var validate = () => Validate(model);

        return validate.Should().Throw<ApiModelValidationException>().Which.Errors;
    }

    private sealed class Parent
    {
        public int Id { get; set; }

        public List<Child> Children { get; set; } = [];
    }

    private sealed class Child
    {
        public int Id { get; set; }

        public int? ParentId { get; set; }

        public List<Grandchild> Grandchildren { get; set; } = [];
    }

    private sealed class Grandchild
    {
        public int Id { get; set; }

        public int? ChildId { get; set; }
    }

    /// <summary>
    /// Keeps the model cache from sharing one model between contexts of different delete behaviours.
    /// </summary>
    private sealed class CascadeModelCacheKeyFactory : IModelCacheKeyFactory
    {
        public object Create(DbContext context, bool designTime) => (context.GetType(), ((CascadeContext)context).Behavior, designTime);
    }

    private sealed class CascadeContext(DbContextOptions<CascadeContext> options, DeleteBehavior behavior) : DbContext(options)
    {
        public DeleteBehavior Behavior => behavior;

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Parent>().HasMany(p => p.Children).WithOne().HasForeignKey(c => c.ParentId).OnDelete(behavior);
            modelBuilder.Entity<Child>().HasMany(c => c.Grandchildren).WithOne().HasForeignKey(g => g.ChildId).OnDelete(behavior);
        }
    }

    private sealed class ChildHooks : IBeforeDelete<Child>, IBeforeUpdate<Child>
    {
        public ValueTask<HookResult> BeforeDelete(Child item, WriteContext<Child> context) => HookResult.Continue;

        public ValueTask<HookResult> BeforeUpdate(Child item, WriteContext<Child> context) => HookResult.Continue;
    }

    private sealed class GrandchildHooks : IBeforeDelete<Grandchild>
    {
        public ValueTask<HookResult> BeforeDelete(Grandchild item, WriteContext<Grandchild> context) => HookResult.Continue;
    }

    private class Owner
    {
        public int Id { get; set; }

        public List<Animal> Animals { get; set; } = [];
    }

    private class Animal
    {
        public int Id { get; set; }

        public int OwnerId { get; set; }
    }

    private sealed class Dog : Animal
    {
        public bool Barks { get; set; }
    }

    private sealed class ZooContext(DbContextOptions<ZooContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Owner>().HasMany(o => o.Animals).WithOne().HasForeignKey(a => a.OwnerId).OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<Dog>();
        }
    }

    private sealed class DogHooks : IBeforeDelete<Dog>
    {
        public ValueTask<HookResult> BeforeDelete(Dog item, WriteContext<Dog> context) => HookResult.Continue;
    }

    private sealed class Ping
    {
        public int Id { get; set; }

        public int? PongId { get; set; }

        public Pong? Pong { get; set; }
    }

    private sealed class Pong
    {
        public int Id { get; set; }

        public int? PingId { get; set; }

        public Ping? Ping { get; set; }
    }

    private sealed class CycleContext(DbContextOptions<CycleContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Ping>().HasOne(p => p.Pong).WithMany().HasForeignKey(p => p.PongId).OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<Pong>().HasOne(p => p.Ping).WithMany().HasForeignKey(p => p.PingId).OnDelete(DeleteBehavior.Cascade);
        }
    }

    private sealed class PingHooks : IBeforeDelete<Ping>
    {
        public ValueTask<HookResult> BeforeDelete(Ping item, WriteContext<Ping> context) => HookResult.Continue;
    }

    private sealed class Unmapped
    {
        public int Id { get; set; }
    }

    private sealed class FeaturedCategory
    {
        public int Id { get; set; }

        public List<FeaturedProduct> Products { get; set; } = [];

        [NotMapped]
        public List<FeaturedProduct> Featured { get; set; } = [];
    }

    private sealed class FeaturedProduct
    {
        public int Id { get; set; }
    }

    private sealed class FeaturedContext(DbContextOptions<FeaturedContext> options) : DbContext(options)
    {
        public DbSet<FeaturedCategory> Categories => Set<FeaturedCategory>();

        public DbSet<FeaturedProduct> Products => Set<FeaturedProduct>();
    }

    private sealed class FeaturedOnly : IFilter<FeaturedProduct>, IScoped<FeaturedProduct>
    {
        public static void Scope(FilterScope<FeaturedProduct> scope) => scope.Via<FeaturedCategory>(c => c.Featured);

        public Expression<Func<FeaturedProduct, bool>> Filter(ReadContext context) => p => true;
    }

    private sealed class TenantViaOrder : IFilter<Sales.ITenantOwned>, IScoped<Sales.ITenantOwned>
    {
        public static void Scope(FilterScope<Sales.ITenantOwned> scope) => scope.Via<Sales.Order>(o => o.Customer);

        public Expression<Func<Sales.ITenantOwned, bool>> Filter(ReadContext context) => e => true;
    }

    private sealed class Post
    {
        public int Id { get; set; }

        public List<Tag> Tags { get; set; } = [];
    }

    private sealed class Tag
    {
        public int Id { get; set; }

        public List<Post> Posts { get; set; } = [];
    }

    private sealed class BlogContext(DbContextOptions<BlogContext> options) : DbContext(options)
    {
        public DbSet<Post> Posts => Set<Post>();

        public DbSet<Tag> Tags => Set<Tag>();
    }

    private sealed class TagsViaPosts : IFilter<Tag>, IScoped<Tag>
    {
        public static void Scope(FilterScope<Tag> scope) => scope.Via<Post>(p => p.Tags);

        public Expression<Func<Tag, bool>> Filter(ReadContext context) => t => true;
    }
}
