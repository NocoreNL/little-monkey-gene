using System.Globalization;
using System.Text.Json;
using LittleMonkeyGene.Samples.Shop;
using LittleMonkeyGene.Testing;
using LittleMonkeyGene.Testing.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Sample = LittleMonkeyGene.GraphQL.Tests.Models.Sample;
using SampleContext = LittleMonkeyGene.GraphQL.Tests.Models.SampleContext;
using SampleGraphQL = LittleMonkeyGene.GraphQL.Tests.Models.SampleGraphQL;

namespace LittleMonkeyGene.GraphQL.Tests.Http;

/// <summary>
/// Which error a request with two problems answers, per kind of root field: insert and update check the selection's
/// depth before they read the input, while actions check it after (D1); and each resolver fetches the caller at its own
/// point, so a failed caller-values callback wins over some problems of the input and loses to others (D2); since
/// change C1, update converts its values before it fetches the caller, as insert does. Also that a
/// lookup's key and an update's input still work when they arrive as variables.
/// </summary>
public sealed class ResolverOrderTests
{
    private const string TenantRefused = "X-Tenant must be a positive number.";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task D1a_insert_checks_the_selection_depth_before_the_input()
    {
        await using var host = await GraphQLTestHost.StartAsync(options: o => o.MaxSelectionDepth = 1);

        var response = await host.Client().QueryAsync(
            """mutation { createProduct(input: { name: null, price: 1, categoryId: 1 }) { id product { category { products { name } } } } }""",
            cancellationToken: Ct);

        AssertError(response, "createProduct", "INVALID_ARGUMENT", "Selection too deep at product/category/products (maximum 1).");
    }

    [Fact]
    public async Task Action_parameter_too_large_for_a_float_is_refused()
    {
        await using var host = await StartScaleProductAsync();

        var response = await host.Client().QueryAsync(
            """mutation { scaleProduct(input: { id: 1, factor: 1e39 }) { id } }""",
            cancellationToken: Ct);

        AssertError(response, "scaleProduct", "INVALID_ARGUMENT", "The value '1e39' is not valid for parameter 'factor' of scaleProduct, of type Float.");
    }

    [Fact]
    public async Task D1b_action_reads_its_parameters_before_the_selection_depth()
    {
        await using var host = await StartScaleProductAsync(o => o.MaxSelectionDepth = 1);

        var response = await host.Client().QueryAsync(
            """mutation { scaleProduct(input: { id: 1, factor: 1e39 }) { category { products { name } } } }""",
            cancellationToken: Ct);

        AssertError(response, "scaleProduct", "INVALID_ARGUMENT", "The value '1e39' is not valid for parameter 'factor' of scaleProduct, of type Float.");

        // Each problem on its own is refused: with a factor that fits, the selection is too deep.
        var deep = await host.Client().QueryAsync(
            """mutation { scaleProduct(input: { id: 1, factor: 2 }) { category { products { name } } } }""",
            cancellationToken: Ct);
        AssertError(deep, "scaleProduct", "INVALID_ARGUMENT", "Selection too deep at scaleProduct/category/products (maximum 1).");
    }

    [Fact]
    public async Task D1c_action_reads_its_parameters_before_the_concurrency_token()
    {
        await using var host = await GraphQLTestHost.StartAsync(
            services: s => s.AddScoped<RateSupplier>(),
            model: m => m.BoundAction<RateSupplier, Supplier, RateSupplierArgs, Supplier>("Rate", _ => { }),
            operations:
            [
                new OperationEntry<RateSupplierArgs>(
                    "Rate",
                    typeof(RateSupplier),
                    typeof(Supplier),
                    [new ParameterEntry("Rating", typeof(float), false, false, null)],
                    [],
                    true,
                    v => new RateSupplierArgs((float)v["Rating"]!)),
            ]);

        var response = await host.Client().QueryAsync(
            """mutation { rateSupplier(input: { code: "A/B", rating: 1e39, concurrencyToken: "nonsense" }) { name } }""",
            cancellationToken: Ct);

        AssertError(response, "rateSupplier", "INVALID_ARGUMENT", "The value '1e39' is not valid for parameter 'rating' of rateSupplier, of type Float.");

        // Each problem on its own is refused: with a rating that fits, the token is not one the service issued.
        var token = await host.Client().QueryAsync(
            """mutation { rateSupplier(input: { code: "A/B", rating: 2, concurrencyToken: "nonsense" }) { name } }""",
            cancellationToken: Ct);
        AssertError(token, "rateSupplier", "INVALID_ARGUMENT", "The concurrencyToken is not a token this service issued.");
    }

    [Fact]
    public async Task D2a_insert_reads_its_input_before_the_caller()
    {
        await using var host = await GraphQLTestHost.StartAsync();

        var response = await host.Client(tenant: "x").QueryAsync(
            """mutation { createProduct(input: { name: null, price: 1, categoryId: 1 }) { id } }""",
            cancellationToken: Ct);

        AssertError(response, "createProduct", "INVALID_ARGUMENT", "The property 'name' of Product cannot be null.");
    }

    [Fact]
    public async Task D2b_lookup_fetches_the_caller_before_the_selection_depth()
    {
        await using var host = await GraphQLTestHost.StartAsync(options: o => o.MaxSelectionDepth = 1);

        var response = await host.Client(tenant: "x").QueryAsync(
            "{ product(id: 1) { category { products { name } } } }",
            cancellationToken: Ct);

        AssertError(response, "product", "INVALID_ARGUMENT", TenantRefused);
    }

    [Fact]
    public async Task Update_value_too_large_for_a_float_is_refused()
    {
        await using var host = await SampleHost.StartAsync();

        var response = await host.Client(tenant: null).QueryAsync(
            "mutation { updateSample(input: { id: 1, single: 1e39 }) { id } }",
            cancellationToken: Ct);

        AssertError(response, "updateSample", "INVALID_ARGUMENT", "The value '1E+39' is not valid for property 'Single' of type Single.");
    }

    [Fact]
    public async Task D2c_update_converts_its_values_before_the_caller()
    {
        await using var host = await SampleHost.StartAsync();

        var response = await host.Client(tenant: "x").QueryAsync(
            "mutation { updateSample(input: { id: 1, single: 1e39 }) { id } }",
            cancellationToken: Ct);

        // Change C1 of issue 41: update converts its values before the caller is fetched, as insert does.
        AssertError(response, "updateSample", "INVALID_ARGUMENT", "The value '1E+39' is not valid for property 'Single' of type Single.");
    }

    [Fact]
    public async Task V1_lookup_key_from_a_variable()
    {
        await using var host = await GraphQLTestHost.StartAsync();

        var response = await host.Client().QueryAsync(
            "query($id: Int!) { product(id: $id) { name } }",
            new { id = 1 },
            Ct);

        response.ErrorList.Should().BeEmpty();
        response.Data.GetProperty("product").GetProperty("name").GetString().Should().Be("Hammer");
    }

    [Fact]
    public async Task V2_update_input_from_a_variable()
    {
        await using var host = await GraphQLTestHost.StartAsync();

        var response = await host.Client().QueryAsync(
            "mutation($input: UpdateProductInput!) { updateProduct(input: $input) { id product { name } } }",
            new { input = new { id = 1, name = "Renamed" } },
            Ct);

        response.ErrorList.Should().BeEmpty();
        var payload = response.Data.GetProperty("updateProduct");
        payload.GetProperty("id").GetInt32().Should().Be(1);
        payload.GetProperty("product").GetProperty("name").GetString().Should().Be("Renamed");
    }

    private static void AssertError(GraphQLResponse response, string field, string code, string message)
    {
        response.ErrorCodes.Should().Equal(code);
        response.ErrorList[0].GetProperty("message").GetString().Should().Be(message);
        response.ErrorList[0].GetProperty("path").EnumerateArray().Select(p => p.ToString()).Should().Equal(field);
        response.Data.GetProperty(field).ValueKind.Should().Be(JsonValueKind.Null);
    }

    private static Task<GraphQLTestHost> StartScaleProductAsync(Action<GraphQLOptions>? options = null)
        => GraphQLTestHost.StartAsync(
            options: options,
            services: s => s.AddScoped<ScaleProduct>(),
            model: m => m.BoundAction<ScaleProduct, Product, ScaleProductArgs, Product>("Scale", _ => { }),
            operations:
            [
                new OperationEntry<ScaleProductArgs>(
                    "Scale",
                    typeof(ScaleProduct),
                    typeof(Product),
                    [new ParameterEntry("Factor", typeof(float), false, false, null)],
                    [],
                    true,
                    v => new ScaleProductArgs((float)v["Factor"]!)),
            ]);

    /// <summary>
    /// Serves one <see cref="Sample"/>, whose <see cref="Sample.Single"/> is a <see cref="float"/>, with a caller-values
    /// callback that refuses an <c>X-Tenant</c> header that is not a positive number, as <see cref="GraphQLTestHost"/>'s
    /// does.
    /// </summary>
    private sealed class SampleHost(WebApplication app, TestDatabase db) : IAsyncDisposable
    {
        public static async Task<SampleHost> StartAsync()
        {
            var database = await TestDatabase.CreateAsync(Ct);
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.SetMinimumLevel(LogLevel.Warning);
            builder.Services.AddSingleton(new ApiModelBuilder().Entity<Sample>("Samples", _ => { }).Build());
            builder.Services.AddInProcessApi<SampleContext>();
            builder.Services.AddDbContext<SampleContext>(o => database.Use(o));
            builder.Services.AddGraphQLApi<SampleContext>(() => SampleGraphQL.Entries);
            var web = builder.Build();
            web.MapGraphQLApi<SampleContext>("graphql", static (http, _) =>
            {
                if (http.Request.Headers.TryGetValue("X-Tenant", out var tenant)
                    && !(int.TryParse(tenant, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0))
                {
                    throw new GraphQLBadRequestException(TenantRefused);
                }
            });
            try
            {
                await using (var scope = web.Services.CreateAsyncScope())
                {
                    var context = scope.ServiceProvider.GetRequiredService<SampleContext>();
                    await context.Database.EnsureCreatedAsync(Ct);
                    context.Samples.Add(new Sample
                    {
                        Id = 1,
                        Single = 1,
                        Text = "t1",
                        When = new DateTimeOffset(2026, 12, 4, 9, 0, 0, TimeSpan.Zero),
                        Day = new DateOnly(2026, 12, 4),
                        Bytes = [1],
                    });
                    await context.SaveChangesAsync(Ct);
                    await database.ResetKeySequencesAsync(context, Ct);
                }

                await web.StartAsync(Ct);
            }
            catch
            {
                await web.DisposeAsync();
                await database.DisposeAsync();
                throw;
            }

            return new SampleHost(web, database);
        }

        public HttpClient Client(string? tenant)
        {
            var client = app.GetTestClient();
            if (tenant is not null)
            {
                client.DefaultRequestHeaders.Add("X-Tenant", tenant);
            }

            return client;
        }

        public async ValueTask DisposeAsync()
        {
            await app.DisposeAsync();
            await db.DisposeAsync();
        }
    }
}
