using static LittleMonkeyGene.Generators.Tests.GeneratorHarness;

namespace LittleMonkeyGene.Generators.Tests;

public class AnalyzerTests
{
    private const string Filter = "public Expression<Func<Product, bool>> Filter(ReadContext context) => p => true;";
    private const string AsyncFilter = "public ValueTask<Expression<Func<Product, bool>>> FilterAsync(ReadContext context) => new(p => true);";
    private const string Before = "public ValueTask<HookResult> BeforeInsert(Product item, WriteContext<Product> context) => HookResult.Continue;";

    [Fact]
    public async Task Clean_shop_has_no_diagnostics()
        => Assert.Empty(await Analyze(Model));

    [Fact]
    public async Task LMG001_hook_for_a_type_that_is_not_an_entity()
        => Assert.Equal(
            ["LMG001:Stray"],
            await Analyze(Model, "namespace Shop { public class Other { } public class Stray : IFilter<Other> { public Expression<Func<Other, bool>> Filter(ReadContext context) => o => true; } }"));

    [Fact]
    public async Task LMG001_not_reported_for_base_interface()
        => Assert.DoesNotContain(await Analyze(Model), d => d.StartsWith("LMG001", StringComparison.Ordinal));

    [Fact]
    public async Task LMG001_not_reported_without_a_marked_context()
        => Assert.Empty(await Analyze(
            Model.Replace("[ApiContext]", string.Empty),
            "namespace Shop { public class Other { } public class Stray : IFilter<Other> { public Expression<Func<Other, bool>> Filter(ReadContext context) => o => true; } }"));

    [Fact]
    public async Task LMG002_scope_lambda_is_not_a_property_access()
        => Assert.Equal(
            ["LMG002:c => c.Products.FindAll(p => p.Price > 1)"],
            await Analyze(Model, Scoped("scope.Via<Category>(c => c.Products.FindAll(p => p.Price > 1));")));

    [Fact]
    public async Task LMG002_not_reported_for_simple_member()
        => Assert.Empty(await Analyze(Model, Scoped("scope.AtRoot().Via<Category>(c => c.Products);")));

    [Fact]
    public async Task LMG003_scoped_without_a_filter()
        => Assert.Equal(
            ["LMG003:NoFilter"],
            await Analyze(Model, "namespace Shop { public class NoFilter : IBeforeInsert<Product>, IScoped<Product> { public static void Scope(FilterScope<Product> scope) => scope.AtRoot(); " + Before + " } }"));

    [Fact]
    public async Task LMG003_empty_scope()
        => Assert.Equal(["LMG003:S"], await Analyze(Model, Scoped(string.Empty)));

    [Fact]
    public async Task LMG004_mixed_scope()
        => Assert.Equal(
            ["LMG004:Scope"],
            await Analyze(Model, Scoped("scope.AtRoot().Except<Category>(c => c.Products);")));

    [Theory]
    [InlineData("public abstract class Bad : IFilter<Product> { " + Filter + " }")]
    [InlineData("public class Bad<T> : IFilter<Product> { " + Filter + " }")]
    [InlineData("public struct Bad : IFilter<Product> { " + Filter + " }")]
    public async Task LMG005_hook_type_cannot_be_registered(string declaration)
        => Assert.Equal(["LMG005:Bad"], await Analyze(Model, "namespace Shop { " + declaration + " }"));

    [Fact]
    public async Task LMG006_sync_and_async_filter_for_the_same_entity()
        => Assert.Equal(
            ["LMG006:Twice"],
            await Analyze(Model, "namespace Shop { public class Twice : IFilter<Product>, IAsyncFilter<Product> { " + Filter + AsyncFilter + " } }"));

    [Fact]
    public async Task LMG007_hook_takes_a_database_context()
        => Assert.Equal(
            ["LMG007:ShopContext db"],
            await Analyze(Model, "namespace Shop { public class Db : IFilter<Product> { public Db(ShopContext db, ICurrentTenant tenant) { } " + Filter + " } }"));

    [Fact]
    public async Task LMG007_reported_for_primary_constructors()
        => Assert.Equal(
            ["LMG007:DbContext db"],
            await Analyze(Model, "namespace Shop { public class Db(DbContext db) : IFilter<Product> { " + Filter + " } }"));

    [Fact]
    public async Task LMG007_not_reported_for_other_services()
        => Assert.Empty(await Analyze(Model, "namespace Shop { public class Ok : IFilter<Product> { public Ok(ICurrentTenant tenant) { } " + Filter + " } }"));

    [Theory]
    [InlineData("OnFilterProducts")]
    [InlineData("CanInsertProducts")]
    [InlineData("CanUpdateProducts")]
    [InlineData("CanDeleteProducts")]
    [InlineData("OnInsertingProduct")]
    [InlineData("OnInsertedProduct")]
    [InlineData("OnUpdatingProduct")]
    [InlineData("OnUpdatedProduct")]
    [InlineData("OnDeletingProduct")]
    [InlineData("OnDeletedProduct")]
    public async Task LMG008_restier_style_name_on_marked_context(string name)
        => Assert.Equal(
            [$"LMG008:{name}"],
            await Analyze(Model.Replace("public DbSet<Category> Categories", "protected void " + name + "() { } public DbSet<Category> Categories")));

    [Fact]
    public async Task LMG008_not_reported_outside_marked_context()
        => Assert.Empty(await Analyze(Model, "namespace Shop { public class Elsewhere { protected void OnFilterProducts() { } public void OnFiltering() { } } }"));

    [Fact]
    public async Task LMG008_not_reported_for_other_names()
        => Assert.Empty(await Analyze(Model.Replace("public DbSet<Category> Categories", "protected void OnFiltering() { } protected void Configure() { } public DbSet<Category> Categories")));

    [Fact]
    public async Task LMG009_step_on_a_base_type()
        => Assert.Equal(
            ["LMG009:Audit"],
            await Analyze(Model, "namespace Shop { public class Audit : IBeforeInsert<ITenantOwned> { public ValueTask<HookResult> BeforeInsert(ITenantOwned item, WriteContext<ITenantOwned> context) => HookResult.Continue; } }"));

    [Fact]
    public async Task LMG009_step_on_a_base_entity_that_has_derived_sets()
        => Assert.Equal(
            ["LMG009:Guard"],
            await Analyze(Zoo, "namespace Zoo { public class Guard : IAuthorize<Animal> { public ValueTask<HookResult> Authorize(AuthorizeContext context) => HookResult.Continue; } }"));

    [Fact]
    public async Task Record_hook_is_analyzed_like_a_class()
        => Assert.Empty(await Analyze(Model, "namespace Shop { public sealed record R(ICurrentTenant Tenant) : IFilter<Product> { " + Filter + " } }"));

    [Fact]
    public async Task LMG010_private_nested_hook_cannot_be_wired()
        => Assert.Equal(
            ["LMG010:Hidden"],
            await Analyze(Model, "namespace Shop { public class Outer { private class Hidden : IFilter<Product> { " + Filter + " } } }"));

    [Fact]
    public async Task LMG010_file_local_hook_cannot_be_wired()
        => Assert.Equal(
            ["LMG010:FileHook"],
            await Analyze(Model, "namespace Shop { file class FileHook : IFilter<Product> { " + Filter + " } }"));

    [Fact]
    public async Task LMG010_not_reported_for_internal_or_public_nested_hooks()
        => Assert.Empty(await Analyze(Model, "namespace Shop { internal class Outer { public class Nested : IFilter<Product> { " + Filter + " } } }"));

    [Fact]
    public async Task LMG011_generic_marked_context()
        => Assert.Equal(
            ["LMG011:Db"],
            await Analyze("namespace Shop { public class Thing { public int Id { get; set; } } [ApiContext] public class Db<T> : DbContext { public DbSet<Thing> Things => Set<Thing>(); } }"));

    private static string Scoped(string body)
        => "namespace Shop { public class S : IFilter<Product>, IScoped<Product> { public static void Scope(FilterScope<Product> scope) { " + body + " } " + Filter + " } }";
}
