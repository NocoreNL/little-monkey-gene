using Microsoft.CodeAnalysis;
using static LittleMonkeyGene.Generators.Tests.GeneratorHarness;

namespace LittleMonkeyGene.Generators.Tests;

public class AnalyzerTests
{
    private const string Filter = "public Expression<Func<Product, bool>> Filter(ReadContext context) => p => true;";
    private const string AsyncFilter = "public ValueTask<Expression<Func<Product, bool>>> FilterAsync(ReadContext context) => new(p => true);";
    private const string Before = "public ValueTask<HookResult> BeforeInsert(Product item, WriteContext<Product> context) => HookResult.Continue;";

    private const string Apply = "public ValueTask Apply(Tenant value, System.Threading.CancellationToken cancellationToken) => default;";
    private const string TenantType = "public sealed record Tenant(int Id);";
    private const string AccessorStub = "namespace Microsoft.AspNetCore.Http { public interface IHttpContextAccessor { } }";

    private const string Terminal = "api.For(user).Query<Product>().ToListAsync()";

    private const string CheapOperations = "namespace Shop { public sealed record CheapArgs(double Below); "
        + "public sealed class Cheap : IFunction<CheapArgs, System.Linq.IQueryable<Product>> { public System.Linq.IQueryable<Product> Invoke(CheapArgs args, FunctionContext context) => context.Query.Set<Product>(); } "
        + "public sealed class CountCheap : IFunction<CheapArgs, int> { public int Invoke(CheapArgs args, FunctionContext context) => 0; } }";

    private const string BaseContext = "public record Base(int Id); public sealed record Derived(int Id) : Base(Id); "
        + "public sealed class TenantContext : ICallerContext<Base> { public ValueTask Apply(Base value, System.Threading.CancellationToken cancellationToken) => default; }";

    private const string AnimalsOnly = "namespace Zoo { public class Animal { public int Id { get; set; } } public class Dog : Animal { } "
        + "[ApiContext] public class ZooContext : DbContext { public ZooContext(DbContextOptions<ZooContext> options) : base(options) { } public DbSet<Animal> Animals => Set<Animal>(); } }";

    private const string MammalBetween = "namespace Zoo { public class Animal { public int Id { get; set; } } public class Mammal : Animal { } public class Dog : Mammal { } "
        + "[ApiContext] public class ZooContext : DbContext { public ZooContext(DbContextOptions<ZooContext> options) : base(options) { } public DbSet<Animal> Animals => Set<Animal>(); public DbSet<Dog> Dogs => Set<Dog>(); } }";

    private const string DogsOnly = "namespace Zoo { public class Animal { public int Id { get; set; } } public class Dog : Animal { } "
        + "[ApiContext] public class ZooContext : DbContext { public ZooContext(DbContextOptions<ZooContext> options) : base(options) { } public DbSet<Dog> Dogs => Set<Dog>(); } }";

    private const string ConfigureHelpers = "namespace Shop { public static class Detached { public static DbSet<Product> Products => null!; } public class Box { public Category Value = null!; } }";

    // A context generated code cannot name (LMG019), exposing an entity no other context exposes.
    private const string PrivateThingContext = "namespace Shop { public class Thing { public int Id { get; set; } } "
        + "public class Outer { [ApiContext] private class Db : DbContext { public DbSet<Thing> Things => Set<Thing>(); } } }";

    // A third context beside SharedSupplier's two, with Product and without Animal.
    private const string StoreWithProducts = "[ApiContext] public class StoreContext : DbContext { public StoreContext(DbContextOptions<StoreContext> options) : base(options) { } public DbSet<Product> Products => Set<Product>(); }";

    // A database context no declaration names, for LMG041.
    private const string OtherContext = "public class OtherContext : DbContext { }";

    private const string ValidateProduct = "public ValueTask<HookResult> Validate(Product item, WriteContext<Product> context) => HookResult.Continue;";

    // A hook, a caller context class and an operation, each limited to OtherContext, in namespace Shop.
    private const string LimitedToOther = "public sealed class OtherCheck : IValidate<Product>, IForContext<OtherContext> { " + ValidateProduct + " } "
        + TenantType + " public sealed class OtherTenant : ICallerContext<Tenant>, IForContext<OtherContext> { " + Apply + " } "
        + "public sealed class OtherCount : IFunction<NoArgs, int>, IForContext<OtherContext> { public int Invoke(NoArgs args, FunctionContext context) => 0; }";

    private const string SetlessTypes = "namespace Shop { public class Supplier { public int Id { get; set; } } public class Tag { public int Id { get; set; } } }";

    [Fact]
    public async Task Clean_shop_has_no_diagnostics()
    {
        var diagnostics = await Analyze(Model);

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG001_hook_for_a_type_that_is_not_an_entity()
    {
        var diagnostics = await Analyze(Model, "namespace Shop { public class Other { } public class Stray : IFilter<Other> { public Expression<Func<Other, bool>> Filter(ReadContext context) => o => true; } }");

        diagnostics.Should().Equal(["LMG001:Stray"]);
    }

    [Fact]
    public async Task No_diagnostic_for_a_filter_on_a_type_derived_from_an_entity()
    {
        var diagnostics = await Analyze(AnimalsOnly, "namespace Zoo { public class DogFilter : IFilter<Dog> { public Expression<Func<Dog, bool>> Filter(ReadContext context) => d => true; } }");

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task No_diagnostic_for_an_async_filter_on_a_type_derived_from_an_entity()
    {
        var diagnostics = await Analyze(AnimalsOnly, "namespace Zoo { public class DogFilter : IAsyncFilter<Dog> { public ValueTask<Expression<Func<Dog, bool>>> FilterAsync(ReadContext context) => new(d => true); } }");

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG001_not_reported_for_base_interface()
    {
        var diagnostics = await Analyze(Model);

        diagnostics.Should().NotContain(d => d.StartsWith("LMG001", StringComparison.Ordinal));
    }

    [Fact]
    public async Task LMG001_not_reported_without_a_marked_context()
    {
        var diagnostics = await Analyze(
            Model.Replace("[ApiContext]", string.Empty),
            "namespace Shop { public class Other { } public class Stray : IFilter<Other> { public Expression<Func<Other, bool>> Filter(ReadContext context) => o => true; } }");

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG002_scope_lambda_is_not_a_property_access()
    {
        var diagnostics = await Analyze(Model, Scoped("scope.Via<Category>(c => c.Products.FindAll(p => p.Price > 1));"));

        diagnostics.Should().Equal(["LMG002:c => c.Products.FindAll(p => p.Price > 1)"]);
    }

    [Fact]
    public async Task LMG002_not_reported_for_simple_member()
    {
        var diagnostics = await Analyze(Model, Scoped("scope.AtRoot().Via<Category>(c => c.Products);"));

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG003_scoped_without_a_filter()
    {
        var diagnostics = await Analyze(Model, "namespace Shop { public class NoFilter : IBeforeInsert<Product>, IScoped<Product> { public static void Scope(FilterScope<Product> scope) => scope.AtRoot(); " + Before + " } }");

        diagnostics.Should().Equal(["LMG003:NoFilter"]);
    }

    [Fact]
    public async Task LMG003_scoped_class_that_is_no_hook_at_all()
    {
        // A class with a scope and no hook interface is checked too; it is no filter for anything.
        var diagnostics = await Analyze(Model, "namespace Shop { public class OnlyScope : IScoped<Product> { public static void Scope(FilterScope<Product> scope) => scope.AtRoot(); } }");

        diagnostics.Should().Equal(["LMG003:OnlyScope"]);
    }

    [Fact]
    public async Task LMG003_says_the_scoped_class_is_no_filter()
    {
        var diagnostics = await AnalyzeDiagnostics(Model, "namespace Shop { public class OnlyScope : IScoped<Product> { public static void Scope(FilterScope<Product> scope) => scope.AtRoot(); } }");

        diagnostics.Select(Message).Should().Equal("LMG003: 'OnlyScope' declares a scope for 'Product' but is not a filter for it");
    }

    [Fact]
    public async Task A_scoped_class_that_is_no_hook_gets_no_hook_constructor_checks()
    {
        // Only its scope is checked: the class is never registered as a hook, so its constructor does not matter.
        var diagnostics = await Analyze(Model, "namespace Shop { public class OnlyScope : IScoped<Product> { public OnlyScope(ShopContext db) { } public static void Scope(FilterScope<Product> scope) => scope.AtRoot(); } }");

        diagnostics.Should().Equal(["LMG003:OnlyScope"]);
    }

    [Fact]
    public async Task LMG003_empty_scope()
    {
        var diagnostics = await Analyze(Model, Scoped(string.Empty));

        diagnostics.Should().Equal(["LMG003:S"]);
    }

    [Theory]
    [InlineData("Shared.Configure(scope);")]
    [InlineData("scope.Standard();")]
    [InlineData("var copy = scope; copy.AtRoot();")]
    [InlineData("System.Action run = () => Shared.Configure(scope); run();")]
    public async Task LMG003_silent_when_the_scope_is_built_elsewhere(string body)
    {
        const string Helpers = " namespace Shop { public static class Shared { public static void Configure(FilterScope<Product> s) => s.AtRoot(); public static void Standard(this FilterScope<Product> s) => s.AtRoot(); } }";

        var diagnostics = await Analyze(Model, Scoped(body) + Helpers);

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG003_for_a_scope_that_is_only_read_by_unrelated_code()
    {
        var diagnostics = await Analyze(Model, Scoped("var name = nameof(Product);"));

        diagnostics.Should().Equal(["LMG003:S"]);
    }

    [Fact]
    public async Task LMG004_mixed_scope()
    {
        var diagnostics = await Analyze(Model, Scoped("scope.AtRoot().Except<Category>(c => c.Products);"));

        diagnostics.Should().Equal(["LMG004:Scope"]);
    }

    [Fact]
    public async Task LMG005_hook_type_cannot_be_registered()
    {
        var diagnostics = await Analyze(Model, "namespace Shop { public struct Bad : IFilter<Product> { " + Filter + " } }");

        diagnostics.Should().Equal(["LMG005:Bad"]);
    }

    [Theory]
    [InlineData("public abstract class Bad : IFilter<Product> { " + Filter + " }")]
    [InlineData("public class Bad<T> : IFilter<Product> { " + Filter + " }")]
    [InlineData("public abstract class Bad<T> : IFilter<Product> { " + Filter + " }")]
    [InlineData("public class Outer<T> { public class Bad : IFilter<Product> { " + Filter + " } }")]
    [InlineData("public abstract class Bad<T> : IBeforeInsert<T> where T : class { public ValueTask<HookResult> BeforeInsert(T item, WriteContext<T> context) => HookResult.Continue; }")]
    public async Task LMG005_not_reported_for_an_abstract_or_generic_base(string declaration)
    {
        // A base of hook classes, possibly of subclasses in another project: never registered itself, and not reported.
        var diagnostics = await Analyze(Model, "namespace Shop { " + declaration + " }");

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task Hook_base_classes_leave_the_checks_to_their_concrete_subclasses()
    {
        var source = "namespace Shop { public class Other { } "
            + "public abstract class StampBase<T> : IBeforeInsert<T> where T : class { public ValueTask<HookResult> BeforeInsert(T item, WriteContext<T> context) => HookResult.Continue; } "
            + "public sealed class ProductStamp : StampBase<Product> { } "
            + "public sealed class OtherStamp : StampBase<Other> { } "
            + "public abstract class FilterBase : IFilter<Other> { public Expression<Func<Other, bool>> Filter(ReadContext context) => o => true; } "
            + "public sealed class OtherFilter : FilterBase { } }";
        var diagnostics = await Analyze(Model, source);

        // Only the concrete classes, which the generator would register, are compared with the entities.
        diagnostics.Should().Equal(["LMG001:OtherStamp", "LMG001:OtherFilter"]);
    }

    [Fact]
    public async Task LMG006_sync_and_async_filter_for_the_same_entity()
    {
        var diagnostics = await Analyze(Model, "namespace Shop { public class Twice : IFilter<Product>, IAsyncFilter<Product> { " + Filter + AsyncFilter + " } }");

        diagnostics.Should().Equal(["LMG006:Twice"]);
    }

    [Fact]
    public async Task LMG007_hook_takes_a_database_context()
    {
        var diagnostics = await Analyze(Model, "namespace Shop { public class Db : IFilter<Product> { public Db(ShopContext db, ICurrentTenant tenant) { } " + Filter + " } }");

        diagnostics.Should().Equal(["LMG007:ShopContext db"]);
    }

    [Fact]
    public async Task LMG007_reported_at_an_abstract_base_hook()
    {
        // A base class is never registered itself, but its constructor is the one its subclasses call.
        var diagnostics = await Analyze(Model, "namespace Shop { public abstract class FilterBase : IFilter<Product> { protected FilterBase(ShopContext db) { } " + Filter + " } }");

        diagnostics.Should().Equal(["LMG007:ShopContext db"]);
    }

    [Fact]
    public async Task LMG007_reported_for_primary_constructors()
    {
        var diagnostics = await Analyze(Model, "namespace Shop { public class Db(DbContext db) : IFilter<Product> { " + Filter + " } }");

        diagnostics.Should().Equal(["LMG007:DbContext db"]);
    }

    [Fact]
    public async Task LMG007_not_reported_for_other_services()
    {
        var diagnostics = await Analyze(Model, "namespace Shop { public class Ok : IFilter<Product> { public Ok(ICurrentTenant tenant) { } " + Filter + " } }");

        diagnostics.Should().BeEmpty();
    }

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
    {
        var diagnostics = await Analyze(Model.Replace("public DbSet<Category> Categories", "protected void " + name + "() { } public DbSet<Category> Categories"));

        diagnostics.Should().Equal([$"LMG008:{name}"]);
    }

    [Fact]
    public async Task LMG008_not_reported_outside_marked_context()
    {
        var diagnostics = await Analyze(Model, "namespace Shop { public class Elsewhere { protected void OnFilterProducts() { } public void OnFiltering() { } } }");

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG008_not_reported_for_other_names()
    {
        var diagnostics = await Analyze(Model.Replace("public DbSet<Category> Categories", "protected void OnFiltering() { } protected void Configure() { } public DbSet<Category> Categories"));

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG009_not_reported_for_a_step_on_a_base_type()
    {
        var diagnostics = await Analyze(Model, "namespace Shop { public class Audit : IBeforeInsert<ITenantOwned> { public ValueTask<HookResult> BeforeInsert(ITenantOwned item, WriteContext<ITenantOwned> context) => HookResult.Continue; } }");

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG009_not_reported_for_a_delete_step_on_a_base_type()
    {
        var diagnostics = await Analyze(Model, "namespace Shop { public class Audit : IBeforeDelete<ITenantOwned> { public ValueTask<HookResult> BeforeDelete(ITenantOwned item, WriteContext<ITenantOwned> context) => HookResult.Continue; } }");

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG009_not_reported_for_an_authorizer_on_a_base_entity_that_has_derived_sets()
    {
        var diagnostics = await Analyze(Zoo, "namespace Zoo { public class Guard : IAuthorize<Animal> { public ValueTask<HookResult> Authorize(AuthorizeContext context) => HookResult.Continue; } }");

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG009_step_on_a_type_derived_from_an_entity()
    {
        var diagnostics = await Analyze(AnimalsOnly, "namespace Zoo { public class DogStep : IBeforeInsert<Dog> { public ValueTask<HookResult> BeforeInsert(Dog item, WriteContext<Dog> context) => HookResult.Continue; } }");

        diagnostics.Should().Equal(["LMG009:DogStep"]);
    }

    [Fact]
    public async Task LMG009_not_reported_for_a_derived_type_with_its_own_set()
    {
        var diagnostics = await Analyze(Zoo, "namespace Zoo { public class Guard : IAuthorize<Dog> { public ValueTask<HookResult> Authorize(AuthorizeContext context) => HookResult.Continue; } }");

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG009_message_names_the_set_the_hook_is_not_applied_through()
    {
        var all = await AnalyzeDiagnostics(AnimalsOnly, "namespace Zoo { public class DogStep : IBeforeInsert<Dog> { public ValueTask<HookResult> BeforeInsert(Dog item, WriteContext<Dog> context) => HookResult.Continue; } }");

        all.Should().ContainSingle().Subject.GetMessage().Should().Be(
            "'DogStep' in assembly 'Sample' implements IBeforeInsert for 'Dog', a type derived from an entity; it is not applied to a 'Dog' reached through the set of the entity it derives from, only filters are");
    }

    [Fact]
    public async Task LMG009_authorizer_on_a_type_derived_from_an_entity_that_is_also_a_base()
    {
        var diagnostics = await Analyze(
            MammalBetween,
            "namespace Zoo { public class MammalGate : IAuthorize<Mammal> { public ValueTask<HookResult> Authorize(AuthorizeContext context) => HookResult.Continue; } }");

        diagnostics.Should().Equal(["LMG009:MammalGate"]);
    }

    [Fact]
    public async Task LMG009_not_reported_for_a_filter_on_a_type_derived_from_an_entity_that_is_also_a_base()
    {
        var diagnostics = await Analyze(
            MammalBetween,
            "namespace Zoo { public class MammalFilter : IFilter<Mammal> { public Expression<Func<Mammal, bool>> Filter(ReadContext context) => m => true; } }");

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG036_two_sources()
    {
        var diagnostics = await AnalyzeDiagnostics(Model, QuerySource("ProductView", "Product"), QuerySource("ProductSql", "Product"), QuerySource("CategoryView", "Category"));

        diagnostics.Select(static d => d.Id + ":" + d.Location.SourceTree!.GetText().ToString(d.Location.SourceSpan)).Should().BeEquivalentTo(
            "LMG036:ProductView", "LMG036:ProductSql");
        diagnostics.Should().OnlyContain(static d => d.Severity == DiagnosticSeverity.Error);
        diagnostics.Select(static d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)).Distinct().Should().Equal(
            "'Shop.Product' has more than one IQuerySource: 'Shop.ProductSql', 'Shop.ProductView'; an entity has at most one source");
    }

    [Fact]
    public async Task LMG036_names_two_sources_of_the_same_name_by_namespace()
    {
        var all = await AnalyzeDiagnostics(Model, QuerySource("ProductView", "Product"), QuerySource("ProductView", "Shop.Product", "Legacy"));

        all.Select(static d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)).Distinct().Should().Equal(
            "'Shop.Product' has more than one IQuerySource: 'Legacy.ProductView', 'Shop.ProductView'; an entity has at most one source");
    }

    [Fact]
    public async Task LMG036_not_reported_for_one_source_per_entity_or_an_abstract_base_of_a_source()
    {
        var diagnostics = await Analyze(
            Model,
            QuerySource("CategoryView", "Category"),
            "namespace Shop { public abstract class SourceBase : IQuerySource<Product> { public System.Linq.IQueryable<Product> Source(ReadContext context) => context.DbContext.Set<Product>(); } public sealed class ProductView : SourceBase { } }");

        // The abstract base is not reported and is not a second source.
        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG038_source_for_a_non_entity()
    {
        // LMG038 replaces LMG001 for a source: a source for a type unrelated to every entity is never applied either.
        var all = await AnalyzeDiagnostics(Model, "namespace Shop { public class Other { } }", QuerySource("Stray", "Other"));

        var diagnostic = all.Should().ContainSingle().Subject;
        diagnostic.Id.Should().Be("LMG038");
        diagnostic.Severity.Should().Be(DiagnosticSeverity.Error);
        diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture).Should().Be(
            "'Stray' implements IQuerySource<Other>, which is not an exposed entity; a query source applies only to the entity type itself");
    }

    [Theory]
    [InlineData("ITenantOwned")]
    [InlineData("object")]
    public async Task LMG038_source_on_an_interface_or_object(string argument)
    {
        var diagnostics = await Analyze(Model, QuerySource("Wide", argument));

        diagnostics.Should().Equal(["LMG038:Wide"]);
    }

    [Theory]
    [InlineData("public abstract class Bad : IQuerySource<ITenantOwned> { public System.Linq.IQueryable<ITenantOwned> Source(ReadContext context) => null!; }")]
    [InlineData("public class Bad<T> : IQuerySource<T> where T : class { public System.Linq.IQueryable<T> Source(ReadContext context) => context.DbContext.Set<T>(); }")]
    public async Task LMG038_not_reported_for_a_base_class_of_sources(string declaration)
    {
        // A base is never registered itself; its concrete subclasses are checked.
        var diagnostics = await Analyze(Model, "namespace Shop { " + declaration + " }");

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG038_source_on_a_base_class_of_an_entity()
    {
        var all = await AnalyzeDiagnostics(DogsOnly, QuerySource("AnimalSource", "Animal", "Zoo"));

        all.Select(static d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)).Should().Equal(
            "'AnimalSource' implements IQuerySource<Animal>, which is not an exposed entity; a query source applies only to the entity type itself");
    }

    [Fact]
    public async Task LMG038_and_not_LMG009_for_a_source_on_a_type_derived_from_an_entity()
    {
        (await Analyze(AnimalsOnly, QuerySource("DogSource", "Dog", "Zoo"))).Should().Equal(["LMG038:DogSource"]);
        (await Analyze(MammalBetween, QuerySource("MammalSource", "Mammal", "Zoo"))).Should().Equal(["LMG038:MammalSource"]);
    }

    [Fact]
    public async Task Source_on_an_entity_that_is_also_a_base_reports_nothing()
    {
        var diagnostics = await Analyze(Zoo, QuerySource("AnimalSource", "Animal", "Zoo"), QuerySource("DogSource", "Dog", "Zoo"));

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task Hooks_on_object_are_not_reported()
    {
        var diagnostics = await Analyze(Zoo, """
            namespace Zoo
            {
                public class Everyone : IAuthorize<object> { public ValueTask<HookResult> Authorize(AuthorizeContext context) => HookResult.Continue; }
                public class Visible : IFilter<object> { public Expression<Func<object, bool>> Filter(ReadContext context) => e => true; }
                public class Stamp : IBeforeInsert<object> { public ValueTask<HookResult> BeforeInsert(object item, WriteContext<object> context) => HookResult.Continue; }
            }
            """);

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task Record_hook_is_analyzed_like_a_class()
    {
        var diagnostics = await Analyze(Model, "namespace Shop { public sealed record R(ICurrentTenant Tenant) : IFilter<Product> { " + Filter + " } }");

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG010_private_nested_hook_cannot_be_wired()
    {
        var diagnostics = await Analyze(Model, "namespace Shop { public class Outer { private class Hidden : IFilter<Product> { " + Filter + " } } }");

        diagnostics.Should().Equal(["LMG010:Hidden"]);
    }

    [Fact]
    public async Task LMG010_file_local_hook_cannot_be_wired()
    {
        var diagnostics = await Analyze(Model, "namespace Shop { file class FileHook : IFilter<Product> { " + Filter + " } }");

        diagnostics.Should().Equal(["LMG010:FileHook"]);
    }

    [Fact]
    public async Task LMG010_not_reported_for_internal_or_public_nested_hooks()
    {
        var diagnostics = await Analyze(Model, "namespace Shop { internal class Outer { public class Nested : IFilter<Product> { " + Filter + " } } }");

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG011_generic_marked_context()
    {
        var diagnostics = await Analyze("namespace Shop { public class Thing { public int Id { get; set; } } [ApiContext] public class Db<T> : DbContext { public DbSet<Thing> Things => Set<Thing>(); } }");

        diagnostics.Should().Equal(["LMG011:Db"]);
    }

    [Fact]
    public async Task LMG011_and_LMG019_name_the_attribute_on_the_context()
    {
        // A context that carries [ApiContext] itself is told so; the API-class form names [ApiContext<T>] instead.
        var generic = await AnalyzeDiagnostics("namespace Shop { public class Thing { public int Id { get; set; } } [ApiContext] public class Db<T> : DbContext { public DbSet<Thing> Things => Set<Thing>(); } }");
        var hidden = await AnalyzeDiagnostics("namespace Shop { public class Thing { public int Id { get; set; } } public class Outer { [ApiContext] private class Db : DbContext { public DbSet<Thing> Things => Set<Thing>(); } } }");

        generic.Select(Message).Should().Equal(
            "LMG011: 'Db' is marked with [ApiContext] but is generic; no API wiring is generated for it");
        hidden.Select(Message).Should().Equal(
            "LMG019: 'Db' is marked with [ApiContext] but is private, protected or file-local, or nested in such a type; no API wiring is generated for it");
    }

    [Theory]
    [InlineData("public class Outer { [ApiContext] private class Db : DbContext { public DbSet<Thing> Things => Set<Thing>(); } }")]
    [InlineData("public class Outer { [ApiContext] protected class Db : DbContext { public DbSet<Thing> Things => Set<Thing>(); } }")]
    [InlineData("internal class Outer { [ApiContext] private protected class Db : DbContext { public DbSet<Thing> Things => Set<Thing>(); } }")]
    [InlineData("[ApiContext] file class Db : DbContext { public DbSet<Thing> Things => Set<Thing>(); }")]
    [InlineData("public class Outer { private class Middle { [ApiContext] public class Db : DbContext { public DbSet<Thing> Things => Set<Thing>(); } } }")]
    public async Task LMG019_marked_context_generated_code_cannot_name(string context)
    {
        var diagnostics = await Analyze("namespace Shop { public class Thing { public int Id { get; set; } } " + context + " }");

        diagnostics.Should().Equal(["LMG019:Db"]);
    }

    [Fact]
    public async Task LMG001_for_a_hook_on_an_entity_only_a_private_context_exposes()
    {
        // The generator wires nothing for the private context, so a hook on its entity is never applied.
        var diagnostics = await Analyze(
            Model,
            PrivateThingContext,
            "namespace Shop { public class ThingFilter : IFilter<Thing> { public Expression<Func<Thing, bool>> Filter(ReadContext context) => t => true; } }");

        diagnostics.Should().Equal(["LMG001:ThingFilter", "LMG019:Db"]);
    }

    [Fact]
    public async Task LMG038_for_a_query_source_on_an_entity_only_a_private_context_exposes()
    {
        var diagnostics = await Analyze(Model, PrivateThingContext, QuerySource("ThingSource", "Thing"));

        diagnostics.Should().Equal(["LMG019:Db", "LMG038:ThingSource"]);
    }

    [Fact]
    public async Task Step_on_a_type_derived_from_an_entity_only_a_private_context_exposes_gets_LMG001()
    {
        // The entity set of a context without generated code is empty, so a derived type is no entity, not a derived one (LMG009).
        var diagnostics = await Analyze(
            Model,
            PrivateThingContext.Replace("public class Outer", "public class SubThing : Thing { } public class Outer", StringComparison.Ordinal),
            "namespace Shop { public class SubCheck : IValidate<SubThing> { public ValueTask<HookResult> Validate(SubThing item, WriteContext<SubThing> context) => HookResult.Continue; } }");

        diagnostics.Should().Equal(["LMG001:SubCheck", "LMG019:Db"]);
    }

    [Fact]
    public async Task Two_sources_on_an_entity_only_a_private_context_exposes_get_LMG038_not_LMG036()
    {
        var diagnostics = await Analyze(Model, PrivateThingContext, QuerySource("ThingA", "Thing"), QuerySource("ThingB", "Thing"));

        // The two sources sit at the same offset in their files, so the order of the pair is not defined.
        diagnostics.Should().BeEquivalentTo(["LMG019:Db", "LMG038:ThingA", "LMG038:ThingB"]);
    }

    [Fact]
    public async Task A_project_whose_only_context_is_generic_gets_no_hook_diagnostics()
    {
        // No context gets generated code, so there is nothing to compare hooks against, as without a marked context.
        var diagnostics = await Analyze(
            "namespace Shop { public class Thing { public int Id { get; set; } } [ApiContext] public class Db<T> : DbContext { public DbSet<Thing> Things => Set<Thing>(); } }",
            "namespace Shop { public class ThingFilter : IFilter<Thing> { public Expression<Func<Thing, bool>> Filter(ReadContext context) => t => true; } }",
            QuerySource("ThingSource", "Thing"));

        diagnostics.Should().Equal(["LMG011:Db"]);
    }

    [Fact]
    public async Task LMG019_not_reported_for_an_internal_nested_context()
    {
        var diagnostics = await Analyze("namespace Shop { public class Thing { public int Id { get; set; } } internal class Outer { [ApiContext] internal class Db : DbContext { public DbSet<Thing> Things => Set<Thing>(); } } }");

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG012_hook_takes_a_service_provider()
    {
        var diagnostics = await Analyze(Model, "namespace Shop { public class Locator : IFilter<Product> { public Locator(IServiceProvider services, ICurrentTenant tenant) { } " + Filter + " } }");

        diagnostics.Should().Equal(["LMG012:IServiceProvider services"]);
    }

    [Fact]
    public async Task LMG012_reported_for_primary_constructors_and_derived_provider_types()
    {
        var diagnostics = await Analyze(Model, "namespace Shop { public class Locator(Microsoft.Extensions.DependencyInjection.IKeyedServiceProvider services) : IFilter<Product> { " + Filter + " } }");

        diagnostics.Should().Equal(["LMG012:Microsoft.Extensions.DependencyInjection.IKeyedServiceProvider services"]);
    }

    [Fact]
    public async Task LMG012_not_reported_for_classes_that_are_not_hooks()
    {
        var diagnostics = await Analyze(Model, "namespace Shop { public class Factory { public Factory(IServiceProvider services) { } } }");

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG013_not_reported_for_an_abstract_base()
    {
        var diagnostics = await Analyze(Model, Caller("public abstract class TenantContext : ICallerContext<Tenant>", "public abstract ValueTask Apply(Tenant value, System.Threading.CancellationToken cancellationToken);"));

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG013_not_reported_for_a_generic_base()
    {
        var source = "namespace Shop { " + TenantType + " public abstract class ValueContext<T> : ICallerContext<T> { public ValueTask Apply(T value, System.Threading.CancellationToken cancellationToken) => default; } "
            + "public class TenantContext<T> : ICallerContext<Tenant> { " + Apply + " } public sealed class ConcreteTenantContext : ValueContext<Tenant> { } }";
        var diagnostics = await Analyze(Model, source);

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG013_struct_caller_context()
    {
        var diagnostics = await Analyze(Model, Caller("public struct TenantContext : ICallerContext<Tenant>"));

        diagnostics.Should().Equal(["LMG013:TenantContext"]);
    }

    [Fact]
    public async Task LMG013_record_class_counts_as_a_class()
    {
        var diagnostics = await Analyze(Model, Caller("public sealed record TenantContext : ICallerContext<Tenant>"));

        diagnostics.Should().BeEmpty();
    }

    [Theory]
    [InlineData("public class Outer { private class TenantContext : ICallerContext<Tenant> { " + Apply + " } }")]
    [InlineData("public class Outer { protected class TenantContext : ICallerContext<Tenant> { " + Apply + " } }")]
    [InlineData("file class TenantContext : ICallerContext<Tenant> { " + Apply + " }")]
    public async Task LMG013_caller_context_not_nameable(string declaration)
    {
        var diagnostics = await Analyze(Model, "namespace Shop { " + TenantType + " " + declaration + " }");

        diagnostics.Should().Equal(["LMG013:TenantContext"]);
    }

    [Fact]
    public async Task LMG013_not_reported_for_a_valid_caller_context()
    {
        var diagnostics = await Analyze(Model, Caller("internal sealed class TenantContext : ICallerContext<Tenant>"));

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG014_hook_takes_http_context_accessor()
    {
        var diagnostics = await Analyze(Model, AccessorStub, "namespace Shop { public class Ambient : IFilter<Product> { public Ambient(Microsoft.AspNetCore.Http.IHttpContextAccessor accessor) { } " + Filter + " } }");

        diagnostics.Should().Equal(["LMG014:Microsoft.AspNetCore.Http.IHttpContextAccessor accessor"]);
    }

    [Fact]
    public async Task LMG014_caller_context_takes_http_context_accessor()
    {
        var diagnostics = await Analyze(Model, AccessorStub, "namespace Shop { " + TenantType + " public sealed class TenantContext(Microsoft.AspNetCore.Http.IHttpContextAccessor accessor) : ICallerContext<Tenant> { " + Apply + " } }");

        diagnostics.Should().Equal(["LMG014:Microsoft.AspNetCore.Http.IHttpContextAccessor accessor"]);
    }

    [Fact]
    public async Task LMG014_not_reported_for_another_interface_with_the_same_name()
    {
        var diagnostics = await Analyze(Model, "namespace Other { public interface IHttpContextAccessor { } } " + Caller("public sealed class TenantContext : ICallerContext<Tenant>", "public TenantContext(Other.IHttpContextAccessor accessor) { } " + Apply));

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG015_value_derives_from_claims_principal()
    {
        var diagnostics = await Analyze(Model, "namespace Shop { public class Admin : System.Security.Claims.ClaimsPrincipal { } public sealed class AdminContext : ICallerContext<Admin> { public ValueTask Apply(Admin value, System.Threading.CancellationToken cancellationToken) => default; } }");

        diagnostics.Should().Equal(["LMG015:AdminContext"]);
    }

    [Fact]
    public async Task LMG015_not_reported_for_claims_principal_itself()
    {
        var diagnostics = await Analyze(Model, "namespace Shop { public sealed class PrincipalContext : ICallerContext<System.Security.Claims.ClaimsPrincipal> { public ValueTask Apply(System.Security.Claims.ClaimsPrincipal value, System.Threading.CancellationToken cancellationToken) => default; } }");

        diagnostics.Should().BeEmpty();
    }

    [Theory]
    [InlineData("int")]
    [InlineData("bool")]
    [InlineData("char")]
    [InlineData("string")]
    [InlineData("System.Guid")]
    [InlineData("System.DateTime")]
    [InlineData("System.DateTimeOffset")]
    [InlineData("System.TimeSpan")]
    [InlineData("System.DayOfWeek")]
    [InlineData("object")]
    [InlineData("System.Type")]
    [InlineData("System.Uri")]
    public async Task LMG016_primitive_value(string type)
    {
        var diagnostics = await Analyze(Model, "namespace Shop { public sealed class ValueContext : ICallerContext<" + type + "> { public ValueTask Apply(" + type + " value, System.Threading.CancellationToken cancellationToken) => default; } }");

        diagnostics.Should().Equal(["LMG016:ValueContext"]);
    }

    [Fact]
    public async Task LMG016_not_reported_for_a_dedicated_type()
    {
        var diagnostics = await Analyze(Model, Caller("public sealed class TenantContext : ICallerContext<Tenant>"));

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG007_reported_for_caller_context()
    {
        var diagnostics = await Analyze(Model, "namespace Shop { " + TenantType + " public sealed class TenantContext(ShopContext db) : ICallerContext<Tenant> { " + Apply + " } }");

        diagnostics.Should().Equal(["LMG007:ShopContext db"]);
    }

    [Fact]
    public async Task LMG012_reported_for_caller_context()
    {
        var diagnostics = await Analyze(Model, "namespace Shop { " + TenantType + " public sealed class TenantContext(IServiceProvider services) : ICallerContext<Tenant> { " + Apply + " } }");

        diagnostics.Should().Equal(["LMG012:IServiceProvider services"]);
    }

    [Fact]
    public async Task Hook_that_is_also_a_caller_context_reports_constructor_problems_once()
    {
        var diagnostics = await Analyze(Model, "namespace Shop { " + TenantType + " public sealed class Both(IServiceProvider services) : IFilter<Product>, ICallerContext<Tenant> { " + Filter + " " + Apply + " } }");

        diagnostics.Should().Equal(["LMG012:IServiceProvider services"]);
    }

    [Fact]
    public async Task LMG016_nullable_primitive_value()
    {
        var diagnostics = await Analyze(Model, "namespace Shop { public sealed class ValueContext : ICallerContext<int?> { public ValueTask Apply(int? value, System.Threading.CancellationToken cancellationToken) => default; } }");

        diagnostics.Should().Equal(["LMG016:ValueContext"]);
    }

    [Fact]
    public async Task LMG015_and_LMG016_reported_once_at_the_base_that_binds_the_value()
    {
        var source = "namespace Shop { public class Admin : System.Security.Claims.ClaimsPrincipal { } "
            + "public abstract class IntBase : ICallerContext<int> { public ValueTask Apply(int value, System.Threading.CancellationToken cancellationToken) => default; } "
            + "public sealed class IntContext : IntBase { } "
            + "public class AdminBase : ICallerContext<Admin> { public ValueTask Apply(Admin value, System.Threading.CancellationToken cancellationToken) => default; } "
            + "public sealed class AdminContext : AdminBase { } }";
        var diagnostics = await Analyze(Model, source);

        diagnostics.Should().Equal(["LMG015:AdminBase", "LMG016:IntBase"]);
    }

    [Fact]
    public async Task LMG016_reported_at_the_subclass_that_closes_a_generic_base()
    {
        var source = "namespace Shop { public abstract class ValueContext<T> : ICallerContext<T> { public ValueTask Apply(T value, System.Threading.CancellationToken cancellationToken) => default; } "
            + "public sealed class IntContext : ValueContext<int> { } }";
        var diagnostics = await Analyze(Model, source);

        diagnostics.Should().Equal(["LMG016:IntContext"]);
    }

    [Fact]
    public async Task LMG015_two_level_claims_principal_subclass()
    {
        var diagnostics = await Analyze(Model, "namespace Shop { public class Admin : System.Security.Claims.ClaimsPrincipal { } public class Super : Admin { } public sealed class SuperContext : ICallerContext<Super> { public ValueTask Apply(Super value, System.Threading.CancellationToken cancellationToken) => default; } }");

        diagnostics.Should().Equal(["LMG015:SuperContext"]);
    }

    [Fact]
    public async Task LMG017_chain_without_tenant()
    {
        var diagnostics = await Analyze(Model, Chain(Terminal));

        diagnostics.Should().Equal([$"LMG017:{Terminal}"]);
    }

    // Every query member the analyzer walks through and every terminal it starts from, one at a time: a chain that
    // misses the tenant warns whichever of them it uses.
    [Theory]
    [InlineData("api.For(user).Query<Product>().Where(p => p.Id > 0).ToListAsync()")]
    [InlineData("api.For(user).Query<Product>().Select(p => p.Category).ToListAsync()")]
    [InlineData("api.For(user).Query<Category>().SelectMany(c => c.Products).ToListAsync()")]
    [InlineData("api.For(user).Query<Product>().OrderBy(p => p.Id).ToListAsync()")]
    [InlineData("api.For(user).Query<Product>().OrderByDescending(p => p.Id).ToListAsync()")]
    [InlineData("api.For(user).Query<Product>().OrderBy(p => p.Name).ThenBy(p => p.Id).ToListAsync()")]
    [InlineData("api.For(user).Query<Product>().OrderBy(p => p.Name).ThenByDescending(p => p.Id).ToListAsync()")]
    [InlineData("api.For(user).Query<Product>().Skip(1).ToListAsync()")]
    [InlineData("api.For(user).Query<Product>().Take(1).ToListAsync()")]
    [InlineData("api.For(user).Query<Product>().FirstOrDefaultAsync()")]
    [InlineData("api.For(user).Query<Product>().CountAsync()")]
    [InlineData("api.For(user).Query<Product>().AnyAsync()")]
    [InlineData("api.For(user).Query<Product>().WithConcurrencyTokens().ToListAsync()")]
    [InlineData("api.For(user).Query<Product>().WithConcurrencyTokens().FirstOrDefaultAsync()")]
    [InlineData("api.For(user).UpdateAsync<Product>(1, changes => { })")]
    [InlineData("api.For(user).ReplaceAsync(new Product())")]
    [InlineData("api.For(user).DeleteAsync<Product>(1)")]
    public async Task LMG017_through_every_query_member_and_terminal(string expression)
    {
        var diagnostics = await Analyze(Model, Chain(expression));

        diagnostics.Should().Equal([$"LMG017:{expression}"]);
    }

    [Fact]
    public async Task LMG017_silent_with_tenant()
    {
        var diagnostics = await Analyze(Model, Chain("api.For(user).For(new Tenant(1)).Query<Product>().Where(p => p.Id > 0).Skip(1).ToListAsync()"));

        diagnostics.Should().BeEmpty();
    }

    [Theory]
    [InlineData("api.For(user).CountCheapAsync(new CheapArgs(1))")]
    [InlineData("api.For(user).Cheap(new CheapArgs(1)).Where(p => p.Id > 0).ToListAsync()")]
    public async Task LMG017_generated_operation_methods_are_terminals(string expression)
    {
        var diagnostics = await Analyze(Model, CheapOperations, Chain(expression));

        diagnostics.Should().Equal([$"LMG017:{expression}"]);
    }

    [Theory]
    [InlineData("public static class ToolsApi")]
    [InlineData("[System.CodeDom.Compiler.GeneratedCode(\"Other\", \"1\")] public static class ToolsApi")]
    [InlineData("[System.CodeDom.Compiler.GeneratedCode(\"LittleMonkeyGene.Generators\", \"1\")] public static class Tools")]
    public async Task LMG017_silent_for_a_look_alike_of_a_generated_operation_method(string container)
    {
        // Only a method in a static {Context}Api class that the generator marked as its own is a terminal; a hand-written
        // extension of ApiCaller that returns Task<ApiResult<T>> is not, so the chain through it is not checked.
        var tools = "namespace Shop { " + container + " { public static Task<ApiResult<int>> CountAsync(this ApiCaller<ShopContext> caller) => throw null!; } }";

        var diagnostics = await Analyze(Model, tools, Chain("api.For(user).CountAsync()"));

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG017_reads_a_generated_class_that_carries_another_attribute_too()
    {
        // A host's partial part of the generated class may add attributes; the generator's own mark still counts.
        var extra = "namespace Shop { [System.ComponentModel.Description(\"extra\")] public static partial class ShopContextApi { } }";

        var diagnostics = await Analyze(Model, CheapOperations, extra, Chain("api.For(user).CountCheapAsync(new CheapArgs(1))"));

        diagnostics.Should().Equal(["LMG017:api.For(user).CountCheapAsync(new CheapArgs(1))"]);
    }

    [Theory]
    [InlineData("api.For(user).For(new Tenant(1)).CountCheapAsync(new CheapArgs(1))")]
    [InlineData("api.For(user).With(new Tenant(1)).Cheap(new CheapArgs(1)).ToListAsync()")]
    public async Task LMG017_silent_for_generated_operation_methods_with_tenant(string expression)
    {
        var diagnostics = await Analyze(Model, CheapOperations, Chain(expression));

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG017_silent_for_with()
    {
        var diagnostics = await Analyze(Model, Chain("api.For(user).With(new Tenant(1)).Query<Product>().CountAsync()"));

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG017_silent_for_optional()
    {
        var diagnostics = await Analyze(Model, Chain(Terminal, "[OptionalCallerContext] public sealed class TenantContext : ICallerContext<Tenant> { " + Apply + " }"));

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG017_silent_when_derived_from_user()
    {
        var diagnostics = await Analyze(Model, Chain(Terminal, "public sealed class TenantContext : ICallerContext<Tenant>, ICallerContext<System.Security.Claims.ClaimsPrincipal> { " + Apply + " public ValueTask Apply(System.Security.Claims.ClaimsPrincipal value, System.Threading.CancellationToken cancellationToken) => default; }"));

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG017_silent_for_split_chain()
    {
        var source = "namespace Shop { " + TenantType + " public sealed class TenantContext : ICallerContext<Tenant> { " + Apply + " } public class Use { public async Task M(IApi<ShopContext> api, System.Security.Claims.ClaimsPrincipal user, ApiCaller<ShopContext> parameter) { var caller = api.For(user); await caller.For(new Tenant(1)).Query<Product>().ToListAsync(); await caller.Query<Product>().ToListAsync(); await parameter.Query<Product>().ToListAsync(); } } }";

        var diagnostics = await Analyze(Model, source);

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG017_silent_for_a_derived_value_through_the_typed_overload()
    {
        // For(derived) binds to the generated For(Base), which passes the value as a Base: the runtime finds the class.
        var diagnostics = await Analyze(Model, Chain("api.For(user).For(new Derived(1)).Query<Product>().ToListAsync()", BaseContext));

        diagnostics.Should().BeEmpty();
    }

    [Theory]
    [InlineData("api.For(user).With(new Derived(1)).Query<Product>().ToListAsync()")]
    [InlineData("api.For(user).With<Derived>(new Derived(1)).Query<Product>().ToListAsync()")]
    public async Task LMG017_for_a_derived_value_passed_as_itself(string chain)
    {
        // The runtime looks caller context classes up by the exact static type of the value, so a value passed as
        // Derived does not reach the class for Base: the operation fails, and the warning is right.
        var diagnostics = await Analyze(Model, Chain(chain, BaseContext));

        diagnostics.Should().Equal([$"LMG017:{chain}"]);
    }

    [Fact]
    public async Task LMG017_on_insert()
    {
        var diagnostics = await Analyze(Model, Chain("api.For(user).InsertAsync(new Product())"));

        diagnostics.Should().Equal(["LMG017:api.For(user).InsertAsync(new Product())"]);
    }

    [Fact]
    public async Task LMG017_reports_a_missing_value_on_UpdateAsync()
    {
        const string update = "api.For(user).UpdateAsync<Product>(1, c => c.Set(p => p.Name, \"x\"))";

        var diagnostics = await Analyze(Model, Chain(update));

        diagnostics.Should().Equal([$"LMG017:{update}"]);
    }

    [Theory]
    [InlineData("api.For(user).ReplaceAsync(new Product())")]
    [InlineData("api.For(user).DeleteAsync<Product>(1)")]
    [InlineData("api.For(user).Query<Product>().WithConcurrencyTokens().ToListAsync()")]
    [InlineData("api.For(user).Query<Product>().Where(p => p.Id > 0).WithConcurrencyTokens().FirstOrDefaultAsync()")]
    public async Task LMG017_reports_a_missing_value_on_the_other_writes_and_versioned_reads(string chain)
    {
        var diagnostics = await Analyze(Model, Chain(chain));

        diagnostics.Should().Equal([$"LMG017:{chain}"]);
    }

    [Fact]
    public async Task LMG017_silent_for_versioned_read_with_tenant()
    {
        var diagnostics = await Analyze(Model, Chain("api.For(user).With(new Tenant(1)).Query<Product>().WithConcurrencyTokens().ToListAsync()"));

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG017_one_diagnostic_per_unsatisfied_class()
    {
        var diagnostics = await Analyze(Model, Chain(Terminal, "public sealed record Region(int Id); public sealed class TenantContext : ICallerContext<Tenant> { " + Apply + " } public sealed class RegionContext : ICallerContext<Region> { public ValueTask Apply(Region value, System.Threading.CancellationToken cancellationToken) => default; }"));

        diagnostics.Should().Equal([$"LMG017:{Terminal}", $"LMG017:{Terminal}"]);
    }

    [Fact]
    public async Task LMG017_silent_for_a_class_the_generator_skips()
    {
        var diagnostics = await Analyze(Model, Chain(Terminal, "public abstract class TenantContext : ICallerContext<Tenant> { public abstract ValueTask Apply(Tenant value, System.Threading.CancellationToken cancellationToken); }"));

        diagnostics.Should().BeEmpty();
    }

    [Theory]
    [InlineData("api.For(user).For((x: 1, y: 2)).Query<Product>().ToListAsync()")]
    [InlineData("api.For(user).With<(int, int)>((1, 2)).Query<Product>().ToListAsync()")]
    public async Task LMG017_ignores_tuple_element_names(string expression)
    {
        // The run time looks the class up by the value's type, which has no element names.
        var diagnostics = await Analyze(Model, Chain(expression, "public sealed class PairContext : ICallerContext<(int A, int B)> { public ValueTask Apply((int A, int B) value, System.Threading.CancellationToken cancellationToken) => default; }"));

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG017_silent_for_conditional_access()
    {
        var diagnostics = await Analyze(Model, Chain("api?.For(user).Query<Product>().ToListAsync()"));

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG017_silent_for_field_property_and_method_receivers()
    {
        var source = "namespace Shop { " + TenantType + " public sealed class TenantContext : ICallerContext<Tenant> { " + Apply + " } public class Use { private ApiCaller<ShopContext> field = null!; public ApiCaller<ShopContext> Property => field; private ApiCaller<ShopContext> Get() => field; public async Task M() { await field.Query<Product>().ToListAsync(); await Property.Query<Product>().ToListAsync(); await Get().Query<Product>().ToListAsync(); } } }";

        var diagnostics = await Analyze(Model, source);

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG017_chain_inside_a_lambda_reports_for_its_own_chain()
    {
        var source = "namespace Shop { " + TenantType + " public sealed class TenantContext : ICallerContext<Tenant> { " + Apply + " } public class Use { public void M(IApi<ShopContext> api, System.Security.Claims.ClaimsPrincipal user) { Func<Task> whole = () => " + Terminal + "; Func<ApiCaller<ShopContext>, Task> outside = caller => caller.Query<Product>().ToListAsync(); } } }";

        var diagnostics = await Analyze(Model, source);

        diagnostics.Should().Equal([$"LMG017:{Terminal}"]);
    }

    [Fact]
    public async Task LMG017_silent_for_a_context_that_is_not_marked()
    {
        var source = "namespace Shop { " + TenantType + " public sealed class TenantContext : ICallerContext<Tenant> { " + Apply + " } public class Use { public async Task M(IApi<ShopContext> api, System.Security.Claims.ClaimsPrincipal user) { await " + Terminal + "; } } }";

        var diagnostics = await Analyze(Model.Replace("[ApiContext]", string.Empty), source);

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG018_not_reported_for_a_public_caller_context_in_a_project_without_a_marked_context()
    {
        var diagnostics = await Analyze(Model.Replace("[ApiContext]", string.Empty), Caller("public sealed class TenantContext : ICallerContext<Tenant>"));

        diagnostics.Should().BeEmpty("the generator lists it in the hooks attribute");
    }

    [Fact]
    public async Task LMG034_reported_for_each_caller_context_that_is_not_public()
    {
        var diagnostics = await Analyze(
            Model.Replace("[ApiContext]", string.Empty),
            "namespace Shop { " + TenantType + " internal sealed class TenantContext : ICallerContext<Tenant> { " + Apply + " } internal sealed class OtherContext : ICallerContext<Tenant> { " + Apply + " } }");

        diagnostics.Should().Equal(["LMG034:TenantContext", "LMG034:OtherContext"]);
    }

    [Fact]
    public async Task LMG018_not_reported_with_a_marked_context()
    {
        var diagnostics = await Analyze(Model, Caller("public sealed class TenantContext : ICallerContext<Tenant>"));

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG018_not_reported_for_a_class_that_cannot_be_registered()
    {
        var diagnostics = await Analyze(Model.Replace("[ApiContext]", string.Empty), Caller("public struct TenantContext : ICallerContext<Tenant>"));

        diagnostics.Should().Equal(["LMG013:TenantContext"]);
    }

    [Fact]
    public async Task LMG007_for_caller_context_explains_the_ordering()
    {
        var all = await AnalyzeDiagnostics(Model, "namespace Shop { " + TenantType + " public sealed class TenantContext(ShopContext db) : ICallerContext<Tenant> { " + Apply + " } }");

        all.Should().ContainSingle().Subject.GetMessage().Should().Be("'TenantContext' takes a database context in its constructor; caller contexts run before the operation's database context is created, so injecting one creates it before the caller's values are applied");
    }

    [Fact]
    public async Task LMG012_for_caller_context_asks_for_the_services_it_fills()
    {
        var all = await AnalyzeDiagnostics(Model, "namespace Shop { " + TenantType + " public sealed class TenantContext(IServiceProvider services) : ICallerContext<Tenant> { " + Apply + " } }");

        all.Should().ContainSingle().Subject.GetMessage().Should().Be("'TenantContext' takes a service provider in its constructor; take the services it fills as constructor parameters instead");
    }

    [Fact]
    public async Task LMG007_for_a_hook_keeps_the_hook_advice()
    {
        var all = await AnalyzeDiagnostics(Model, "namespace Shop { public sealed class H(ShopContext db) : IFilter<Product> { " + Filter + " } }");

        all.Should().ContainSingle().Subject.GetMessage().Should().Contain("Hooks must use the database context of the current operation");
    }

    [Fact]
    public async Task LMG020_two_operations_with_the_same_name_and_binding()
    {
        var diagnostics = await Analyze(Model, Operations(
            Function("Cheap", "NoArgs", "int"),
            "public sealed record OtherArgs(int Count);",
            "[OperationName(\"Cheap\")] " + Function("Other", "OtherArgs", "int")));

        diagnostics.Should().Equal(["LMG020:Cheap", "LMG020:Other"]);
    }

    [Fact]
    public async Task LMG020_two_operations_with_the_same_name_bound_to_one_type_once_as_entity_once_as_collection()
    {
        var diagnostics = await Analyze(Model, Operations(
            BoundFunction("Rank", "Product", "NoArgs", "int"),
            "[OperationName(\"Rank\")] public sealed class RankAll : ICollectionFunction<Product, NoArgs, double> { public double Invoke(System.Linq.IQueryable<Product> entities, NoArgs args, FunctionContext context) => 0; }"));

        diagnostics.Should().Equal(["LMG020:Rank", "LMG020:RankAll"]);
    }

    [Fact]
    public async Task LMG020_not_reported_for_the_same_name_on_different_bindings()
    {
        var diagnostics = await Analyze(Model, Operations(
            Action("Cancel", "NoArgs", "int"),
            "[OperationName(\"Cancel\")] public sealed class CancelOne : IBoundAction<Product, NoArgs, int> { public ValueTask<ApiResult<int>> InvokeAsync(Product entity, NoArgs args, ActionContext context, System.Threading.CancellationToken cancellationToken) => default; }",
            "[OperationName(\"Cancel\")] public sealed class CancelCategory : IBoundAction<Category, NoArgs, int> { public ValueTask<ApiResult<int>> InvokeAsync(Category entity, NoArgs args, ActionContext context, System.Threading.CancellationToken cancellationToken) => default; }"));

        diagnostics.Should().BeEmpty();
    }

    [Theory]
    [InlineData("[OperationName(\"Products\")] ")]
    [InlineData("[OperationName(\"categories\")] ")]
    [InlineData("[OperationName(\"$count\")] ")]
    public async Task LMG021_unbound_operation_name_collides(string attribute)
    {
        var diagnostics = await Analyze(Model, Operations(attribute + Function("Op", "NoArgs", "int")));

        diagnostics.Should().Equal(["LMG021:Op"]);
    }

    [Theory]
    [InlineData("Price")]
    [InlineData("Category")]
    [InlineData("TenantId")]
    public async Task LMG021_bound_operation_name_collides_with_a_member_of_the_bound_type(string name)
    {
        var diagnostics = await Analyze(Model, Operations("[OperationName(\"" + name + "\")] " + BoundFunction("Op", "Product", "NoArgs", "int")));

        diagnostics.Should().Equal(["LMG021:Op"]);
    }

    [Fact]
    public async Task LMG021_not_reported_for_a_bound_operation_named_like_a_set()
    {
        var diagnostics = await Analyze(Model, Operations("[OperationName(\"Categories\")] " + BoundFunction("Op", "Product", "NoArgs", "int")));

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG021_not_reported_for_a_member_name_of_another_type()
    {
        var diagnostics = await Analyze(Model, Operations("[OperationName(\"Price\")] " + BoundFunction("Op", "Category", "NoArgs", "int")));

        diagnostics.Should().BeEmpty();
    }

    [Theory]
    [InlineData("public sealed class Op : IAction<NoArgs, System.Linq.IQueryable<Product>> { public ValueTask<ApiResult<System.Linq.IQueryable<Product>>> InvokeAsync(NoArgs args, ActionContext context, System.Threading.CancellationToken cancellationToken) => default; }")]
    [InlineData("public sealed class Op : IFunction<NoArgs, NoResult> { public NoResult Invoke(NoArgs args, FunctionContext context) => NoResult.Value; }")]
    [InlineData("public sealed class Op : IAsyncFunction<NoArgs, NoResult> { public ValueTask<NoResult> InvokeAsync(NoArgs args, FunctionContext context, System.Threading.CancellationToken cancellationToken) => default; }")]
    public async Task LMG022_action_returns_a_query_or_function_returns_NoResult(string declaration)
    {
        var diagnostics = await Analyze(Model, Operations(declaration));

        diagnostics.Should().Equal(["LMG022:Op"]);
    }

    [Theory]
    [InlineData("Outer", "int")]
    [InlineData("HolderList", "int")]
    [InlineData("ListArray", "int")]
    [InlineData("Product", "int")]
    [InlineData("NoArgs", "Outer")]
    [InlineData("NoArgs", "IReadOnlyList<Holder>")]
    [InlineData("NoArgs", "List<Holder>")]
    [InlineData("NoArgs", "List<Product>[]")]
    [InlineData("NoArgs", "Holder[]")]
    public async Task LMG023_entity_type_inside_a_parameter_or_result_record(string args, string result)
    {
        const string Records = "public sealed record Holder(int Count, Product Product); public sealed record Outer(string Name, Holder Holder); "
            + "public sealed record HolderList(List<Holder> Holders); public sealed record ListArray(List<Product>[] Lists);";

        var diagnostics = await Analyze(Model, Operations(Records, Function("Op", args, result)));

        diagnostics.Should().Equal(["LMG023:" + (args == "NoArgs" ? result : args)]);
    }

    [Theory]
    [InlineData("Direct", "int")]
    [InlineData("Deep", "int")]
    [InlineData("Shared", "int")]
    [InlineData("NoArgs", "Direct")]
    [InlineData("NoArgs", "Deep")]
    [InlineData("NoArgs", "Shared")]
    [InlineData("NoArgs", "IReadOnlyList<Deep>")]
    [InlineData("NoArgs", "Creature")]
    [InlineData("NoArgs", "IReadOnlyList<ITagged>")]
    public async Task LMG023_base_class_or_interface_of_an_entity(string args, string result)
    {
        const string Farm = "namespace Shop { public interface ITagged { string Tag { get; } } public class Creature { public int Id { get; set; } public string Name { get; set; } = \"\"; } "
            + "public class Cow : Creature, ITagged { public string Tag { get; set; } = \"\"; } "
            + "[ApiContext] public class FarmContext : DbContext { public FarmContext(DbContextOptions<FarmContext> options) : base(options) { } public DbSet<Cow> Cows => Set<Cow>(); } "
            + "public sealed record Direct(Creature Creature); public sealed record Inner(int Count, Creature Creature); public sealed record Deep(string Name, Inner Inner); "
            + "public sealed record Shared(ITagged Tagged); }";

        var diagnostics = await Analyze(Farm, Operations(Function("Op", args, result)));

        diagnostics.Should().Equal(["LMG023:" + (args == "NoArgs" ? result : args)]);
    }

    [Theory]
    [InlineData("public record struct Pair(int Count, Product Product);", "Pair")]
    [InlineData("public sealed class Wrapper<T> { public T Value { get; set; } = default!; public Product Extra { get; set; } = null!; }", "Wrapper<int>")]
    [InlineData("public abstract class Base { public Product Extra { get; set; } = null!; }", "Base")]
    public async Task LMG023_entity_inside_a_struct_generic_or_abstract_type(string declaration, string result)
    {
        var diagnostics = await Analyze(Model, Operations(declaration, Function("Op", "NoArgs", result)));

        diagnostics.Should().Equal(["LMG023:" + result]);
    }

    [Theory]
    [InlineData("NoArgs", "Holder")]
    [InlineData("Holder", "int")]
    [InlineData("NoArgs", "Summary")]
    [InlineData("Summary", "int")]
    [InlineData("NoArgs", "ListHolder")]
    public async Task LMG023_entity_type_in_a_public_field_of_a_record(string args, string result)
    {
        // Records are described by their properties; a field must not hide an entity from the check.
        const string Records = "public sealed class Holder { public int Count { get; set; } public Product Product = null!; } "
            + "public sealed class Inner { public Product Product = null!; } public sealed record Summary(string Name, Inner Inner); "
            + "public sealed class ListHolder { public List<Product> Products = []; }";

        var diagnostics = await Analyze(Model, Operations(Records, Function("Op", args, result)));

        diagnostics.Should().Equal(["LMG023:" + (args == "NoArgs" ? result : args)]);
    }

    [Theory]
    [InlineData("NoArgs", "Holder")]
    [InlineData("Holder", "int")]
    [InlineData("NoArgs", "Summary")]
    [InlineData("Summary", "int")]
    public async Task LMG024_public_field_of_a_record(string args, string result)
    {
        const string Records = "public sealed class Holder { public int Count { get; set; } public int Extra; } "
            + "public sealed class Inner { public string Name = \"\"; } public sealed record Summary(string Name, Inner Inner);";

        var diagnostics = await Analyze(Model, Operations(Records, Function("Op", args, result)));

        diagnostics.Should().Equal(["LMG024:" + (args == "NoArgs" ? result : args)]);
    }

    [Fact]
    public async Task LMG024_not_reported_for_static_or_non_public_fields_of_a_record()
    {
        const string Records = "public sealed class Holder { public static int Shared; public const int Max = 3; private int _count; internal int Hidden; "
            + "public int Count { get => _count; set => _count = value; } }";

        var diagnostics = await Analyze(Model, Operations(Records, Function("Op", "Holder", "Holder")));

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG023_and_LMG024_are_not_configurable()
    {
        var all = await AnalyzeDiagnostics(Model, Operations("public sealed record Holder(int Count, Product Product);", Function("Op", "NoArgs", "Holder")));

        all.Should().ContainSingle().Subject.Descriptor.CustomTags.Should().Contain(WellKnownDiagnosticTags.NotConfigurable);
        new Analyzers.OperationAnalyzer().SupportedDiagnostics.Single(d => d.Id == "LMG024").CustomTags.Should().Contain(WellKnownDiagnosticTags.NotConfigurable);
    }

    [Fact]
    public async Task LMG023_is_reported_despite_pragma()
    {
        var diagnostics = await Analyze(Model, "#pragma warning disable LMG023\n" + Operations("public sealed record Holder(int Count, Product Product);", Function("Op", "NoArgs", "Holder")));

        // A NotConfigurable diagnostic ignores #pragma; the generator does not trust the diagnostic either way.
        diagnostics.Should().Equal(["LMG023:Holder"]);
    }

    [Fact]
    public async Task LMG030_operation_in_a_project_without_a_marked_context()
    {
        var diagnostics = await Analyze(Model.Replace("[ApiContext]", string.Empty), Operations(Function("Op", "NoArgs", "int")));

        diagnostics.Should().Equal(["LMG030:Op"]);
    }

    [Fact]
    public async Task LMG030_not_reported_for_a_class_that_cannot_be_registered()
    {
        var diagnostics = await Analyze(Model.Replace("[ApiContext]", string.Empty), Operations("public abstract class Op : IFunction<NoArgs, int> { public int Invoke(NoArgs args, FunctionContext context) => 0; }"));

        diagnostics.Should().Equal(["LMG026:Op"]);
    }

    [Fact]
    public async Task LMG031_unbound_and_set_bound_with_the_same_method_name()
    {
        // ArchiveProductsAsync(ArchiveArgs args, ct) and ArchiveProductsAsync(ArchiveArgs args, entities = null, ct): a call with args alone is ambiguous.
        var diagnostics = await Analyze(Model, Operations(
            "public sealed record ArchiveArgs(int Days);",
            Action("ArchiveProducts", "ArchiveArgs", "int"),
            CollectionAction("Archive", "Product", "ArchiveArgs", "int")));

        diagnostics.Should().Equal(["LMG031:ArchiveProducts", "LMG031:Archive"]);
    }

    [Fact]
    public async Task LMG031_optional_parameter_ambiguity()
    {
        // ArchiveProductsAsync(ct) against ArchiveProductsAsync(entities = null, ct): a call without arguments is ambiguous.
        var diagnostics = await AnalyzeDiagnostics(Model, Operations(
            Action("ArchiveProducts", "NoArgs", "int"),
            CollectionAction("Archive", "Product", "NoArgs", "int")));

        diagnostics.Select(static d => d.Id + ":" + d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)).Should().Equal(
        [
            "LMG031:'ArchiveProducts' and 'Archive' both get the in-process method 'ArchiveProductsAsync'; rename one with [OperationName]",
            "LMG031:'Archive' and 'ArchiveProducts' both get the in-process method 'ArchiveProductsAsync'; rename one with [OperationName]",
        ]);
    }

    [Fact]
    public async Task LMG031_composable_functions_with_identical_signatures()
    {
        // Both would be CheapProducts(CheapArgs args); the generated code compiles only because neither is written.
        var diagnostics = await Analyze(Model, Operations(
            "public sealed record CheapArgs(double Below);",
            Function("CheapProducts", "CheapArgs", "IQueryable<Product>"),
            "public sealed class Cheap : ICollectionFunction<Product, CheapArgs, IQueryable<Product>> { public IQueryable<Product> Invoke(IQueryable<Product> entities, CheapArgs args, FunctionContext context) => entities; }"));

        diagnostics.Should().Equal(["LMG031:CheapProducts", "LMG031:Cheap"]);
    }

    [Fact]
    public async Task LMG031_not_reported_for_distinct_shapes()
    {
        // ArchiveProductAsync(ArchiveArgs args, ct) against ArchiveProductAsync(object key, ArchiveArgs args, ct); and
        // ArchiveCategoriesAsync(ArchiveArgs args, ct) against ArchiveCategoriesAsync(OtherArgs args, entities = null, ct).
        var diagnostics = await Analyze(Model, Operations(
            "public sealed record ArchiveArgs(int Days); public sealed record OtherArgs(int Count);",
            Action("ArchiveProduct", "ArchiveArgs", "int"),
            "[OperationName(\"Archive\")] public sealed class ArchiveOne : IBoundAction<Product, ArchiveArgs, int> { public ValueTask<ApiResult<int>> InvokeAsync(Product entity, ArchiveArgs args, ActionContext context, System.Threading.CancellationToken cancellationToken) => default; }",
            Action("ArchiveCategories", "ArchiveArgs", "int"),
            "[OperationName(\"Archive\")] " + CollectionAction("ArchiveAll", "Category", "OtherArgs", "int")));

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG031_not_reported_for_entity_bound_and_collection_bound_with_the_same_method_name()
    {
        // With the set named Product, Archive bound to the entity and ArchiveProduct bound to the set (which already ends
        // with the set's name) are both ArchiveProductAsync, as (object key, ArchiveArgs args, ct) and (OtherArgs args, entities = null, ct).
        var model = Model.Replace("DbSet<Product> Products =>", "DbSet<Product> Product =>", StringComparison.Ordinal);
        var diagnostics = await Analyze(model, Operations(
            "public sealed record ArchiveArgs(int Days); public sealed record OtherArgs(int Count);",
            "[OperationName(\"Archive\")] public sealed class ArchiveOne : IBoundAction<Product, ArchiveArgs, int> { public ValueTask<ApiResult<int>> InvokeAsync(Product entity, ArchiveArgs args, ActionContext context, System.Threading.CancellationToken cancellationToken) => default; }",
            "[OperationName(\"ArchiveProduct\")] " + CollectionAction("ArchiveAll", "Product", "OtherArgs", "int")));

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG031_not_reported_for_composable_functions_with_distinct_parameter_types()
    {
        // CheapProduct(object key, EntityArgs args) bound to the entity against CheapProduct(UnboundArgs args).
        var diagnostics = await Analyze(Model, Operations(
            "public sealed record EntityArgs(double Below); public sealed record UnboundArgs(double Above);",
            "[OperationName(\"Cheap\")] public sealed class CheapOne : IBoundFunction<Product, EntityArgs, IQueryable<Product>> { public IQueryable<Product> Invoke(Product entity, EntityArgs args, FunctionContext context) => null!; }",
            Function("CheapProduct", "UnboundArgs", "IQueryable<Product>")));

        diagnostics.Should().BeEmpty();
    }

    [Theory]
    [InlineData("public sealed record Args(DateTime When);", "Args", "int")]
    [InlineData("public sealed record Args(List<int> Values);", "Args", "int")]
    [InlineData("public sealed record Args(IReadOnlyList<int[]> Values);", "Args", "int")]
    [InlineData("public sealed record Args(object Value);", "Args", "int")]
    [InlineData("public sealed record Args(uint Value);", "Args", "int")]
    [InlineData("[Flags] public enum Shade { None = 0, Red = 1 } public sealed record Args(Shade Shade);", "Args", "int")]
    [InlineData("public sealed record Wrapper<T>(T Value); public sealed record Args(Wrapper<int> Value);", "Args", "int")]
    [InlineData("public sealed record Wrapper<T>(T Value);", "NoArgs", "Wrapper<int>")]
    [InlineData("public sealed record Inner { private Inner() { } public int X { get; init; } } public sealed record Args(Inner Inner);", "Args", "int")]
    [InlineData("", "NoArgs", "DateTime")]
    [InlineData("", "NoArgs", "System.Linq.IQueryable<string>")]
    [InlineData("", "NoArgs", "Dictionary<string, int>")]
    public async Task LMG024_parameter_or_result_type_the_adapters_cannot_carry(string declarations, string args, string result)
    {
        var diagnostics = await Analyze(Model, Operations(declarations, Function("Op", args, result)));

        diagnostics.Should().Equal(["LMG024:" + (args == "NoArgs" ? result : args)]);
    }

    [Fact]
    public async Task LMG024_not_reported_for_supported_types()
    {
        const string Records = "public enum Shade { Red, Green } "
            + "public sealed record Point(double X, double Y); "
            + "public sealed record Args(string Name, bool Flag, byte B, short S, int I, long L, float F, double D, decimal M, Guid G, DateTimeOffset At, "
            + "DateOnly Day, TimeOnly Time, TimeSpan Span, byte[] Bytes, int? Maybe, string? Note, Shade Shade, Shade? NoShade, IReadOnlyList<int> Numbers, "
            + "Point[] Points, IReadOnlyList<Point>? MorePoints) { public int Extra { get; set; } public DateTime Computed => DateTime.UnixEpoch; }";

        var diagnostics = await Analyze(Model, Operations(
            Records,
            Function("A", "Args", "Point"),
            Function("B", "NoArgs", "Product"),
            Function("C", "NoArgs", "Product?"),
            Function("D", "NoArgs", "IReadOnlyList<Product>"),
            Function("E", "NoArgs", "Product[]"),
            Function("F", "NoArgs", "System.Linq.IQueryable<Product>"),
            Function("G", "NoArgs", "IReadOnlyList<Shade>"),
            Action("H", "Args", "NoResult")));

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG024_not_reported_for_records_in_a_namespace_below_the_library()
    {
        // Only the library's own namespace is the library's; LittleMonkeyGene.Samples.Shop is the user's.
        const string Source = "namespace LittleMonkeyGene.Samples.Shop { public sealed record Args(double Max); public sealed record Stats(int Count); "
            + "public sealed class Op : IFunction<Args, Stats> { public Stats Invoke(Args args, FunctionContext context) => default!; } }";

        var diagnostics = await Analyze(Model, Source);

        diagnostics.Should().BeEmpty();
        Run(Model, Source).Generated.Should().Contain(g => g.Contains("ResultCheckedAtCompileTime()", StringComparison.Ordinal));
    }

    [Fact]
    public async Task LMG024_reported_for_a_record_in_the_library_namespace_itself()
    {
        // The library's own namespace stays the library's: a record declared in it is not described.
        var diagnostics = await Analyze(Model, "namespace LittleMonkeyGene { public sealed record LibraryArgs(double Max); }", Operations(Function("Op", "LittleMonkeyGene.LibraryArgs", "int")));

        diagnostics.Should().Equal(["LMG024:LittleMonkeyGene.LibraryArgs"]);
    }

    [Fact]
    public async Task LMG025_bound_type_is_not_an_entity()
    {
        var diagnostics = await Analyze(Model, Operations("public class Other { }", BoundFunction("Op", "Other", "NoArgs", "int")));

        diagnostics.Should().Equal(["LMG025:Op"]);
    }

    [Fact]
    public async Task LMG025_entity_types_of_two_marked_contexts()
    {
        var diagnostics = await Analyze(Model, Zoo, Operations(BoundFunction("Op", "Product", "NoArgs", "Zoo.Animal")));

        diagnostics.Should().Equal(["LMG025:Op"]);
    }

    // LMG025 and IForContext
    [Fact]
    public async Task LMG025_an_operation_spanning_two_contexts_without_the_marker()
    {
        var messages = await Messages(SharedSupplier, ProductAnimals(string.Empty));

        messages.Should().Equal("LMG025: 'ProductAnimals' is bound to 'Product' and returns 'Animal', entities of different marked contexts, so it is not registered");
    }

    [Fact]
    public async Task LMG025_an_operation_spanning_two_contexts_limited_to_one()
    {
        var messages = await Messages(SharedSupplier, ProductAnimals(", IForContext<ShopContext>"));

        messages.Should().Equal("LMG025: 'ProductAnimals' returns 'Animal', which is not an entity of ShopContext, the context it is limited to, so it is not registered");
    }

    [Fact]
    public async Task LMG025_an_operation_limited_to_a_context_whose_entity_types_it_names_none_of()
    {
        var messages = await Messages(SharedSupplier, AnimalCount("IForContext<ShopContext>"));

        messages.Should().Equal("LMG025: 'AnimalCount' is bound to 'Animal', which is not an entity of ShopContext, the context it is limited to, so it is not registered");
    }

    [Fact]
    public async Task LMG025_an_unbound_operation_limited_to_a_context_whose_entity_types_it_names_none_of()
    {
        var messages = await Messages(SharedSupplier, "public sealed class AllAnimals : IFunction<NoArgs, System.Linq.IQueryable<Animal>>, IForContext<ShopContext> { public System.Linq.IQueryable<Animal> Invoke(NoArgs args, FunctionContext context) => context.Query.Set<Animal>(); }");

        messages.Should().Equal("LMG025: 'AllAnimals' returns 'Animal', which is not an entity of ShopContext, the context it is limited to, so it is not registered");
    }

    [Fact]
    public async Task LMG025_names_every_context_the_operation_is_limited_to_in_the_order_the_marker_lists_them()
    {
        var messages = await Messages(SharedSupplier, StoreWithProducts, AnimalCount("IForContext<StoreContext>, IForContext<ShopContext>"));

        messages.Should().Equal("LMG025: 'AnimalCount' is bound to 'Animal', which is not an entity of StoreContext or ShopContext, the contexts it is limited to, so it is not registered");
    }

    [Fact]
    public async Task No_LMG025_when_one_of_the_named_contexts_gets_the_operation()
    {
        var diagnostics = await Analyze(
            SharedSupplier,
            "public sealed class ProductCount : IBoundFunction<Product, NoArgs, int>, IForContext<ShopContext>, IForContext<ZooContext> { public int Invoke(Product entity, NoArgs args, FunctionContext context) => 1; }");

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task No_LMG025_for_an_operation_over_the_shared_type_limited_to_one_context()
    {
        var diagnostics = await Analyze(
            SharedSupplier,
            "public sealed class Score : IBoundFunction<Supplier, NoArgs, int>, IForContext<ZooContext> { public int Invoke(Supplier entity, NoArgs args, FunctionContext context) => 1; }");

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG041_not_LMG025_for_an_operation_whose_marker_names_only_an_undeclared_context()
    {
        var diagnostics = await Analyze(
            SharedSupplier,
            OtherContext,
            AnimalCount("IForContext<OtherContext>"));

        diagnostics.Should().Equal("LMG041:AnimalCount");
    }

    // LMG041
    [Fact]
    public async Task LMG041_a_hook_a_caller_context_class_and_an_operation_naming_a_context_the_project_does_not_declare()
    {
        var messages = await Messages(Model, "namespace Shop { " + OtherContext + " " + LimitedToOther + " }");

        messages.Should().Equal(
            "LMG041: 'OtherCheck' implements IForContext<OtherContext>, but this project does not declare 'OtherContext'; declare it with [ApiContext] or [ApiContext<OtherContext>], or remove the marker",
            "LMG041: 'OtherTenant' implements IForContext<OtherContext>, but this project does not declare 'OtherContext'; declare it with [ApiContext] or [ApiContext<OtherContext>], or remove the marker",
            "LMG041: 'OtherCount' implements IForContext<OtherContext>, but this project does not declare 'OtherContext'; declare it with [ApiContext] or [ApiContext<OtherContext>], or remove the marker");
    }

    [Fact]
    public async Task No_LMG041_in_a_hook_library_that_declares_no_context()
    {
        var diagnostics = await Analyze(
            "namespace Shop { public class Product { public int Id { get; set; } } " + OtherContext + " " + LimitedToOther + " }");

        // An operation is never registered from a project without a context (LMG030), marker or not.
        diagnostics.Should().Equal("LMG030:OtherCount");
    }

    [Fact]
    public async Task No_LMG041_for_a_context_declared_by_an_api_class()
    {
        const string Check = "namespace Contoso.Api { public sealed class ItemCheck : IValidate<Contoso.Data.Item>, IForContext<Contoso.Data.InventoryContext> { "
            + "public ValueTask<HookResult> Validate(Contoso.Data.Item item, WriteContext<Contoso.Data.Item> context) => HookResult.Continue; } }";

        var diagnostics = await AnalyzeWithReferences([InventoryLibrary()], InventoryApi, Check);

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG041_once_at_the_abstract_base_class_that_carries_the_marker()
    {
        const string Classes = "namespace Shop { " + OtherContext + " public abstract class OtherBase : IForContext<OtherContext> { } "
            + "public sealed class OtherCheck : OtherBase, IValidate<Product> { " + ValidateProduct + " } }";

        var diagnostics = await Analyze(Model, Classes);

        diagnostics.Should().Equal("LMG041:OtherBase");
    }

    [Fact]
    public async Task LMG041_once_at_the_interface_that_carries_the_marker()
    {
        const string Classes = "namespace Shop { " + OtherContext + " public interface IOther : IForContext<OtherContext> { } "
            + "public sealed class OtherCheck : IOther, IValidate<Product> { " + ValidateProduct + " } }";

        var diagnostics = await Analyze(Model, Classes);

        diagnostics.Should().Equal("LMG041:IOther");
    }

    [Fact]
    public async Task LMG041_for_a_context_marked_in_a_referenced_library_but_not_declared_by_this_project()
    {
        const string Lib = "namespace Lib { public class Thing { public int Id { get; set; } } "
            + "[ApiContext] public class LibContext : DbContext { public LibContext(DbContextOptions<LibContext> options) : base(options) { } public DbSet<Thing> Things => Set<Thing>(); } }";
        var library = BuildLibrary("Lib", generate: false, [], Lib).Reference;

        var diagnostics = await AnalyzeWithReferences(
            [library],
            Model,
            "namespace Shop { public sealed class LibCheck : IValidate<Product>, IForContext<Lib.LibContext> { " + ValidateProduct + " } }");

        diagnostics.Should().Equal("LMG041:LibCheck");
    }

    // LMG001, LMG009 and LMG038 per context
    [Fact]
    public async Task LMG001_a_hook_limited_to_a_context_that_does_not_expose_its_type()
    {
        var messages = await Messages(SharedSupplier, AnimalCheck("Animal", "IForContext<ShopContext>"));

        messages.Should().Equal("LMG001: 'AnimalCheck' is a hook for 'Animal', which is not an entity set of a marked context in this project, nor a base type or interface of one");
    }

    [Theory]
    [InlineData("Animal", "IForContext<ZooContext>")]
    [InlineData("Supplier", "IForContext<ShopContext>")]
    [InlineData("ITenantOwned", "IForContext<ShopContext>")]
    [InlineData("Animal", "IForContext<ShopContext>, IForContext<ZooContext>")]
    public async Task No_LMG001_for_a_hook_limited_to_a_context_with_its_type(string type, string markers)
    {
        var diagnostics = await Analyze(SharedSupplier, AnimalCheck(type, markers));

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG038_not_LMG001_for_a_query_source_limited_to_a_context_that_does_not_expose_its_type()
    {
        var messages = await Messages(
            SharedSupplier,
            "public sealed class AnimalSource : IQuerySource<Animal>, IForContext<ShopContext> { public System.Linq.IQueryable<Animal> Source(ReadContext context) => context.DbContext.Set<Animal>(); }");

        messages.Should().Equal("LMG038: 'AnimalSource' implements IQuerySource<Animal>, which is not an exposed entity; a query source applies only to the entity type itself");
    }

    [Fact]
    public async Task LMG009_a_hook_limited_to_a_context_with_the_entity_its_type_derives_from()
    {
        var messages = await Messages(SharedSupplier, "public class Lion : Animal { }", AnimalCheck("Lion", "IForContext<ZooContext>"));

        messages.Should().Equal("LMG009: 'AnimalCheck' in assembly 'Sample' implements IValidate for 'Lion', a type derived from an entity; it is not applied to a 'Lion' reached through the set of the entity it derives from, only filters are");
    }

    [Fact]
    public async Task LMG001_not_LMG009_for_a_derived_type_of_another_contexts_entity()
    {
        var diagnostics = await Analyze(SharedSupplier, "public class Lion : Animal { }", AnimalCheck("Lion", "IForContext<ShopContext>"));

        diagnostics.Should().Equal("LMG001:AnimalCheck");
    }

    [Fact]
    public async Task LMG041_only_for_a_hook_whose_marker_names_only_an_undeclared_context()
    {
        var diagnostics = await Analyze(SharedSupplier, OtherContext, AnimalCheck("Animal", "IForContext<OtherContext>"));

        diagnostics.Should().Equal("LMG041:AnimalCheck");
    }

    // LMG017, LMG020, LMG021 and LMG036 per context
    [Fact]
    public async Task LMG017_asks_only_a_chain_of_a_context_the_required_class_is_limited_to()
    {
        var diagnostics = await Analyze(SharedSupplier, TwoChains(", IForContext<ShopContext>"));

        diagnostics.Should().Equal("LMG017:shopApi.For(user).Query<Product>().ToListAsync()");
    }

    [Fact]
    public async Task LMG017_asks_a_chain_of_every_context_without_the_marker()
    {
        var diagnostics = await Analyze(SharedSupplier, TwoChains(string.Empty));

        diagnostics.Should().Equal("LMG017:zooApi.For(user).Query<Animal>().ToListAsync()", "LMG017:shopApi.For(user).Query<Product>().ToListAsync()");
    }

    [Fact]
    public async Task No_LMG020_for_two_operations_of_one_name_limited_to_different_contexts()
    {
        var diagnostics = await Analyze(SharedSupplier, Totals(", IForContext<ShopContext>", ", IForContext<ZooContext>"));

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG020_for_two_operations_of_one_name_without_the_marker()
    {
        var diagnostics = await Analyze(SharedSupplier, Totals(string.Empty, string.Empty));

        diagnostics.Should().Equal("LMG020:Total", "LMG020:ZooTotal");
    }

    [Fact]
    public async Task LMG020_for_two_operations_of_one_name_that_meet_in_a_context()
    {
        var diagnostics = await Analyze(SharedSupplier, Totals(string.Empty, ", IForContext<ZooContext>"));

        diagnostics.Should().Equal("LMG020:Total", "LMG020:ZooTotal");
    }

    [Fact]
    public async Task No_LMG021_for_an_operation_named_like_a_set_of_a_context_it_is_not_limited_to()
    {
        var diagnostics = await Analyze(SharedSupplier, AnimalsOperation(", IForContext<ShopContext>"));

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG021_for_an_operation_named_like_a_set_without_the_marker()
    {
        var messages = await Messages(SharedSupplier, AnimalsOperation(string.Empty));

        messages.Should().Equal("LMG021: The operation name 'Animals' of 'Op' collides with the entity set 'Animals'; rename it with [OperationName]");
    }

    [Fact]
    public async Task No_LMG036_for_one_source_per_context()
    {
        var diagnostics = await Analyze(SharedSupplier, SupplierSource("ShopSuppliers", ", IForContext<ShopContext>"), SupplierSource("ZooSuppliers", ", IForContext<ZooContext>"));

        diagnostics.Should().BeEmpty();
    }

    [Theory]
    [InlineData(", IForContext<ShopContext>", ", IForContext<ShopContext>")]
    [InlineData("", ", IForContext<ZooContext>")]
    [InlineData("", "")]
    public async Task LMG036_once_at_each_of_two_sources_that_meet_in_a_context(string first, string second)
    {
        var diagnostics = await AnalyzeDiagnostics(SharedSupplier, SupplierSource("ShopSuppliers", first), SupplierSource("ZooSuppliers", second));

        // Two sources without the marker meet in both contexts and are still reported once each.
        diagnostics.Select(static d => d.Id + ":" + d.Location.SourceTree!.GetText().ToString(d.Location.SourceSpan)).Should().BeEquivalentTo(
            "LMG036:ShopSuppliers", "LMG036:ZooSuppliers");
        diagnostics.Select(Message).Distinct().Should().Equal(
            "LMG036: 'Supplier' has more than one IQuerySource: 'ShopSuppliers', 'ZooSuppliers'; an entity has at most one source");
    }

    [Fact]
    public async Task LMG025_with_one_context_keeps_its_reason()
    {
        var messages = await Messages(Model, Operations("public class Other { }", BoundFunction("Op", "Other", "NoArgs", "int")));

        messages.Should().Equal("LMG025: 'Op' is bound to 'Other', which is not an entity set of a marked context in this project, so it is not registered");
    }

    [Theory]
    [InlineData("public class Op : IFunction<NoArgs, int> { public int Invoke(NoArgs args, FunctionContext context) => 0; }", "Op")]
    [InlineData("public abstract class Op : IFunction<NoArgs, int> { public int Invoke(NoArgs args, FunctionContext context) => 0; }", "Op")]
    [InlineData("public sealed class Op<T> : IFunction<NoArgs, int> { public int Invoke(NoArgs args, FunctionContext context) => 0; }", "Op")]
    [InlineData("public struct Op : IFunction<NoArgs, int> { public int Invoke(NoArgs args, FunctionContext context) => 0; }", "Op")]
    [InlineData("public static class Outer { private sealed class Op : IFunction<NoArgs, int> { public int Invoke(NoArgs args, FunctionContext context) => 0; } }", "Op")]
    [InlineData("public sealed class Op : IFunction<NoArgs, int> { private Op() { } public int Invoke(NoArgs args, FunctionContext context) => 0; }", "Op")]
    [InlineData("public sealed class Op : IFunction<NoArgs, int>, IFunction<NoArgs, long> { int IFunction<NoArgs, int>.Invoke(NoArgs args, FunctionContext context) => 0; long IFunction<NoArgs, long>.Invoke(NoArgs args, FunctionContext context) => 0; }", "Op")]
    public async Task LMG026_operation_class_cannot_be_registered(string declaration, string span)
    {
        var diagnostics = await Analyze(Model, Operations(declaration));

        diagnostics.Should().Equal(["LMG026:" + span]);
    }

    /// <summary>
    /// Pins the reason each analyzer gives for a class that generated code cannot wire, worded for its rule.
    /// </summary>
    [Theory]
    [InlineData("public struct Bad : IFilter<Product> { " + Filter + " }", "LMG005: 'Bad' implements a hook interface but is a struct; a hook must be a non-abstract, non-generic class")]
    [InlineData("public class Outer { private class Bad : IFilter<Product> { " + Filter + " } }", "LMG010: 'Bad' implements a hook interface but generated code cannot name it; make it and the types it is nested in internal or public, and not file-local")]
    public async Task Hook_class_that_cannot_be_wired_gets_its_reason(string declaration, string expected)
    {
        var messages = await Messages(Model, "namespace Shop { " + declaration + " }");

        messages.Should().Equal([expected]);
    }

    /// <summary>
    /// A static class cannot implement an interface (CS0714), so these sources do not compile and the analyzer diagnostics
    /// are read separately. The rule lives in <c>Wiring.cs</c>: a class gets the first fault the analyzer has wording for,
    /// and static has none.
    /// </summary>
    [Theory]
    [InlineData("public static class Bad : IFilter<Product> { }", new string[0])]
    [InlineData("public static class Bad<T> : IFilter<Product> { }", new string[0])]
    public async Task Static_hook_class_gets_the_first_reason_the_analyzer_has_words_for(string declaration, string[] expected)
    {
        var sources = new[] { Model, "namespace Shop { " + declaration + " }" };

        Compile(sources).GetDiagnostics(TestContext.Current.CancellationToken).Select(static d => d.Id).Should().Contain("CS0714");
        var diagnostics = await AnalyzeWithGeneratorDiagnostics([], sources);
        diagnostics.Where(static d => d.Id.StartsWith("LMG", StringComparison.Ordinal)).Select(Message).Should().Equal(expected);
    }

    [Fact]
    public async Task Private_struct_hook_gets_LMG005_and_LMG010()
    {
        var messages = await Messages(Model, "namespace Shop { public class Outer { private struct Bad : IFilter<Product> { " + Filter + " } } }");

        messages.Should().Equal(
        [
            "LMG005: 'Bad' implements a hook interface but is a struct; a hook must be a non-abstract, non-generic class",
            "LMG010: 'Bad' implements a hook interface but generated code cannot name it; make it and the types it is nested in internal or public, and not file-local",
        ]);
    }

    [Fact]
    public async Task Hook_in_a_generated_code_file_gets_its_reason()
    {
        // The generator wires a class in a generated-code file as any other, so the analyzers check it there too.
        var diagnostics = await AnalyzeDiagnostics(("Model.cs", Model), ("Bad.g.cs", "namespace Shop { public struct Bad : IFilter<Product> { " + Filter + " } }"));

        var diagnostic = diagnostics.Should().ContainSingle().Subject;
        $"{diagnostic.Location.SourceTree!.FilePath} {diagnostic.Location.SourceTree.GetText(TestContext.Current.CancellationToken).ToString(diagnostic.Location.SourceSpan)}".Should().Be("Bad.g.cs Bad");
        Message(diagnostic).Should().Be("LMG005: 'Bad' implements a hook interface but is a struct; a hook must be a non-abstract, non-generic class");
    }

    [Fact]
    public async Task Scope_in_a_generated_code_file_is_checked()
    {
        var diagnostics = await Analyze(("Model.cs", Model), ("Scoped.g.cs", Scoped("scope.AtRoot().Except<Category>(c => c.Products);")));

        diagnostics.Should().Equal(["LMG004:Scope"]);
    }

    [Fact]
    public async Task Operation_in_a_generated_code_file_is_checked()
    {
        var diagnostics = await AnalyzeDiagnostics(
            ("Model.cs", Model),
            ("Op.g.cs", Operations("public abstract class Op : IFunction<NoArgs, int> { public int Invoke(NoArgs args, FunctionContext context) => 0; }")));

        diagnostics.Should().ContainSingle().Subject.Should().Match<Diagnostic>(
            static d => d.Id == "LMG026"
                && d.Location.SourceTree!.FilePath == "Op.g.cs"
                && d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)
                    == "'Op' implements an operation interface but is abstract; an operation must be a sealed, non-generic class with a public constructor that generated code can name, implementing one operation interface");
    }

    [Fact]
    public async Task Caller_context_in_a_generated_code_file_is_checked()
    {
        var diagnostics = await AnalyzeDiagnostics(
            ("Model.cs", Model),
            ("Caller.g.cs", Caller("public struct TenantContext : ICallerContext<Tenant>")));

        diagnostics.Should().ContainSingle().Subject.Should().Match<Diagnostic>(
            static d => d.Id == "LMG013"
                && d.Location.SourceTree!.FilePath == "Caller.g.cs"
                && d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)
                    == "'TenantContext' implements ICallerContext but is a struct, so it is not registered; a caller context must be a non-abstract, non-generic class that generated code can name");
    }

    [Fact]
    public async Task ConfigureApi_context_in_a_generated_code_file_is_checked()
    {
        var model = Model.Replace("public class ShopContext : DbContext", "public class ShopContext : DbContext, IConfigureApi<OtherDb>", StringComparison.Ordinal)
            .Replace(
                "public DbSet<Product> Products => Set<Product>();",
                "public DbSet<Product> Products => Set<Product>();\n        public static void ConfigureApi(ApiConfiguration<OtherDb> api) { }",
                StringComparison.Ordinal);

        var diagnostics = await AnalyzeDiagnostics(
            ("ShopContext.g.cs", model),
            ("Other.cs", "namespace Shop { public class OtherDb : DbContext { } }"));

        diagnostics.Should().ContainSingle().Subject.Should().Match<Diagnostic>(
            static d => d.Id == "LMG037"
                && d.Location.SourceTree!.FilePath == "ShopContext.g.cs"
                && d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)
                    == "'ShopContext' declares the API of 'ShopContext' but implements IConfigureApi<OtherDb>; implement IConfigureApi<ShopContext> so its ConfigureApi applies");
    }

    [Fact]
    public async Task Migration_designer_file_gets_no_diagnostic()
    {
        // The files EF Core writes for a migration and the model snapshot: the designer file and the snapshot are
        // generated code, which the analyzers now check, and neither declares a class the generator wires.
        const string Up = """
            using Microsoft.EntityFrameworkCore.Migrations;

            namespace Shop.Migrations
            {
                public partial class Init : Migration
                {
                    protected override void Up(MigrationBuilder migrationBuilder)
                        => migrationBuilder.CreateTable(
                            name: "Products",
                            columns: table => new { Id = table.Column<int>(nullable: false), Name = table.Column<string>(nullable: false) },
                            constraints: table => table.PrimaryKey("PK_Products", x => x.Id));

                    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable(name: "Products");
                }
            }
            """;
        const string TargetModel = """
            modelBuilder.Entity("Shop.Product", b =>
            {
                b.Property<int>("Id").ValueGeneratedOnAdd();
                b.Property<string>("Name").IsRequired();
                b.Property<int>("CategoryId");
                b.HasKey("Id");
                b.HasIndex("CategoryId");
                b.ToTable("Products");
            });
            modelBuilder.Entity("Shop.Product", b => b.HasOne("Shop.Category", "Category").WithMany("Products").HasForeignKey("CategoryId"));
            """;
        const string Designer = "// <auto-generated />\n"
            + "using Microsoft.EntityFrameworkCore.Infrastructure;\nusing Microsoft.EntityFrameworkCore.Migrations;\n"
            + "namespace Shop.Migrations { [DbContext(typeof(ShopContext))] [Migration(\"1_Init\")] partial class Init { "
            + "protected override void BuildTargetModel(ModelBuilder modelBuilder) { " + TargetModel + " } } }";
        const string Snapshot = "// <auto-generated />\n"
            + "using Microsoft.EntityFrameworkCore.Infrastructure;\n"
            + "namespace Shop.Migrations { [DbContext(typeof(ShopContext))] partial class ShopContextModelSnapshot : ModelSnapshot { "
            + "protected override void BuildModel(ModelBuilder modelBuilder) { " + TargetModel + " } } }";

        var diagnostics = await Analyze(
            ("Model.cs", Model),
            ("Migrations/1_Init.cs", Up),
            ("Migrations/1_Init.Designer.cs", Designer),
            ("Migrations/ShopContextModelSnapshot.cs", Snapshot));

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task Internal_hook_in_a_project_whose_context_is_in_a_generated_code_file_gets_no_LMG034()
    {
        // The generator wires the hook locally, as it does with the context in a plain file.
        const string Context = "namespace Shop { public class Thing { public int Id { get; set; } } [ApiContext] public class ThingContext : DbContext { "
            + "public ThingContext(DbContextOptions<ThingContext> options) : base(options) { } public DbSet<Thing> Things => Set<Thing>(); } }";

        var diagnostics = await Analyze(
            ("ThingContext.g.cs", Context),
            ("Hook.cs", "namespace Shop { internal sealed class ThingFilter : IFilter<Thing> { public Expression<Func<Thing, bool>> Filter(ReadContext context) => t => true; } }"));

        diagnostics.Should().BeEmpty();
    }

    /// <summary>
    /// Pins the one reason the caller context analyzer gives: the first that applies.
    /// </summary>
    [Theory]
    [InlineData("public struct TenantContext : ICallerContext<Tenant> { " + Apply + " }", "a struct")]
    [InlineData("public class Outer { private class TenantContext : ICallerContext<Tenant> { " + Apply + " } }", "not nameable by generated code (private, protected or file-local)")]
    [InlineData("public class Outer { private struct TenantContext : ICallerContext<Tenant> { " + Apply + " } }", "a struct")]
    public async Task Caller_context_that_cannot_be_wired_gets_its_first_reason(string declaration, string reason)
    {
        var messages = await Messages(Model, "namespace Shop { " + TenantType + " " + declaration + " }");

        messages.Should().Equal(
            [$"LMG013: 'TenantContext' implements ICallerContext but is {reason}, so it is not registered; a caller context must be a non-abstract, non-generic class that generated code can name"]);
    }

    /// <summary>
    /// Pins the one reason the operation analyzer gives: the first that applies.
    /// </summary>
    [Theory]
    [InlineData("public struct Op : IFunction<NoArgs, int> { public int Invoke(NoArgs args, FunctionContext context) => 0; }", "is a struct")]
    [InlineData("public abstract class Op : IFunction<NoArgs, int> { public int Invoke(NoArgs args, FunctionContext context) => 0; }", "is abstract")]
    [InlineData("public sealed class Op<T> : IFunction<NoArgs, int> { public int Invoke(NoArgs args, FunctionContext context) => 0; }", "is generic")]
    [InlineData("public class Outer { private sealed class Op : IFunction<NoArgs, int> { public int Invoke(NoArgs args, FunctionContext context) => 0; } }", "is private, protected or file-local, or nested in such a type, so generated code cannot name it")]
    [InlineData("public class Outer { private struct Op : IFunction<NoArgs, int> { public int Invoke(NoArgs args, FunctionContext context) => 0; } }", "is a struct")]
    public async Task Operation_class_that_cannot_be_wired_gets_its_first_reason(string declaration, string reason)
    {
        var messages = await Messages(Model, Operations(declaration));

        messages.Should().Equal(
            [$"LMG026: 'Op' implements an operation interface but {reason}; an operation must be a sealed, non-generic class with a public constructor that generated code can name, implementing one operation interface"]);
    }

    [Theory]
    [InlineData("IApi<ShopContext> api")]
    [InlineData("ApiCaller<ShopContext> caller")]
    [InlineData("IDbContextFactory<ShopContext> factory")]
    public async Task LMG027_operation_takes_the_api_or_a_context_factory(string parameter)
    {
        var diagnostics = await Analyze(Model, Operations("public sealed class Op(" + parameter + ") : IFunction<NoArgs, int> { public int Invoke(NoArgs args, FunctionContext context) => 0; }"));

        diagnostics.Should().Equal(["LMG027:" + parameter]);
    }

    [Fact]
    public async Task LMG027_not_reported_for_hooks()
    {
        var diagnostics = await Analyze(Model, "namespace Shop { public sealed class H(IApi<ShopContext> api, IDbContextFactory<ShopContext> factory) : IFilter<Product> { " + Filter + " } }");

        diagnostics.Should().BeEmpty();
    }

    [Theory]
    [InlineData("int", "public int Invoke(NoArgs args, FunctionContext context) => context.Query.Set<Product>().Count(p => p.Category.Name == \"x\");", "p.Category")]
    [InlineData("int", "public int Invoke(NoArgs args, FunctionContext context) => context.Query.Set<Category>().Where(c => c.Name != \"\").Select(c => c.Products.Count).First();", "c.Products")]
    [InlineData("int", "public int Invoke(NoArgs args, FunctionContext context) => context.Query.Set<Category>().Select(c => c.Products.Where(p => p.Price > 1).Count()).First();", "c.Products")]
    public async Task LMG028_navigation_inside_a_lambda_over_ctx_Query(string result, string body, string span)
    {
        var diagnostics = await Analyze(Model, Operations("public sealed class Op : IFunction<NoArgs, " + result + "> { " + body + " }"));

        diagnostics.Should().Equal(["LMG028:" + span]);
    }

    [Fact]
    public async Task LMG028_reported_inside_a_lambda_nested_in_a_lambda_over_ctx_Query()
    {
        var diagnostics = await Analyze(Model, Operations(
            "public sealed class Op : IFunction<NoArgs, int> { public int Invoke(NoArgs args, FunctionContext context) "
            + "=> context.Query.Set<Category>().Select(c => c.Products.Where(p => p.Category.Id > 0).Count()).First(); }"));

        diagnostics.Should().Equal(["LMG028:c.Products", "LMG028:p.Category"]);
    }

    [Fact]
    public async Task LMG028_navigation_inside_a_lambda_over_ctx_Query_SetAsync()
    {
        var diagnostics = await Analyze(Model, Operations(
            "public sealed class Op : IAsyncFunction<NoArgs, int> { public async ValueTask<int> InvokeAsync(NoArgs args, FunctionContext context, System.Threading.CancellationToken cancellationToken) "
            + "=> (await context.Query.SetAsync<Product>(cancellationToken)).Count(p => p.Category.Name == \"x\"); }"));

        diagnostics.Should().Equal(["LMG028:p.Category"]);
    }

    [Theory]
    [InlineData("{ context.Api.Query<Product>().Where(p => p.Category.Name == \"x\"); return 0; }")]
    [InlineData("=> context.Query.Set<Product>().Count(p => p.Price > 1 && p.CategoryId > 0);")]
    public async Task LMG028_not_reported_over_ctx_Api(string body)
    {
        var diagnostics = await Analyze(Model, Operations("public sealed class Op : IFunction<NoArgs, int> { public int Invoke(NoArgs args, FunctionContext context) " + body + " }"));

        diagnostics.Should().BeEmpty();
    }

    [Theory]
    [InlineData("Holder.Db.Products.Count()", "Holder.Db.Products")]
    [InlineData("Holder.Db.Set<Product>().Count()", "Holder.Db.Set<Product>()")]
    public async Task LMG029_function_uses_a_DbSet(string expression, string span)
    {
        var diagnostics = await Analyze(Model, Operations(
            "public static class Holder { public static ShopContext Db = null!; }",
            "public sealed class Op : IFunction<NoArgs, int> { public int Invoke(NoArgs args, FunctionContext context) => " + expression + "; }"));

        diagnostics.Should().Equal(["LMG029:" + span]);
    }

    [Fact]
    public async Task LMG029_not_reported_for_actions_using_ctx_Db()
    {
        var diagnostics = await Analyze(Model, Operations(
            "public sealed class Op : IAction<NoArgs, int> { public ValueTask<ApiResult<int>> InvokeAsync(NoArgs args, ActionContext context, System.Threading.CancellationToken cancellationToken) "
            + "=> new(context.Db.Set<Product>().Count()); }"));

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG001_not_reported_for_IAuthorize_of_an_operation()
    {
        var diagnostics = await Analyze(Model, Operations(
            Function("Op", "NoArgs", "int"),
            "public sealed class OpAuthorizer : IAuthorize<Op> { public ValueTask<HookResult> Authorize(AuthorizeContext context) => HookResult.Continue; }"));

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG007_reported_for_an_operation_with_the_operation_wording()
    {
        var all = await AnalyzeDiagnostics(Model, Operations("public sealed class Op(ShopContext db) : IFunction<NoArgs, int> { public int Invoke(NoArgs args, FunctionContext context) => 0; }"));

        all.Select(d => d.Id).Should().Equal(["LMG007"]);
        all[0].GetMessage().Should().Be("'Op' takes a database context in its constructor; operations must use the database context of their unit through the operation context, such as 'context.Query' or an action's 'context.Db'; an injected 'ShopContext' may be a different instance, outside the operation's transaction");
    }

    [Fact]
    public async Task LMG012_reported_for_an_operation_with_the_operation_wording()
    {
        var all = await AnalyzeDiagnostics(Model, Operations("public sealed class Op(IServiceProvider services) : IFunction<NoArgs, int> { public int Invoke(NoArgs args, FunctionContext context) => 0; }"));

        all.Select(d => d.Id).Should().Equal(["LMG012"]);
        all[0].GetMessage().Should().Be("'Op' takes a service provider in its constructor; take the services the operation uses as constructor parameters instead");
    }

    [Fact]
    public async Task Operation_that_is_also_a_hook_reports_constructor_problems_once_with_the_operation_wording()
    {
        var all = await AnalyzeDiagnostics(Model, Operations("public sealed class Op(IServiceProvider services) : IFunction<NoArgs, int>, IFilter<Product> { public int Invoke(NoArgs args, FunctionContext context) => 0; " + Filter + " }"));

        all.Should().ContainSingle().Subject.GetMessage().Should().Contain("the services the operation uses");
    }

    /// <summary>
    /// Every operation class the generator leaves out must be reported: the generated code does not register it, and
    /// an analyzer names it.
    /// </summary>
    [Theory]
    [InlineData("public struct Op : IFunction<NoArgs, int> { public int Invoke(NoArgs args, FunctionContext context) => 0; }", "LMG026:Op")]
    [InlineData("public abstract class Op : IFunction<NoArgs, int> { public int Invoke(NoArgs args, FunctionContext context) => 0; }", "LMG026:Op")]
    [InlineData("public sealed class Op<T> : IFunction<NoArgs, int> { public int Invoke(NoArgs args, FunctionContext context) => 0; }", "LMG026:Op")]
    [InlineData("public static class Outer { private sealed class Op : IFunction<NoArgs, int> { public int Invoke(NoArgs args, FunctionContext context) => 0; } }", "LMG026:Op")]
    [InlineData("public sealed class Op : IFunction<NoArgs, int>, IFunction<NoArgs, long> { int IFunction<NoArgs, int>.Invoke(NoArgs args, FunctionContext context) => 0; long IFunction<NoArgs, long>.Invoke(NoArgs args, FunctionContext context) => 0; }", "LMG026:Op")]
    [InlineData("public sealed class Op : IFunction<int, int> { public int Invoke(int args, FunctionContext context) => 0; }", "LMG024:int")]
    [InlineData("public sealed class Op : IFunction<int[], int> { public int Invoke(int[] args, FunctionContext context) => 0; }", "LMG024:int[]")]
    [InlineData("public sealed record Wrapper<T>(T Value); public sealed class Op : IFunction<Wrapper<int>, int> { public int Invoke(Wrapper<int> args, FunctionContext context) => 0; }", "LMG024:Wrapper<int>")]
    [InlineData("public record struct Args(int X); public sealed class Op : IFunction<Args, int> { public int Invoke(Args args, FunctionContext context) => 0; }", "LMG024:Args")]
    [InlineData("public sealed class Args { private Args() { } public int X { get; init; } } public sealed class Op : IFunction<Args, int> { public int Invoke(Args args, FunctionContext context) => 0; }", "LMG024:Args")]
    [InlineData("public abstract record Args(int X); public sealed class Op : IFunction<Args, int> { public int Invoke(Args args, FunctionContext context) => 0; }", "LMG024:Args")]
    [InlineData("public class Other { } public sealed class Op : IBoundFunction<Other, NoArgs, int> { public int Invoke(Other entity, NoArgs args, FunctionContext context) => 0; }", "LMG025:Op")]
    [InlineData("public sealed class Op : IBoundFunction<Product, NoArgs, Zoo.Animal> { public Zoo.Animal Invoke(Product entity, NoArgs args, FunctionContext context) => null!; }", "LMG025:Op")]
    public async Task Every_operation_the_generator_skips_is_reported(string declaration, string expected)
    {
        var source = Operations(declaration);

        Run(Model, Zoo, source).Generated.Should().NotContain(g => g.Contains("TryAddScoped<global::Shop.Op", StringComparison.Ordinal) || g.Contains("TryAddScoped<global::Shop.Outer.Op", StringComparison.Ordinal));
        (await Analyze(Model, Zoo, source)).Should().Contain(expected);
    }

    [Theory]
    [InlineData(".Hide(db => db.Set<Product>())", "db => db.Set<Product>()")]
    [InlineData(".NestedOnly(db => Detached.Products)", "db => Detached.Products")]
    [InlineData(".Hide<Product>(p => p.Category.Products)", "p => p.Category.Products")]
    [InlineData(".Hide<Product>(p => p.Name.Length)", "p => p.Name.Length")]
    [InlineData(".Hide<Product>(p => p)", "p => p")]
    [InlineData(".Hide(db => (DbSet<Product>)db.Products)", "db => (DbSet<Product>)db.Products")]
    [InlineData(".Hide<Product>(p => (object)(long)p.TenantId)", "p => (object)(long)p.TenantId")]
    [InlineData(".Hide<Box>(b => b.Value)", "b => b.Value")]
    [InlineData(".Hide<Product>(p => ((Product)p).Name)", "p => ((Product)p).Name")]
    public async Task LMG032_lambda_that_is_not_a_plain_property(string call, string lambda)
    {
        var diagnostics = await Analyze(Configured(call), ConfigureHelpers);

        diagnostics.Should().Equal(["LMG032:" + lambda]);
    }

    [Fact]
    public async Task LMG032_message_names_the_lambda()
    {
        var diagnostics = await AnalyzeDiagnostics(Configured(".Hide<Product>(p => p.Category.Products)"));

        diagnostics.Should().ContainSingle().Subject.GetMessage(System.Globalization.CultureInfo.InvariantCulture).Should().Be(
            "'p => p.Category.Products' is not a property of the context or entity; ConfigureApi accepts only plain property access");
    }

    [Fact]
    public async Task LMG032_not_reported_for_plain_property_access()
    {
        // A cast to object is the one conversion the core accepts; parentheses and '!' leave no trace in the expression.
        var diagnostics = await Analyze(Configured(
            ".Hide(db => db.Categories).NestedOnly(db => (db.Products)).Hide<Product>(p => p.Price)"
            + ".Hide<Category>(c => (object)c.Products).Hide<Product>(p => p.Category!).Hide<Product>((Product p) => (object?)(p.TenantId))"));

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG033_navigation_to_a_type_without_a_set()
    {
        var diagnostics = await AnalyzeDiagnostics(WithSetlessNavigations(), SetlessTypes);

        diagnostics.Select(static d => d.Id + ":" + d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)).Should().Equal(
        [
            "LMG033:Navigation 'Product.Maker' leads to 'Supplier', which has no DbSet; add the DbSet or hide the navigation in ConfigureApi",
            "LMG033:Navigation 'Product.Tags' leads to 'Tag', which has no DbSet; add the DbSet or hide the navigation in ConfigureApi",
        ]);
        (await Analyze(WithSetlessNavigations(), SetlessTypes)).Should().Equal(["LMG033:ShopContext", "LMG033:ShopContext"]);
    }

    [Fact]
    public async Task LMG033_not_reported_for_a_navigation_hidden_in_ConfigureApi()
    {
        var diagnostics = await Navigations033(Configured(".Hide<Product>(p => p.Maker)", WithSetlessNavigations()), SetlessTypes);

        diagnostics.Should().Equal(["Product.Tags"]);
    }

    [Fact]
    public async Task LMG033_not_reported_for_navigations_hidden_in_an_explicit_ConfigureApi()
    {
        var model = WithSetlessNavigations()
            .Replace("public class ShopContext : DbContext", "public class ShopContext : DbContext, IConfigureApi<ShopContext>", StringComparison.Ordinal)
            .Replace(
                "public DbSet<Product> Products => Set<Product>();",
                "public DbSet<Product> Products => Set<Product>();\n        static void IConfigureApi<ShopContext>.ConfigureApi(ApiConfiguration<ShopContext> api) { api.Hide<Product>(p => p.Maker); api.Hide<Product>(p => p.Tags); }",
                StringComparison.Ordinal);

        var diagnostics = await Analyze(model, SetlessTypes);

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG033_reads_ConfigureApi_in_a_base_class()
    {
        var model = WithSetlessNavigations().Replace("public class ShopContext : DbContext", "public class ShopContext : ConfiguredBase", StringComparison.Ordinal);
        const string Base = "namespace Shop { public class ConfiguredBase : DbContext, IConfigureApi<ShopContext> { public ConfiguredBase(DbContextOptions options) : base(options) { } "
            + "public static void ConfigureApi(ApiConfiguration<ShopContext> api) => api.Hide<Product>(p => p.Maker).Hide<Product>(p => p.Tags); } }";

        var diagnostics = await Analyze(model, SetlessTypes, Base);

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG033_reads_local_functions_and_lambdas_in_ConfigureApi()
    {
        const string Configure = "public DbSet<Product> Products => Set<Product>();\n        public static void ConfigureApi(ApiConfiguration<ShopContext> api) "
            + "{ HideMaker(); Action hideTags = () => api.Hide<Product>(p => p.Tags); hideTags(); void HideMaker() => api.Hide<Product>(p => p.Maker); }";
        var model = WithSetlessNavigations()
            .Replace("public class ShopContext : DbContext", "public class ShopContext : DbContext, IConfigureApi<ShopContext>", StringComparison.Ordinal)
            .Replace("public DbSet<Product> Products => Set<Product>();", Configure, StringComparison.Ordinal);

        var diagnostics = await Analyze(model, SetlessTypes);

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG033_navigation_on_a_base_entity_hidden_through_the_base_type_and_to_a_derived_type_without_a_set()
    {
        // Animal.Vet is hidden through Hide<Animal>, written with a cast to object, which hides Dog.Vet as well.
        // Kennel.Resident leads to Puppy, which has no set of its own though it derives from Dog, which has one: the
        // generator registers navigations to the exact types of the sets only, so it is reported.
        const string Farm = """
            namespace Farm
            {
                public class Vet { public int Id { get; set; } }
                public class Animal { public int Id { get; set; } public Vet? Vet { get; set; } }
                public class Dog : Animal { }
                public class Puppy : Dog { }
                public class Kennel { public int Id { get; set; } public Puppy? Resident { get; set; } }

                [ApiContext]
                public class FarmContext : DbContext, IConfigureApi<FarmContext>
                {
                    public FarmContext(DbContextOptions<FarmContext> options) : base(options) { }
                    public DbSet<Animal> Animals => Set<Animal>();
                    public DbSet<Dog> Dogs => Set<Dog>();
                    public DbSet<Kennel> Kennels => Set<Kennel>();
                    public static void ConfigureApi(ApiConfiguration<FarmContext> api) => api.Hide<Animal>(a => (object?)a.Vet);
                }
            }
            """;

        (await Navigations033(Farm)).Should().Equal(["Kennel.Resident"]);
        (await Navigations033(Farm.Replace("=> api.Hide<Animal>(a => (object?)a.Vet);", "{ }", StringComparison.Ordinal))).Should().Equal(["Animal.Vet", "Dog.Vet", "Kennel.Resident"]);
        (await Navigations033(Farm.Replace("Hide<Animal>", "Hide<Dog>", StringComparison.Ordinal))).Should().Equal(["Animal.Vet", "Kennel.Resident"]);
        (await Navigations033(Farm.Replace("a => (object?)a.Vet);", "a => (object?)a.Vet).Hide<Kennel>(k => k.Resident);", StringComparison.Ordinal))).Should().BeEmpty();
    }

    [Fact]
    public async Task LMG033_not_reported_for_navigations_of_a_hidden_set()
    {
        var diagnostics = await Analyze(Configured(".Hide(db => db.Products)", WithSetlessNavigations()), SetlessTypes);

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG033_reported_when_hidden_outside_ConfigureApi()
    {
        // Only the calls in ConfigureApi run when the model is built.
        var model = WithSetlessNavigations().Replace(
            "public DbSet<Product> Products => Set<Product>();",
            "public DbSet<Product> Products => Set<Product>();\n        public static void Elsewhere(ApiConfiguration<ShopContext> api) => api.Hide<Product>(p => p.Maker).Hide<Product>(p => p.Tags);",
            StringComparison.Ordinal);

        var diagnostics = await Navigations033(model, SetlessTypes);

        diagnostics.Should().Equal(["Product.Maker", "Product.Tags"]);
    }

    [Fact]
    public async Task LMG033_not_reported_without_a_marked_context()
    {
        var diagnostics = await Analyze(WithSetlessNavigations().Replace("[ApiContext]", string.Empty, StringComparison.Ordinal), SetlessTypes);

        diagnostics.Should().NotContain(d => d.StartsWith("LMG033", StringComparison.Ordinal));
    }

    [Fact]
    public async Task LMG033_not_reported_for_properties_that_are_not_navigations()
    {
        const string Members = "public Category Category { get; set; } = null!;\n"
            + "        public List<string> Labels { get; set; } = new();\n"
            + "        public Uri? Site { get; set; }\n"
            + "        public byte[] Photo { get; set; } = [];\n"
            + "        public List<DateTime> Dates { get; set; } = new();\n"
            + "        public ITenantOwned? Owner { get; set; }\n"
            + "        public Address Address { get; set; } = null!;\n"
            + "        [System.ComponentModel.DataAnnotations.Schema.NotMapped] public Supplier Ignored { get; set; } = null!;\n"
            + "        internal Supplier Internal { get; set; } = null!;";
        var model = Model.Replace("public Category Category { get; set; } = null!;", Members, StringComparison.Ordinal);

        var diagnostics = await Analyze(model, SetlessTypes, "namespace Shop { [Owned] public class Address { public string Street { get; set; } = \"\"; } }");

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task LMG037_base_class_implements_ConfigureApi_for_itself()
    {
        var model = Model.Replace("public class ShopContext : DbContext", "public class ShopContext : AppDb", StringComparison.Ordinal);

        var diagnostics = await AnalyzeDiagnostics(model, ConfiguredFor("AppDb"));

        diagnostics.Where(static d => d.Id == "LMG037").Select(static d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)).Should().Equal(
            "'ShopContext' declares the API of 'ShopContext' but implements IConfigureApi<AppDb>; implement IConfigureApi<ShopContext> so its ConfigureApi applies");
        (await Analyze(model, ConfiguredFor("AppDb"))).Should().Contain("LMG037:ShopContext");
    }

    [Fact]
    public async Task LMG037_context_implements_ConfigureApi_for_another_context()
    {
        var model = Model.Replace("public class ShopContext : DbContext", "public class ShopContext : DbContext, IConfigureApi<OtherDb>", StringComparison.Ordinal)
            .Replace(
                "public DbSet<Product> Products => Set<Product>();",
                "public DbSet<Product> Products => Set<Product>();\n        public static void ConfigureApi(ApiConfiguration<OtherDb> api) { }",
                StringComparison.Ordinal);

        var diagnostics = await Analyze(model, "namespace Shop { public class OtherDb : DbContext { } }");

        diagnostics.Should().Equal(["LMG037:ShopContext"]);
    }

    [Fact]
    public async Task LMG037_reported_beside_the_context_own_implementation()
    {
        // The base's ConfigureApi is ignored even when the context has its own, so what it hides would be exposed.
        var model = Configured(".Hide(db => db.Categories)")
            .Replace("public class ShopContext : DbContext,", "public class ShopContext : AppDb,", StringComparison.Ordinal);

        var diagnostics = await Analyze(model, ConfiguredFor("AppDb"));

        diagnostics.Should().Equal(["LMG037:ShopContext"]);
    }

    [Fact]
    public async Task LMG037_not_reported_for_the_context_itself_or_an_unmarked_context()
    {
        var own = await Analyze(Configured(".Hide(db => db.Categories)"));
        var throughBase = await Analyze(
            Model.Replace("public class ShopContext : DbContext", "public class ShopContext : AppDb", StringComparison.Ordinal),
            ConfiguredFor("ShopContext"));
        var unmarked = await Analyze(
            Model.Replace("public class ShopContext : DbContext", "public class ShopContext : AppDb", StringComparison.Ordinal).Replace("[ApiContext]", string.Empty, StringComparison.Ordinal),
            ConfiguredFor("AppDb"));

        own.Should().BeEmpty();
        throughBase.Should().BeEmpty();
        unmarked.Should().NotContain(static d => d.StartsWith("LMG037", StringComparison.Ordinal));
    }

    // The API-class form
    [Fact]
    public async Task An_internal_hook_in_a_project_with_an_api_class_gets_no_LMG034()
    {
        var diagnostics = await AnalyzeWithReferences([InventoryLibrary()], InventoryApi, ItemCheck("internal"));

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task An_internal_hook_in_a_project_with_a_record_api_class_gets_LMG042_only()
    {
        // The record is a declaration, so the project is a context project; the record gets its own error, LMG042.
        var diagnostics = await AnalyzeWithReferences(
            [InventoryLibrary()],
            "namespace Contoso.Api { [ApiContext<Contoso.Data.InventoryContext>] public sealed record InventoryApi; }",
            ItemCheck("internal"));

        diagnostics.Should().Equal("LMG042:InventoryApi");
    }

    [Fact]
    public async Task A_hook_on_an_entity_of_a_context_declared_by_an_api_class_gets_no_LMG001()
    {
        var diagnostics = await AnalyzeWithReferences([InventoryLibrary()], InventoryApi, ItemCheck("public"));

        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task A_hook_on_a_type_that_is_no_entity_of_it_still_gets_LMG001()
    {
        const string Check = "namespace Contoso.Api { public sealed class TextCheck : IValidate<string> { "
            + "public ValueTask<HookResult> Validate(string item, WriteContext<string> context) => HookResult.Continue; } }";

        var diagnostics = await AnalyzeDiagnosticsWithReferences([InventoryLibrary()], InventoryApi, Check);

        diagnostics.Select(Message).Should().Equal(
            "LMG001: 'TextCheck' is a hook for 'String', which is not an entity set of a marked context in this project, nor a base type or interface of one");
    }

    [Fact]
    public async Task A_hook_for_a_context_declared_twice_is_not_compared_with_it()
    {
        // Neither declaration gets generated code, so the hierarchy has no context to compare the hook with.
        var diagnostics = await AnalyzeWithReferences(
            [InventoryLibrary()],
            InventoryApi,
            "namespace Contoso.Api { [ApiContext<Contoso.Data.InventoryContext>] public static class SecondApi { } }",
            ItemCheck("public"));

        diagnostics.Should().Equal("LMG042:InventoryApi", "LMG042:SecondApi");
    }

    [Fact]
    public async Task An_api_class_configuring_another_context_gets_LMG037()
    {
        const string Api = "namespace Contoso.Api { public class OtherContext : DbContext { } "
            + "[ApiContext<Contoso.Data.InventoryContext>] public sealed class InventoryApi : IConfigureApi<OtherContext> { public static void ConfigureApi(ApiConfiguration<OtherContext> api) { } } }";

        var diagnostics = await AnalyzeDiagnosticsWithReferences([InventoryLibrary()], Api);

        diagnostics.Select(Message).Should().Equal(
            "LMG037: 'InventoryApi' declares the API of 'InventoryContext' but implements IConfigureApi<OtherContext>; implement IConfigureApi<InventoryContext> so its ConfigureApi applies");
        (await AnalyzeWithReferences([InventoryLibrary()], Api)).Should().Equal("LMG037:InventoryApi");
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task A_context_still_configuring_itself_under_an_api_class_gets_LMG037(bool inReference, bool apiAlsoConfigures)
    {
        var data = InventoryData.Replace(
            "public class InventoryContext : DbContext\n    {",
            "public class InventoryContext : DbContext, IConfigureApi<InventoryContext>\n    {\n        public static void ConfigureApi(ApiConfiguration<InventoryContext> api) { }",
            StringComparison.Ordinal);
        data.Should().Contain("IConfigureApi<InventoryContext>");
        var api = apiAlsoConfigures
            ? "namespace Contoso.Api { [ApiContext<Contoso.Data.InventoryContext>] public sealed class InventoryApi : IConfigureApi<Contoso.Data.InventoryContext> { "
                + "public static void ConfigureApi(ApiConfiguration<Contoso.Data.InventoryContext> api) { } } }"
            : InventoryApi;
        MetadataReference[] references = inReference ? [BuildLibrary("Data", generate: false, [], data).Reference] : [];
        string[] sources = inReference ? [api] : [data, api];

        var diagnostics = await AnalyzeDiagnosticsWithReferences(references, sources);

        diagnostics.Select(Message).Should().Equal(
            "LMG037: 'InventoryContext' implements IConfigureApi<InventoryContext>, but 'InventoryApi' declares its API, so that ConfigureApi is not called and what it hides would be exposed; implement IConfigureApi<InventoryContext> on 'InventoryApi' and remove it from 'InventoryContext'");
        (await AnalyzeWithReferences(references, sources)).Should().Equal("LMG037:InventoryApi");
    }

    [Fact]
    public async Task LMG033_reads_ConfigureApi_of_the_api_class()
    {
        var data = InventoryData.Replace(
            "public class Secret { public int Id { get; set; } }",
            "public class Secret { public int Id { get; set; } public Supplier Maker { get; set; } = null!; } public class Supplier { public int Id { get; set; } }",
            StringComparison.Ordinal);
        data = data.Replace("internal DbSet<Secret> Secrets", "public DbSet<Secret> Secrets", StringComparison.Ordinal);
        data.Should().Contain("Maker").And.Contain("public DbSet<Secret>");
        var library = BuildLibrary("Data", generate: false, [], data).Reference;
        static string Api(string body)
            => "namespace Contoso.Api { [ApiContext<Contoso.Data.InventoryContext>] public sealed class InventoryApi : IConfigureApi<Contoso.Data.InventoryContext> { "
                + "public static void ConfigureApi(ApiConfiguration<Contoso.Data.InventoryContext> api) { " + body + " } } }";

        var hidden = await AnalyzeWithReferences([library], Api("api.Hide<Contoso.Data.Secret>(s => s.Maker);"));
        var shown = await AnalyzeDiagnosticsWithReferences([library], Api(string.Empty));

        hidden.Should().BeEmpty();
        shown.Select(Message).Should().Equal(
            "LMG033: Navigation 'Secret.Maker' leads to 'Supplier', which has no DbSet; add the DbSet or hide the navigation in ConfigureApi");
        (await AnalyzeWithReferences([library], Api(string.Empty))).Should().Equal("LMG033:InventoryApi");
    }

    [Fact]
    public async Task A_generic_api_class_gets_LMG011()
    {
        var diagnostics = await AnalyzeDiagnosticsWithReferences(
            [InventoryLibrary()],
            "namespace Contoso.Api { [ApiContext<Contoso.Data.InventoryContext>] public static class InventoryApi<T> { } }");

        diagnostics.Select(Message).Should().Equal(
            "LMG011: 'InventoryApi' is marked with [ApiContext<InventoryContext>] but is generic; no API wiring is generated for it");
    }

    [Fact]
    public async Task A_private_nested_api_class_gets_LMG019()
    {
        var diagnostics = await AnalyzeDiagnosticsWithReferences(
            [InventoryLibrary()],
            "namespace Contoso.Api { public class Outer { [ApiContext<Contoso.Data.InventoryContext>] private static class InventoryApi { } } }");

        diagnostics.Select(Message).Should().Equal(
            "LMG019: 'InventoryApi' is marked with [ApiContext<InventoryContext>] but is private, protected or file-local, or nested in such a type; no API wiring is generated for it");
    }

    [Fact]
    public async Task A_convention_method_on_an_api_class_gets_LMG008()
    {
        var diagnostics = await AnalyzeWithReferences(
            [InventoryLibrary()],
            "namespace Contoso.Api { [ApiContext<Contoso.Data.InventoryContext>] public static class InventoryApi { public static void OnFilterItems() { } } }");

        diagnostics.Should().Equal("LMG008:OnFilterItems");
    }

    [Fact]
    public async Task A_caller_chain_against_a_context_declared_by_an_api_class_gets_LMG017()
    {
        const string Expression = "api.For(user).Query<Contoso.Data.Item>().ToListAsync()";
        var source = "namespace Contoso.Api { " + TenantType + " public sealed class TenantContext : ICallerContext<Tenant> { " + Apply + " } "
            + "public class Use { public async Task M(IApi<Contoso.Data.InventoryContext> api, System.Security.Claims.ClaimsPrincipal user) { await " + Expression + "; } } }";

        var diagnostics = await AnalyzeWithReferences([InventoryLibrary()], InventoryApi, source);

        diagnostics.Should().Equal($"LMG017:{Expression}");
    }

    // LMG042
    [Theory]
    [InlineData(
        "namespace Shop { [ApiContext] public class ShopContext : DbContext { public DbSet<Thing> Things => Set<Thing>(); } [ApiContext<ShopContext>] public static class ShopApi { } }",
        "'ShopApi', 'ShopContext'",
        new[] { "ShopContext", "ShopApi" })]
    [InlineData(
        "namespace Shop { public class ShopContext : DbContext { public DbSet<Thing> Things => Set<Thing>(); } [ApiContext<ShopContext>] public static class ShopApi { } [ApiContext<ShopContext>] public static class OtherShopApi { } }",
        "'OtherShopApi', 'ShopApi'",
        new[] { "ShopApi", "OtherShopApi" })]
    [InlineData(
        "namespace Shop { [ApiContext, ApiContext<ShopContext>] public class ShopContext : DbContext { public DbSet<Thing> Things => Set<Thing>(); } }",
        "'ShopContext'",
        new[] { "ShopContext" })]
    public async Task LMG042_a_context_declared_twice(string declarations, string declaredBy, string[] locations)
    {
        var diagnostics = await AnalyzeDiagnostics(ThingSource, declarations, ThirdContext);

        diagnostics.Select(Message).Should().Equal(locations.Select(_ =>
            $"LMG042: 'ShopContext' is declared more than once: by {declaredBy}; declare a context once, with [ApiContext] on the context or [ApiContext<ShopContext>] on one class"));
        (await Analyze(ThingSource, declarations, ThirdContext)).Should().Equal(locations.Select(static l => "LMG042:" + l));
    }

    [Fact]
    public async Task LMG042_an_api_class_for_a_context_marked_in_its_own_assembly()
    {
        var data = BuildLibrary("Data", generate: true, [], InventoryData.Replace("public class InventoryContext", "[ApiContext] public class InventoryContext", StringComparison.Ordinal)).Reference;

        var diagnostics = await AnalyzeDiagnosticsWithReferences([data], InventoryApi, ThirdContext);

        diagnostics.Select(Message).Should().Equal(
            "LMG042: 'InventoryContext' is marked [ApiContext] in assembly 'Data', which declares it there; remove [ApiContext<InventoryContext>] from 'InventoryApi', or [ApiContext] from the context");
        (await AnalyzeWithReferences([data], InventoryApi, ThirdContext)).Should().Equal("LMG042:InventoryApi");
    }

    [Fact]
    public async Task LMG042_a_record_api_class()
    {
        const string Api = "namespace Contoso.Api { [ApiContext<Contoso.Data.InventoryContext>] public sealed record InventoryApi; }";

        var diagnostics = await AnalyzeDiagnosticsWithReferences([InventoryLibrary()], Api);

        diagnostics.Select(Message).Should().Equal(
            "LMG042: 'InventoryApi' is a record; declare the context with [ApiContext<InventoryContext>] on a class");
        (await AnalyzeWithReferences([InventoryLibrary()], Api)).Should().Equal("LMG042:InventoryApi");
    }

    [Fact]
    public async Task LMG042_an_api_class_that_is_a_context()
    {
        const string Context = "namespace Shop { [ApiContext<ShopContext>] public class ShopContext : DbContext { public DbSet<Thing> Things => Set<Thing>(); } }";

        var diagnostics = await AnalyzeDiagnostics(ThingSource, Context);

        diagnostics.Select(Message).Should().Equal(
            "LMG042: 'ShopContext' is a database context; put [ApiContext] on it, or [ApiContext<ShopContext>] on a class that is not a context");
        (await Analyze(ThingSource, Context)).Should().Equal("LMG042:ShopContext");
    }

    [Fact]
    public async Task LMG042_a_context_of_another_assembly_that_is_not_public()
    {
        var data = InternalsVisibleData(InventoryData.Replace("public class InventoryContext", "internal class InventoryContext", StringComparison.Ordinal));

        var diagnostics = await AnalyzeDiagnosticsWithReferences([data], InventoryApi);

        diagnostics.Select(Message).Should().Equal(
            "LMG042: 'InventoryContext' in assembly 'Data' is not public; a context declared by an API class in another assembly must be public, as must its entity types; make it public, or put [ApiContext] on the context in its own project");
        (await AnalyzeWithReferences([data], InventoryApi)).Should().Equal("LMG042:InventoryApi");
    }

    [Fact]
    public async Task LMG042_an_entity_type_of_another_assembly_that_is_not_public()
    {
        var data = InternalsVisibleData(InventoryData.Replace("public class Secret", "internal class Secret", StringComparison.Ordinal));

        var diagnostics = await AnalyzeDiagnosticsWithReferences([data], InventoryApi);

        diagnostics.Select(Message).Should().Equal(
            "LMG042: 'Secret' of 'InventoryContext' is not public; a context declared by an API class in another assembly exposes public entity types only; make it public");
        (await AnalyzeWithReferences([data], InventoryApi)).Should().Equal("LMG042:InventoryApi");
    }

    [Theory]
    [InlineData("ShopContextApi")]
    [InlineData("ShopContextGraphQL")]
    public async Task LMG042_a_generated_class_named_as_the_api_class(string name)
    {
        var declarations = "namespace Shop { public class ShopContext : DbContext { public DbSet<Thing> Things => Set<Thing>(); } [ApiContext<ShopContext>] public static class " + name + " { } }";

        var diagnostics = await AnalyzeDiagnostics(ThingSource, declarations, ThirdContext);

        diagnostics.Select(Message).Should().Equal(
            $"LMG042: The generated class '{name}' of 'ShopContext' would have the name of '{name}'; rename '{name}' or move the declaration to another namespace");
        (await Analyze(ThingSource, declarations, ThirdContext)).Should().Equal("LMG042:" + name);
    }

    [Fact]
    public async Task LMG042_two_contexts_whose_generated_classes_take_one_name()
    {
        const string Declarations = "namespace A { public class ShopContext : DbContext { public DbSet<Shop.Thing> Things => Set<Shop.Thing>(); } } "
            + "namespace B { public class ShopContext : DbContext { public DbSet<Shop.Thing> Things => Set<Shop.Thing>(); } } "
            + "namespace Api { [ApiContext<A.ShopContext>] public static class AApi { } [ApiContext<B.ShopContext>] public static class BApi { } }";

        var diagnostics = await AnalyzeDiagnostics(ThingSource, Declarations, ThirdContext);

        diagnostics.Select(Message).Should().Equal(
            "LMG042: The generated class 'ShopContextApi' of 'A.ShopContext' would have the name of the class generated for 'B.ShopContext'; rename 'B.ShopContext' or move the declaration to another namespace",
            "LMG042: The generated class 'ShopContextApi' of 'B.ShopContext' would have the name of the class generated for 'A.ShopContext'; rename 'A.ShopContext' or move the declaration to another namespace");
        (await Analyze(ThingSource, Declarations, ThirdContext)).Should().Equal("LMG042:AApi", "LMG042:BApi");
    }

    [Fact]
    public async Task LMG042_a_generated_class_named_as_another_declaration()
    {
        const string Declarations = "namespace Data { [ApiContext] public class B : DbContext { public DbSet<Shop.Thing> Things => Set<Shop.Thing>(); } "
            + "public class B2 : DbContext { public DbSet<Shop.Thing> Things => Set<Shop.Thing>(); } [ApiContext<B2>] public static class BApi { } }";

        var diagnostics = await AnalyzeDiagnostics(ThingSource, Declarations, ThirdContext);

        diagnostics.Select(Message).Should().Equal(
            "LMG042: The generated class 'BApi' of 'B' would have the name of 'BApi'; rename 'BApi' or move the declaration to another namespace");
        (await Analyze(ThingSource, Declarations, ThirdContext)).Should().Equal("LMG042:B");
    }

    [Fact]
    public async Task LMG042_a_generated_class_named_as_an_existing_class()
    {
        const string Declarations = "namespace Data { public class A : DbContext { public DbSet<Shop.Thing> Things => Set<Shop.Thing>(); } } "
            + "namespace Api { public class AApi { } [ApiContext<Data.A>] public static class Declaration { } }";

        var diagnostics = await AnalyzeDiagnostics(ThingSource, Declarations, ThirdContext);

        diagnostics.Select(Message).Should().Equal(
            "LMG042: The generated class 'AApi' of 'A' would have the name of 'AApi'; rename 'AApi' or move the declaration to another namespace");
        (await Analyze(ThingSource, Declarations, ThirdContext)).Should().Equal("LMG042:Declaration");
    }

    [Fact]
    public async Task The_generated_classes_and_a_partial_class_that_extends_one_get_no_LMG042()
    {
        // The analyzers see the generated classes, with both adapters present; they must not count as taking a name.
        MetadataReference[] adapters =
        [
            MetadataReference.CreateFromFile(typeof(ODataServiceCollectionExtensions).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(GraphQLApiServiceCollectionExtensions).Assembly.Location),
        ];

        var (diagnostics, output) = await AnalyzeWithGeneratorDiagnostics(
            adapters,
            [],
            ("Model.cs", Model),
            ("Extension.cs", "namespace Shop { public static partial class ShopContextApi { public static int Extra => 1; } }"));

        output.SyntaxTrees.Select(static t => Path.GetFileName(t.FilePath)).Should().Contain(["Shop.ShopContextApi.g.cs"])
            .And.Contain(static n => n.EndsWith("OData.g.cs", StringComparison.Ordinal))
            .And.Contain(static n => n.EndsWith("GraphQL.g.cs", StringComparison.Ordinal));
        output.GetDiagnostics(TestContext.Current.CancellationToken).Where(static d => d.Severity == DiagnosticSeverity.Error).Should().BeEmpty();
        diagnostics.Select(static d => d.Id).Should().NotContain("LMG042");
    }

    [Fact]
    public async Task LMG042_an_api_class_for_a_closed_generic_context()
    {
        const string Declarations = "namespace Data { public class Tag { public int Id { get; set; } } "
            + "public class TenantDb<T> : DbContext where T : class { public DbSet<T> Items => Set<T>(); } "
            + "[ApiContext<TenantDb<Tag>>] public static class Declaration { } }";

        var diagnostics = await AnalyzeDiagnostics(Declarations, ThirdContext);

        diagnostics.Select(Message).Should().Equal(
            "LMG042: 'Declaration' declares 'TenantDb<Tag>', which is generic or nested in a generic type; no API wiring is generated for a generic context; declare a context without type parameters that derives from it");
        (await Analyze(Declarations, ThirdContext)).Should().Equal("LMG042:Declaration");
    }

    [Fact]
    public async Task LMG042_an_api_class_for_a_context_generated_code_cannot_name()
    {
        const string Declarations = "namespace Data { public class Tag { public int Id { get; set; } } public class Outer { "
            + "private class Ctx : DbContext { public DbSet<Tag> Tags => Set<Tag>(); } [ApiContext<Ctx>] public static class Declaration { } } }";

        var diagnostics = await AnalyzeDiagnostics(Declarations, ThirdContext);

        diagnostics.Select(Message).Should().Equal(
            "LMG042: 'Declaration' declares 'Ctx', which is private, protected or file-local, or nested in such a type; no API wiring is generated for it; make it and the types it is nested in internal or public, and not file-local");
        (await Analyze(Declarations, ThirdContext)).Should().Equal("LMG042:Declaration");
    }

    [Theory]
    [InlineData("string", "CS0311")]
    [InlineData("Missing", "CS0246")]
    [InlineData(null, "CS0122")]
    public async Task Compiler_errors_are_not_repeated_as_LMG042(string? argument, string error)
    {
        // The compiler reports these, so the generator only drops the declaration: one error per fault.
        MetadataReference[] references = argument is null
            ? [BuildLibrary("Data", generate: false, [], InventoryData.Replace("public class InventoryContext", "internal class InventoryContext", StringComparison.Ordinal)).Reference]
            : [];
        var declaration = "namespace Shop { [ApiContext<" + argument + ">] public static class ShopApi { } internal sealed class ThingCheck : IValidate<Thing> { "
            + "public ValueTask<HookResult> Validate(Thing item, WriteContext<Thing> context) => HookResult.Continue; } }";
        string[] sources = argument is null ? [InventoryApi, ItemCheck("internal")] : [ThingSource, declaration];

        var compilerErrors = Compile(sources).AddReferences(references).GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static d => d.Severity == DiagnosticSeverity.Error).Select(static d => d.Id);
        var diagnostics = await AnalyzeWithGeneratorDiagnostics(references, sources);

        compilerErrors.Should().Contain(error);
        diagnostics.Select(static d => d.Id).Should().NotContain(["LMG042", "LMG001", "LMG034"]);
    }

    // The data library of the API-class tests: a context of another assembly that does not reference the generator.
    private static MetadataReference InventoryLibrary()
        => BuildLibrary("Data", generate: false, [], InventoryData).Reference;

    // A data library that grants the API project, which the harness compiles as the assembly Sample, InternalsVisibleTo.
    private static MetadataReference InternalsVisibleData(string source)
        => BuildLibrary("Data", generate: false, [], "[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"Sample\")]\n" + source).Reference;

    // A validator of the data library's Item, in the API project, with the given accessibility.
    private static string ItemCheck(string accessibility)
        => "namespace Contoso.Api { " + accessibility + " sealed class ItemCheck : IValidate<Contoso.Data.Item> { "
            + "public ValueTask<HookResult> Validate(Contoso.Data.Item item, WriteContext<Contoso.Data.Item> context) => HookResult.Continue; } }";

    // A query source class for an entity type, in the given namespace.
    private static string QuerySource(string name, string entity, string ns = "Shop")
        => $"namespace {ns} {{ public sealed class {name} : IQuerySource<{entity}> {{ public System.Linq.IQueryable<{entity}> Source(ReadContext context) => context.DbContext.Set<{entity}>(); }} }}";

    /// <summary>
    /// Returns a base context, <c>AppDb</c>, that implements <c>IConfigureApi</c> for the given type.
    /// </summary>
    private static string ConfiguredFor(string target)
        => "namespace Shop { public class AppDb : DbContext, IConfigureApi<" + target + "> { public AppDb(DbContextOptions options) : base(options) { } "
            + "public static void ConfigureApi(ApiConfiguration<" + target + "> api) { } } }";

    private static string Configured(string chain, string model = Model)
        => model
            .Replace("public class ShopContext : DbContext", "public class ShopContext : DbContext, IConfigureApi<ShopContext>", StringComparison.Ordinal)
            .Replace(
                "public DbSet<Product> Products => Set<Product>();",
                "public DbSet<Product> Products => Set<Product>();\n        public static void ConfigureApi(ApiConfiguration<ShopContext> api) => api" + chain + ";",
                StringComparison.Ordinal);

    /// <summary>
    /// Returns the navigations LMG033 reports, as "Entity.Navigation", in the order reported.
    /// </summary>
    private static async Task<string[]> Navigations033(params string[] sources)
        =>
        [
            .. (await AnalyzeDiagnostics(sources))
                .Where(static d => d.Id == "LMG033")
                .Select(static d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture))
                .Select(static m => m.Substring("Navigation '".Length, m.IndexOf('\'', "Navigation '".Length) - "Navigation '".Length)),
        ];

    private static string WithSetlessNavigations()
        => Model.Replace(
            "public Category Category { get; set; } = null!;",
            "public Category Category { get; set; } = null!;\n        public Supplier Maker { get; set; } = null!;\n        public List<Tag> Tags { get; set; } = new();",
            StringComparison.Ordinal);

    private static async Task<string[]> Messages(params string[] sources)
        => [.. (await AnalyzeDiagnostics(sources)).Select(Message)];

    private static string Message(Diagnostic diagnostic)
        => diagnostic.Id + ": " + diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture);

    private static string Caller(string declaration, string body = Apply)
        => "namespace Shop { " + TenantType + " " + declaration + " { " + body + " } }";

    private static string Chain(string expression, string contextDeclaration = "public sealed class TenantContext : ICallerContext<Tenant> { " + Apply + " }")
        => "namespace Shop { " + TenantType + " " + contextDeclaration + " public class Use { public async Task M(IApi<ShopContext> api, System.Security.Claims.ClaimsPrincipal user) { await " + expression + "; } } }";

    private static string Scoped(string body)
        => "namespace Shop { public class S : IFilter<Product>, IScoped<Product> { public static void Scope(FilterScope<Product> scope) { " + body + " } " + Filter + " } }";

    // An operation over SharedSupplier bound to Shop's Product that returns Zoo's Animal.
    private static string ProductAnimals(string marker)
        => "public sealed class ProductAnimals : IBoundFunction<Product, NoArgs, Animal?>" + marker + " { public Animal? Invoke(Product entity, NoArgs args, FunctionContext context) => null; }";

    // A required caller context class over SharedSupplier, limited by the marker given, and a chain in each context.
    private static string TwoChains(string marker)
        => "namespace Shop { " + TenantType + " public sealed class TenantContext : ICallerContext<Tenant>" + marker + " { " + Apply + " } "
            + "public class Use { public async Task M(IApi<ShopContext> shopApi, IApi<ZooContext> zooApi, System.Security.Claims.ClaimsPrincipal user) { "
            + "await zooApi.For(user).Query<Animal>().ToListAsync(); await shopApi.For(user).Query<Product>().ToListAsync(); } } }";

    // Two unbound operations named Total over SharedSupplier, limited by the markers given.
    private static string Totals(string first, string second)
        => Operations(
            "public sealed class Total : IFunction<NoArgs, int>" + first + " { public int Invoke(NoArgs args, FunctionContext context) => 0; }",
            "[OperationName(\"Total\")] public sealed class ZooTotal : IFunction<NoArgs, int>" + second + " { public int Invoke(NoArgs args, FunctionContext context) => 0; }");

    // An unbound operation named like Zoo's set Animals over SharedSupplier, limited by the marker given.
    private static string AnimalsOperation(string marker)
        => Operations("[OperationName(\"Animals\")] public sealed class Op : IFunction<NoArgs, int>" + marker + " { public int Invoke(NoArgs args, FunctionContext context) => 0; }");

    // A query source for SharedSupplier's Supplier, limited by the marker given.
    private static string SupplierSource(string name, string marker)
        => "public sealed class " + name + " : IQuerySource<Supplier>" + marker + " { public System.Linq.IQueryable<Supplier> Source(ReadContext context) => context.DbContext.Set<Supplier>(); }";

    // A validator over SharedSupplier of the given type, limited by the markers given.
    private static string AnimalCheck(string type, string markers)
        => "public sealed class AnimalCheck : IValidate<" + type + ">, " + markers + " { public ValueTask<HookResult> Validate(" + type + " item, WriteContext<" + type + "> context) => HookResult.Continue; }";

    // An operation over SharedSupplier bound to Zoo's Animal, limited by the markers given.
    private static string AnimalCount(string markers)
        => "public sealed class AnimalCount : IBoundFunction<Animal, NoArgs, int>, " + markers + " { public int Invoke(Animal entity, NoArgs args, FunctionContext context) => 1; }";

    private static string Operations(params string[] declarations)
        => "namespace Shop { using System.Linq; " + string.Join(" ", declarations) + " }";

    private static string Function(string name, string args, string result)
        => $"public sealed class {name} : IFunction<{args}, {result}> {{ public {result} Invoke({args} args, FunctionContext context) => default!; }}";

    private static string BoundFunction(string name, string entity, string args, string result)
        => $"public sealed class {name} : IBoundFunction<{entity}, {args}, {result}> {{ public {result} Invoke({entity} entity, {args} args, FunctionContext context) => default!; }}";

    private static string Action(string name, string args, string result)
        => $"public sealed class {name} : IAction<{args}, {result}> {{ public ValueTask<ApiResult<{result}>> InvokeAsync({args} args, ActionContext context, System.Threading.CancellationToken cancellationToken) => default; }}";

    private static string CollectionAction(string name, string entity, string args, string result)
        => $"public sealed class {name} : ICollectionAction<{entity}, {args}, {result}> {{ public ValueTask<ApiResult<{result}>> InvokeAsync(System.Linq.IQueryable<{entity}> entities, {args} args, ActionContext context, System.Threading.CancellationToken cancellationToken) => default; }}";
}
