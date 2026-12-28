using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using HotChocolate;
using HotChocolate.Resolvers;
using HotChocolate.Types;
using LittleMonkeyGene.Samples.Shop;
using LittleMonkeyGene.Samples.Tenancy;
using LittleMonkeyGene.Testing;
using LittleMonkeyGene.Testing.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Widget = LittleMonkeyGene.Testing.Models.Widget;
using WidgetContext = LittleMonkeyGene.Testing.Models.WidgetContext;
using WidgetGraphQL = LittleMonkeyGene.GraphQL.Tests.Models.WidgetGraphQL;

namespace LittleMonkeyGene.GraphQL.Tests.Http;

public sealed class RegistrationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Typename_query_answers()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().QueryAsync("{ __typename }", cancellationToken: Ct);

        response.Status.Should().Be(HttpStatusCode.OK);
        response.ErrorList.Should().BeEmpty();
        response.Data.GetProperty("__typename").GetString().Should().Be("Query");
    }

    [Fact]
    public async Task Products_is_a_nullable_root_field_of_type_ProductsConnection()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().QueryAsync(
            """{ __type(name: "Query") { fields { name type { kind name } } } }""",
            cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        var products = response.Data.GetProperty("__type").GetProperty("fields").EnumerateArray()
            .Single(f => f.GetProperty("name").GetString() == "products");

        // Nullable: a failing root field is null on its own, and its siblings keep their data.
        products.GetProperty("type").GetProperty("kind").GetString().Should().Be("OBJECT");
        products.GetProperty("type").GetProperty("name").GetString().Should().Be("ProductsConnection");
    }

    [Fact]
    public async Task MapGraphQLApi_before_AddShopContextGraphQL_throws_naming_the_call()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        await using var app = builder.Build();

        var act = () => app.MapGraphQLApi<ShopContext>("graphql");

        act.Should().Throw<InvalidOperationException>().WithMessage("*AddShopContextGraphQL*before MapGraphQLApi*");
    }

    [Fact]
    public async Task MapGraphQLApi_twice_throws()
    {
        await using var shop = await ShopFactory.StartAsync();
        var app = new ApplicationBuilderEndpoints(shop.Services);

        var act = () => app.MapGraphQLApi<ShopContext>("graphql2");

        act.Should().Throw<InvalidOperationException>().WithMessage("*MapGraphQLApi*once*");
    }

    [Fact]
    public async Task Schema_is_built_when_the_host_starts()
    {
        var setsAsked = 0;
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddTestModel<WidgetContext>(b => b.Entity<Widget>("Widgets", _ => { }));

        // Model only: no query reaches the database, so the provider does not matter.
        builder.Services.AddDbContext<WidgetContext>(o => o.UseSqlite("Data Source=:memory:"));
        builder.Services.AddGraphQLApi<WidgetContext>(() =>
        {
            setsAsked++;
            return WidgetGraphQL.Entries;
        });
        await using var app = builder.Build();
        app.MapGraphQLApi<WidgetContext>("graphql");
        setsAsked.Should().Be(0, "nothing is built before the host starts");

        var act = () => app.StartAsync(Ct);

        // The key of Widget (Code) has no descriptor: the host does not start, rather than failing its first request.
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*Widget*Code*");
        setsAsked.Should().Be(1);
    }

    [Fact]
    public void Second_registration_for_the_same_context_returns_the_same_schema()
    {
        var services = new ServiceCollection();

        var first = services.AddGraphQLApi<ShopContext>(() => []);
        var hosted = services.Count(d => d.ServiceType == typeof(IHostedService));
        var second = services.AddGraphQLApi<ShopContext>(() => throw new InvalidOperationException("not asked"));

        second.Name.Should().Be(first.Name).And.Be("LittleMonkeyGene__Samples__Shop__ShopContext");
        services.Where(d => d.ServiceType == typeof(GraphQLService<ShopContext>)).Should().HaveCount(1);
        services.Count(d => d.ServiceType == typeof(IHostedService)).Should().Be(hosted, "no second start-up build is added");
    }

    [Fact]
    public async Task Root_fields_of_one_request_share_one_request_state_and_requests_do_not()
    {
        await using var shop = await ShopFactory.StartAsync(TestFields);
        var client = shop.Client();

        var first = await client.QueryAsync("{ a: requestState b: requestState }", cancellationToken: Ct);
        var second = await client.QueryAsync("{ a: requestState }", cancellationToken: Ct);

        first.ErrorList.Should().BeEmpty();
        var a = first.Data.GetProperty("a").GetString();
        a.Should().NotBeNullOrEmpty();
        first.Data.GetProperty("b").GetString().Should().Be(a);
        second.Data.GetProperty("a").GetString().Should().NotBe(a);
    }

    [Fact]
    public async Task Host_field_injecting_CurrentTenant_sees_the_tenant_of_the_request_without_an_adapter_field()
    {
        await using var shop = await ShopFactory.StartAsync(TestFields);

        var response = await shop.Client(tenant: "1").QueryAsync("{ tenant }", cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        response.Data.GetProperty("tenant").GetInt32().Should().Be(1);
    }

    [Theory]
    [InlineData("{ callerReady }", "callerReady")]
    [InlineData("{ products { nodes { id } } }", "products")]
    public async Task Malformed_tenant_header_is_INVALID_ARGUMENT(string query, string field)
    {
        await using var shop = await ShopFactory.StartAsync(TestFields);

        var response = await shop.Client(tenant: "abc").QueryAsync(query, cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("INVALID_ARGUMENT");
        var error = response.ErrorList[0];
        error.GetProperty("message").GetString().Should().Be("X-Tenant must be a positive number.");
        error.GetProperty("path").EnumerateArray().Select(p => p.GetString()).Should().Equal(field);
        response.Data.GetProperty(field).ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Malformed_tenant_header_applies_nothing_so_host_fields_see_no_tenant()
    {
        await using var shop = await ShopFactory.StartAsync(TestFields);

        var response = await shop.Client(tenant: "abc").QueryAsync("{ tenant }", cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        response.Data.GetProperty("tenant").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task Missing_required_caller_value_is_INTERNAL_without_detail()
    {
        await using var shop = await ShopFactory.StartAsync(TestFields);

        // TenantContext is a required caller context class of the sample.
        var response = await shop.Client(tenant: null).QueryAsync("{ callerReady }", cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("INTERNAL");
        response.ErrorList[0].GetProperty("message").GetString().Should().Be("The server could not process the request.");
    }

    [Fact]
    public async Task Malformed_tenant_header_leaves_fields_that_do_not_ask_for_the_caller_alone()
    {
        await using var shop = await ShopFactory.StartAsync(TestFields);

        var response = await shop.Client(tenant: "abc").QueryAsync("{ __typename requestState }", cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        response.Data.GetProperty("__typename").GetString().Should().Be("Query");
    }

    private static void TestFields(IServiceCollection services)
        => services.AddShopContextGraphQL().AddTypeExtension<TestQueryFields>();

    /// <summary>
    /// Host fields added to the generated schema through the builder the registration returns.
    /// </summary>
    [ExtendObjectType("Query")]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "Hot Chocolate makes fields of instance methods only.")]
    public sealed class TestQueryFields
    {
        private static readonly ConditionalWeakTable<object, string> Ids = new();

        /// <summary>
        /// Names the request state the field sees, the same name for the same instance.
        /// </summary>
        /// <param name="context">The resolver context.</param>
        /// <returns>The state's name.</returns>
        public string RequestState(IResolverContext context)
            => Ids.GetValue(GraphQLRequestState.Get(context), _ => Guid.NewGuid().ToString("N"));

        /// <summary>
        /// Answers the tenant held by the injected (request-scoped) <see cref="CurrentTenant"/>, without running any
        /// operation: the adapter applied the caller context classes when the request arrived.
        /// </summary>
        /// <param name="tenant">The scope's tenant, injected by Hot Chocolate.</param>
        /// <returns>The tenant's number.</returns>
        public int? Tenant([Service] CurrentTenant tenant) => tenant.Id;

        /// <summary>
        /// Asks for the request's caller, as every adapter field does, and answers whether it was there.
        /// </summary>
        /// <param name="context">The resolver context.</param>
        /// <returns><see langword="true"/>; the field fails with the stored error when there is no caller.</returns>
        public bool? CallerReady(IResolverContext context) => GraphQLRequestState.Get(context).Caller(context.Path) is not null;
    }

    /// <summary>
    /// The application's endpoints, outside a running pipeline, for mapping a second time.
    /// </summary>
    /// <param name="services">The application's services.</param>
    private sealed class ApplicationBuilderEndpoints(IServiceProvider services) : Microsoft.AspNetCore.Routing.IEndpointRouteBuilder
    {
        public IServiceProvider ServiceProvider { get; } = services;

        public ICollection<Microsoft.AspNetCore.Routing.EndpointDataSource> DataSources { get; } = [];

        public IApplicationBuilder CreateApplicationBuilder() => new ApplicationBuilder(ServiceProvider);
    }
}
