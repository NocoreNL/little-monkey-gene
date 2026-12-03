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
        ScopeDefinition.Everywhere.Applies(Root).Should().BeTrue();
        ScopeDefinition.Everywhere.Applies(ViaCategory).Should().BeTrue();
    }

    [Fact]
    public void Inclusion_applies_only_where_listed()
    {
        var s = new FilterScope<Product>().AtRoot().Via<Category>(c => c.Products).Build();
        s.Applies(Root).Should().BeTrue();
        s.Applies(ViaCategory).Should().BeTrue();
        s.Applies(ViaOther).Should().BeFalse();
    }

    [Fact]
    public void Exclusion_applies_everywhere_else()
    {
        var s = new FilterScope<Product>().Except<Category>(c => c.Products).Build();
        s.Applies(Root).Should().BeTrue();
        s.Applies(ViaCategory).Should().BeFalse();
        s.Applies(ViaOther).Should().BeTrue();
    }

    [Fact]
    public void ExceptRoot_excludes_only_root()
    {
        var s = new FilterScope<Product>().ExceptRoot().Build();
        s.Applies(Root).Should().BeFalse();
        s.Applies(ViaCategory).Should().BeTrue();
    }

    [Fact]
    public void Reference_navigation_is_accepted()
    {
        var s = new FilterScope<Category>().Via<Product>(p => p.Category).Build();
        s.Applies([new(typeof(Product), "Category")]).Should().BeTrue();
    }

    [Fact]
    public void Only_the_last_hop_decides()
    {
        var s = new FilterScope<Product>().Via<Category>(c => c.Products).Build();
        s.Applies([new(typeof(Product), "Category"), new(typeof(Category), "Products")]).Should().BeTrue();
    }

    [Fact]
    public void Listed_parent_matches_derived_parent()
    {
        var s = new FilterScope<Product>().Via<Category>(c => c.Products).Build();
        s.Applies([new(typeof(SpecialCategory), "Products")]).Should().BeTrue();
    }

    [Fact]
    public void Empty_scope_throws()
    {
        var build = () => new FilterScope<Product>().Build();

        build.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Mixed_scope_throws()
    {
        var build = () => new FilterScope<Product>().AtRoot().Except<Category>(c => c.Products).Build();

        build.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Non_member_lambda_throws()
    {
        var build = () => new FilterScope<Product>().Via<Category>(c => c.Products.Where(p => p.Price > 1)).Build();

        build.Should().Throw<InvalidOperationException>().WithMessage($"*{nameof(Product)}*");
    }

    [Fact]
    public void For_reads_an_explicitly_implemented_Scope()
        => ScopeDefinition.For<ExplicitScopeFilter, Product>().Applies(Root).Should().BeTrue();

    [Fact]
    public void Other_collection_shapes_are_accepted()
    {
        var s = new FilterScope<Product>()
            .Via<Shelf>(x => x.AsCollection)
            .Via<Shelf>(x => x.AsReadOnly)
            .Build();
        s.Applies([new(typeof(Shelf), "AsCollection")]).Should().BeTrue();
        s.Applies([new(typeof(Shelf), "AsReadOnly")]).Should().BeTrue();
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
