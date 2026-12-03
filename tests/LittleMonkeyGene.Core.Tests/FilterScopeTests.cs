using System.Linq.Expressions;
using LittleMonkeyGene.Core.Tests.Shop;

namespace LittleMonkeyGene.Core.Tests;

public class FilterScopeTests
{
    private static readonly NavigationHop[] Root = [];
    private static readonly NavigationHop[] ViaCategory = [new(typeof(Category), "Products")];
    private static readonly NavigationHop[] ViaOther = [new(typeof(Product), "Related")];

    [Fact]
    public void Everywhere_applies_at_any_place()
    {
        Assert.True(ScopeDefinition.Everywhere.Applies(Root));
        Assert.True(ScopeDefinition.Everywhere.Applies(ViaCategory));
    }

    [Fact]
    public void Inclusion_applies_only_where_listed()
    {
        var s = new FilterScope<Product>().AtRoot().Via<Category>(c => c.Products).Build();
        Assert.True(s.Applies(Root));
        Assert.True(s.Applies(ViaCategory));
        Assert.False(s.Applies(ViaOther));
    }

    [Fact]
    public void Exclusion_applies_everywhere_else()
    {
        var s = new FilterScope<Product>().Except<Category>(c => c.Products).Build();
        Assert.True(s.Applies(Root));
        Assert.False(s.Applies(ViaCategory));
        Assert.True(s.Applies(ViaOther));
    }

    [Fact]
    public void ExceptRoot_excludes_only_root()
    {
        var s = new FilterScope<Product>().ExceptRoot().Build();
        Assert.False(s.Applies(Root));
        Assert.True(s.Applies(ViaCategory));
    }

    [Fact]
    public void Reference_navigation_is_accepted()
    {
        var s = new FilterScope<Category>().Via<Product>(p => p.Category).Build();
        Assert.True(s.Applies([new(typeof(Product), "Category")]));
    }

    [Fact]
    public void Only_the_last_hop_decides()
    {
        var s = new FilterScope<Product>().Via<Category>(c => c.Products).Build();
        Assert.True(s.Applies([new(typeof(Product), "Category"), new(typeof(Category), "Products")]));
    }

    [Fact]
    public void Listed_parent_matches_derived_parent()
    {
        var s = new FilterScope<Product>().Via<Category>(c => c.Products).Build();
        Assert.True(s.Applies([new(typeof(SpecialCategory), "Products")]));
    }

    [Fact]
    public void Empty_scope_throws()
        => Assert.Throws<InvalidOperationException>(() => new FilterScope<Product>().Build());

    [Fact]
    public void Mixed_scope_throws()
        => Assert.Throws<InvalidOperationException>(() =>
            new FilterScope<Product>().AtRoot().Except<Category>(c => c.Products).Build());

    [Fact]
    public void Non_member_lambda_throws()
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            new FilterScope<Product>().Via<Category>(c => c.Products.Where(p => p.Price > 1)).Build());
        Assert.Contains(nameof(Product), ex.Message);
    }

    [Fact]
    public void For_reads_an_explicitly_implemented_Scope()
        => Assert.True(ScopeDefinition.For<ExplicitScopeFilter, Product>().Applies(Root));

    [Fact]
    public void Other_collection_shapes_are_accepted()
    {
        var s = new FilterScope<Product>()
            .Via<Shelf>(x => x.AsCollection)
            .Via<Shelf>(x => x.AsReadOnly)
            .Build();
        Assert.True(s.Applies([new(typeof(Shelf), "AsCollection")]));
        Assert.True(s.Applies([new(typeof(Shelf), "AsReadOnly")]));
    }

    private sealed class SpecialCategory : Category;

    private sealed class Shelf
    {
        public ICollection<Product> AsCollection { get; set; } = [];

        public IReadOnlyCollection<Product> AsReadOnly { get; set; } = [];
    }

    private sealed class ExplicitScopeFilter : IFilter<Product>, IScoped<Product>
    {
        static void IScoped<Product>.Scope(FilterScope<Product> scope) => scope.AtRoot();

        public Expression<Func<Product, bool>> Filter(ReadContext context) => p => true;
    }
}
