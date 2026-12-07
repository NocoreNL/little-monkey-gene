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
    public async Task LMG001_is_silent_for_a_filter_on_a_type_derived_from_an_entity()
    {
        var diagnostics = await Analyze(AnimalsOnly, "namespace Zoo { public class DogFilter : IFilter<Dog> { public Expression<Func<Dog, bool>> Filter(ReadContext context) => d => true; } }");

        diagnostics.Should().NotContain(d => d.StartsWith("LMG001", StringComparison.Ordinal));
    }

    [Fact]
    public async Task LMG001_is_silent_for_an_async_filter_on_a_type_derived_from_an_entity()
    {
        var diagnostics = await Analyze(AnimalsOnly, "namespace Zoo { public class DogFilter : IAsyncFilter<Dog> { public ValueTask<Expression<Func<Dog, bool>>> FilterAsync(ReadContext context) => new(d => true); } }");

        diagnostics.Should().NotContain(d => d.StartsWith("LMG001", StringComparison.Ordinal));
    }

    [Fact]
    public async Task LMG001_reports_a_step_on_a_type_derived_from_an_entity()
    {
        var diagnostics = await Analyze(AnimalsOnly, "namespace Zoo { public class DogStep : IBeforeInsert<Dog> { public ValueTask<HookResult> BeforeInsert(Dog item, WriteContext<Dog> context) => HookResult.Continue; } }");

        diagnostics.Should().ContainSingle(d => d.StartsWith("LMG001", StringComparison.Ordinal));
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

    [Theory]
    [InlineData("public abstract class Bad : IFilter<Product> { " + Filter + " }")]
    [InlineData("public class Bad<T> : IFilter<Product> { " + Filter + " }")]
    [InlineData("public struct Bad : IFilter<Product> { " + Filter + " }")]
    public async Task LMG005_hook_type_cannot_be_registered(string declaration)
    {
        var diagnostics = await Analyze(Model, "namespace Shop { " + declaration + " }");

        diagnostics.Should().Equal(["LMG005:Bad"]);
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
    public async Task LMG009_step_on_a_base_type()
    {
        var diagnostics = await Analyze(Model, "namespace Shop { public class Audit : IBeforeInsert<ITenantOwned> { public ValueTask<HookResult> BeforeInsert(ITenantOwned item, WriteContext<ITenantOwned> context) => HookResult.Continue; } }");

        diagnostics.Should().Equal(["LMG009:Audit"]);
    }

    [Fact]
    public async Task LMG009_reports_a_delete_step_on_a_base_type()
    {
        var diagnostics = await Analyze(Model, "namespace Shop { public class Audit : IBeforeDelete<ITenantOwned> { public ValueTask<HookResult> BeforeDelete(ITenantOwned item, WriteContext<ITenantOwned> context) => HookResult.Continue; } }");

        diagnostics.Should().Equal(["LMG009:Audit"]);
    }

    [Fact]
    public async Task LMG009_step_on_a_base_entity_that_has_derived_sets()
    {
        var diagnostics = await Analyze(Zoo, "namespace Zoo { public class Guard : IAuthorize<Animal> { public ValueTask<HookResult> Authorize(AuthorizeContext context) => HookResult.Continue; } }");

        diagnostics.Should().Equal(["LMG009:Guard"]);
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
    public async Task LMG013_abstract_caller_context()
    {
        var diagnostics = await Analyze(Model, Caller("public abstract class TenantContext : ICallerContext<Tenant>", "public abstract ValueTask Apply(Tenant value, System.Threading.CancellationToken cancellationToken);"));

        diagnostics.Should().Equal(["LMG013:TenantContext"]);
    }

    [Fact]
    public async Task LMG013_generic_caller_context()
    {
        var diagnostics = await Analyze(Model, Caller("public class TenantContext<T> : ICallerContext<Tenant>"));

        diagnostics.Should().Equal(["LMG013:TenantContext"]);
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

        diagnostics.Should().Equal(["LMG013:TenantContext"]);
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

        diagnostics.Should().Equal(["LMG018:TenantContext"]);
    }

    [Fact]
    public async Task LMG018_caller_context_in_a_project_without_a_marked_context()
    {
        var all = await AnalyzeDiagnostics(Model.Replace("[ApiContext]", string.Empty), Caller("public sealed class TenantContext : ICallerContext<Tenant>"));

        var diagnostic = all.Should().ContainSingle().Subject;
        diagnostic.Id.Should().Be("LMG018");
        diagnostic.Severity.Should().Be(Microsoft.CodeAnalysis.DiagnosticSeverity.Warning);
        diagnostic.GetMessage().Should().Be("'TenantContext' is not registered: this project has no context marked [ApiContext]; register it by hand or move it to the project with the marked context");
    }

    [Fact]
    public async Task LMG018_reported_for_each_registrable_class()
    {
        var diagnostics = await Analyze(
            Model.Replace("[ApiContext]", string.Empty),
            "namespace Shop { " + TenantType + " public sealed class TenantContext : ICallerContext<Tenant> { " + Apply + " } public sealed class OtherContext : ICallerContext<Tenant> { " + Apply + " } }");

        diagnostics.Should().BeEquivalentTo(["LMG018:TenantContext", "LMG018:OtherContext"]);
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
        var diagnostics = await Analyze(Model.Replace("[ApiContext]", string.Empty), Caller("public abstract class TenantContext : ICallerContext<Tenant>", "public abstract ValueTask Apply(Tenant value, System.Threading.CancellationToken cancellationToken);"));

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

    private static string Caller(string declaration, string body = Apply)
        => "namespace Shop { " + TenantType + " " + declaration + " { " + body + " } }";

    private static string Chain(string expression, string contextDeclaration = "public sealed class TenantContext : ICallerContext<Tenant> { " + Apply + " }")
        => "namespace Shop { " + TenantType + " " + contextDeclaration + " public class Use { public async Task M(IApi<ShopContext> api, System.Security.Claims.ClaimsPrincipal user) { await " + expression + "; } } }";

    private static string Scoped(string body)
        => "namespace Shop { public class S : IFilter<Product>, IScoped<Product> { public static void Scope(FilterScope<Product> scope) { " + body + " } " + Filter + " } }";
}
