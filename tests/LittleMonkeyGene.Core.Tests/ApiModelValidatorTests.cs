using System.ComponentModel.DataAnnotations.Schema;
using System.Linq.Expressions;
using LittleMonkeyGene.Core.Tests.Shop;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene.Core.Tests;

public sealed class ApiModelValidatorTests : IDisposable
{
    private readonly ShopDb _db = ShopDb.CreateSeeded();

    public void Dispose() => _db.Dispose();

    [Fact]
    public void Valid_model_passes()
        => Validate(Shop(p => p.ScopedFilter<ActiveOnlyFilter>().BaseFilter<ITenantOwned, TenantFilter>()));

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
        using var context = new BlogContext(new DbContextOptionsBuilder<BlogContext>().UseSqlite("DataSource=:memory:").Options);
        var model = new ApiModelBuilder()
            .Entity<Post>("Posts", _ => { })
            .Entity<Tag>("Tags", t => t.ScopedFilter<TagsViaPosts>())
            .Collection<Post, Tag>("Tags", p => p.Tags)
            .Build();
        ApiModelValidator.Validate(model, context.Model);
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
