using System.Text.Json;
using System.Text.RegularExpressions;
using LittleMonkeyGene.Samples.Shop;
using LittleMonkeyGene.Testing;
using LittleMonkeyGene.Testing.Hosting;
using Microsoft.Extensions.DependencyInjection;
using static LittleMonkeyGene.GraphQL.Tests.Http.ReadTests;

namespace LittleMonkeyGene.GraphQL.Tests.Http;

public abstract partial class NestingTests : HostScenarios
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Second_level_list_keeps_the_filters_of_its_entity()
    {
        await using var shop = await StartShopAsync();

        var response = await shop.Client(tenant: "1").QueryAsync(
            "{ products { nodes { name category { name products { name } } } } }",
            cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();

        // The tools hold the hammer, the saw and tenant 2's drill; tenant 1 sees only its own two at level 2.
        foreach (var product in Nodes(response.Data, "products"))
        {
            var category = product.GetProperty("category");
            category.GetProperty("name").GetString().Should().Be("Tools");
            category.GetProperty("products").EnumerateArray().Select(p => p.GetProperty("name").GetString())
                .Should().Equal("Hammer", "Saw");
        }
    }

    [Fact]
    public async Task Hidden_references_read_as_null_at_every_level()
    {
        // On the test host: the sample's stock levels are nested-only and hide their way back to the product.
        await using var shop = await StartHostAsync();

        var response = await shop.Client(tenant: "2").QueryAsync(
            "{ stockLevels { nodes { productId warehouse product { name category { name } } } } }",
            cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        var levels = Nodes(response.Data, "stockLevels")
            .ToDictionary(l => (l.GetProperty("productId").GetInt32(), l.GetProperty("warehouse").GetString()));
        levels.Should().HaveCount(6, "stock levels belong to no tenant");

        // The rake is retired: hidden from everyone.
        levels[(50, "South")].GetProperty("product").ValueKind.Should().Be(JsonValueKind.Null);

        // The hammer is tenant 1's: hidden from tenant 2.
        levels[(1, "North")].GetProperty("product").ValueKind.Should().Be(JsonValueKind.Null);

        // The lantern is visible, its archive category is not.
        var lantern = levels[(4, "South")].GetProperty("product");
        lantern.GetProperty("name").GetString().Should().Be("Lantern");
        lantern.GetProperty("category").ValueKind.Should().Be(JsonValueKind.Null);

        var drill = levels[(3, "North")].GetProperty("product");
        drill.GetProperty("name").GetString().Should().Be("Drill");
        drill.GetProperty("category").GetProperty("name").GetString().Should().Be("Tools");
    }

    [Fact]
    public async Task Optional_reference_is_null_when_missing_or_hidden_and_set_when_visible()
    {
        await using var shop = await StartShopAsync();

        var tenant1 = await shop.Client(tenant: "1").QueryAsync(
            "{ products { nodes { name replacedBy { name } } } }",
            cancellationToken: Ct);
        var tenant2 = await shop.Client(tenant: "2").QueryAsync(
            "{ products { nodes { name replacedBy { name } } } }",
            cancellationToken: Ct);

        tenant1.ErrorList.Should().BeEmpty();
        var replaced1 = Nodes(tenant1.Data, "products").ToDictionary(p => p.GetProperty("name").GetString()!, p => p.GetProperty("replacedBy"));
        replaced1["Hammer"].ValueKind.Should().Be(JsonValueKind.Null, "the hammer has no replacement");
        replaced1["Saw"].ValueKind.Should().Be(JsonValueKind.Null, "the saw's replacement is tenant 2's drill");

        tenant2.ErrorList.Should().BeEmpty();
        var replaced2 = Nodes(tenant2.Data, "products").ToDictionary(p => p.GetProperty("name").GetString()!, p => p.GetProperty("replacedBy"));
        replaced2["Lantern"].GetProperty("name").GetString().Should().Be("Drill");
        replaced2["Drill"].ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Two_aliases_of_one_navigation_load_once_and_answer_both()
    {
        // Review Focus 1.
        await using var shop = await StartShopAsync();

        var response = await shop.Client(tenant: "1").QueryAsync(
            "{ products { nodes { name a: category { name } b: category { id } } } }",
            cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        var hammer = Nodes(response.Data, "products")[0];
        hammer.GetProperty("a").GetProperty("name").GetString().Should().Be("Tools");
        hammer.GetProperty("b").GetProperty("id").GetInt32().Should().Be(1);
        hammer.GetProperty("b").TryGetProperty("name", out _).Should().BeFalse();
    }

    [Fact]
    public async Task Fragments_and_edges_merge_with_nodes()
    {
        // Review Focus 1: an entity reached through a fragment, an inline fragment and edges.
        await using var shop = await StartShopAsync();

        var response = await shop.Client(tenant: "1").QueryAsync(
            """
            query {
              products {
                nodes { ...Names }
                edges { node { ... on Product { category { name } } stockLevels { warehouse } } }
              }
            }

            fragment Names on Product { name category { id } }
            """,
            cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        var products = response.Data.GetProperty("products");
        var node = products.GetProperty("nodes")[0];
        node.GetProperty("name").GetString().Should().Be("Hammer");
        node.GetProperty("category").GetProperty("id").GetInt32().Should().Be(1);
        var edge = products.GetProperty("edges")[0].GetProperty("node");
        edge.GetProperty("category").GetProperty("name").GetString().Should().Be("Tools");
        edge.GetProperty("stockLevels").EnumerateArray().Select(s => s.GetProperty("warehouse").GetString())
            .Should().BeEquivalentTo("North", "South");
    }

    [Fact]
    public async Task Skip_and_include_are_applied()
    {
        await using var shop = await StartShopAsync();

        var response = await shop.Client(tenant: "1").QueryAsync(
            "query ($no: Boolean!) { product(id: 1) { name category @include(if: $no) { name } stockLevels @skip(if: $no) { quantity } } }",
            new { no = false },
            Ct);

        response.ErrorList.Should().BeEmpty();
        var hammer = response.Data.GetProperty("product");
        hammer.TryGetProperty("category", out _).Should().BeFalse();
        hammer.GetProperty("stockLevels").GetArrayLength().Should().Be(2);
    }

    [Fact]
    public async Task Too_deep_a_selection_is_INVALID_ARGUMENT_naming_the_path_before_any_hook_runs()
    {
        var recorder = new Recorder();
        await using var host = await StartHostAsync(
            products: p => p.Authorize<RecordingAuthorizer>(),
            services: s => s.AddSingleton(recorder).AddScoped<RecordingAuthorizer>());
        var client = host.Client(tenant: "1");

        // Four hops below the root, no field coordinate repeated (Hot Chocolate's own cycle rule stays quiet).
        var deep = await client.QueryAsync(
            "{ products { nodes { stockLevels { product { category { products { name } } } } } } }",
            cancellationToken: Ct);

        deep.ErrorCodes.Should().Equal("INVALID_ARGUMENT");
        deep.ErrorList[0].GetProperty("message").GetString()
            .Should().Be("Selection too deep at products/stockLevels/product/category/products (maximum 3).");
        deep.Data.GetProperty("products").ValueKind.Should().Be(JsonValueKind.Null);
        recorder.Calls.Should().Be(0, "the depth is checked before any hook runs");

        // Three hops are allowed, and the recorder sees the hooks run.
        var allowed = await client.QueryAsync(
            "{ products { nodes { stockLevels { product { category { name } } } } } }",
            cancellationToken: Ct);

        allowed.ErrorList.Should().BeEmpty();
        recorder.Calls.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task Materialisation_cap_counts_every_level_and_refuses_with_INVALID_ARGUMENT()
    {
        await using var host = await StartHostAsync(options: o =>
        {
            o.PageSize = 5;
            o.MaxEntitiesPerField = 5;
        });
        var client = host.Client(tenant: "1");

        // Tools and Garden, then the hammer and the saw under Tools: four entities.
        var within = await client.QueryAsync("{ categories { nodes { name products { name } } } }", cancellationToken: Ct);

        // The same with the hammer's two and the saw's one stock levels: seven.
        var over = await client.QueryAsync(
            "{ categories { nodes { name products { name stockLevels { quantity } } } } sibling: categories { nodes { name } } }",
            cancellationToken: Ct);

        within.ErrorList.Should().BeEmpty();
        over.ErrorCodes.Should().Equal("INVALID_ARGUMENT");
        over.ErrorList[0].GetProperty("message").GetString().Should().Contain("5");
        over.ErrorList[0].GetProperty("path").EnumerateArray().Select(p => p.GetString()).Should().Equal("categories");
        over.Data.GetProperty("categories").ValueKind.Should().Be(JsonValueKind.Null);
        Nodes(over.Data, "sibling").Should().HaveCount(2);
    }

    [Fact(Skip = SkipReasons.SqliteNestedLimitBehaviour, SkipUnless = nameof(TestProviders.IsSqlite), SkipType = typeof(TestProviders))]
    public async Task Forced_on_SQLite_nested_lists_of_scalars_are_limited_in_sql()
    {
        await using var host = await StartHostAsync(options: o =>
        {
            o.LimitNestedCollectionsInDatabase = true;
            o.PageSize = 5;
            o.MaxEntitiesPerField = 5;
        });
        const string Products = "products(order: { id: ASC }) { nodes { id stockLevels { warehouse quantity } } }";

        // Below the limit: the hammer's two stock levels and the saw's one, read with the limit in SQL.
        var before = host.Commands.Count;
        var within = await host.Client(tenant: "1").QueryAsync("{ " + Products + " }", cancellationToken: Ct);

        within.ErrorList.Should().BeEmpty();
        Nodes(within.Data, "products").Select(p => p.GetProperty("stockLevels").GetArrayLength()).Should().Equal(2, 1);
        var sql = host.Commands.Skip(before).Should().ContainSingle().Subject;
        sql.Should().MatchRegex(@"ROW_NUMBER\(\) OVER\(PARTITION BY .*\s+FROM " + Regex.Escape(SqlPatterns.Identifier("StockLevels")), "the stock levels are ranked per product");
        sql.Should().MatchRegex(SqlPatterns.IdentifierPattern("row") + @" <= @\w+", "and cut at the limit, a parameter");

        // Over the limit: twenty stock levels for the hammer. The database reads six (the cap and one more), and the
        // field, whose list reached the limit, is refused.
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<ShopContext>();
            context.StockLevels.AddRange(Enumerable.Range(0, 20).Select(i => new StockLevel { ProductId = 1, Warehouse = $"Extra {i:D2}", Quantity = i }));
            await context.SaveChangesAsync(Ct);
        }

        before = host.Commands.Count;
        var over = await host.Client(tenant: "1").QueryAsync(
            "{ " + Products + " sibling: categories { nodes { name } } }", cancellationToken: Ct);
        host.Commands.Skip(before).Should().Contain(c => c.Contains("FROM " + SqlPatterns.Identifier("StockLevels"), StringComparison.Ordinal))
            .Which.Should().MatchRegex(SqlPatterns.IdentifierPattern("row") + @" <= @\w+", "the twenty-two stock levels are cut in the database");
        over.ErrorList[0].GetProperty("message").GetString().Should().Contain("5 entities");

        over.ErrorCodes.Should().Equal("INVALID_ARGUMENT");
        over.ErrorList[0].GetProperty("path").EnumerateArray().Select(p => p.GetString()).Should().Equal("products");
        over.Data.GetProperty("products").ValueKind.Should().Be(JsonValueKind.Null);
        Nodes(over.Data, "sibling").Should().HaveCount(2);
    }

    [Fact(Skip = SkipReasons.SqliteNestedLimitBehaviour, SkipUnless = nameof(TestProviders.IsSqlite), SkipType = typeof(TestProviders))]
    public async Task Forced_on_SQLite_a_navigation_below_a_nested_list_answers_INTERNAL()
    {
        await using var host = await StartHostAsync(options: o => o.LimitNestedCollectionsInDatabase = true);

        // A limit above a navigation needs APPLY, which SQLite lacks: a server fault, as the option documents.
        var response = await host.Client(tenant: "1").QueryAsync(
            "{ products { nodes { stockLevels { product { name } } } } sibling: categories { nodes { name } } }",
            cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("INTERNAL");
        response.ErrorList[0].GetProperty("path").EnumerateArray().Select(p => p.GetString()).Should().Equal("products");
        Nodes(response.Data, "sibling").Should().HaveCount(2);
        host.Logs.Entries.Should().Contain(e => e.Exception != null && e.Exception.Message.Contains("APPLY", StringComparison.Ordinal));
    }

    [Fact(Skip = SkipReasons.SqliteNestedLimitBehaviour, SkipUnless = nameof(TestProviders.IsSqlite), SkipType = typeof(TestProviders))]
    public async Task Automatic_on_SQLite_nested_lists_are_loaded_in_full_and_navigations_below_them_work()
    {
        await using var host = await StartHostAsync();
        var schema = await host.Services.GetRequiredService<GraphQLService<ShopContext>>().GetSchemaAsync();
        schema.LimitsNestedCollectionsInDatabase.Should().BeFalse("SQLite has no APPLY");

        var before = host.Commands.Count;
        var response = await host.Client(tenant: "1").QueryAsync(
            "{ products(order: { id: ASC }) { nodes { name stockLevels { product { category { name } } } } } }",
            cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        var hammer = Nodes(response.Data, "products")[0];
        hammer.GetProperty("stockLevels").EnumerateArray()
            .Select(s => s.GetProperty("product").GetProperty("category").GetProperty("name").GetString())
            .Should().Equal("Tools", "Tools");
        host.Commands.Skip(before).Should().ContainSingle().Which.Should().NotContain("ROW_NUMBER", "nothing is limited in SQL");
    }

    [Fact]
    public async Task Request_cap_refuses_the_root_fields_that_do_not_fit_and_starts_fresh_per_request()
    {
        await using var host = await StartHostAsync(options: o =>
        {
            o.PageSize = 5;
            o.MaxEntitiesPerField = 5;
            o.MaxEntitiesPerRequest = 5;
        });
        var client = host.Client(tenant: "1");

        // Each field is within the field cap: two categories, or one product. Together they are nine.
        const string Query = """
            {
              a: categories { nodes { name } }
              b: categories { nodes { name } }
              c: categories { nodes { name } }
              d: product(id: 1) { name }
              e: categories { nodes { name } }
            }
            """;
        var sizes = new Dictionary<string, int> { ["a"] = 2, ["b"] = 2, ["c"] = 2, ["d"] = 1, ["e"] = 2 };

        for (var request = 0; request < 2; request++)
        {
            var before = host.Commands.Count;
            var response = await client.QueryAsync(Query, cancellationToken: Ct);

            response.ErrorCodes.Should().AllBe("INVALID_ARGUMENT");
            response.ErrorList.Should().AllSatisfy(e => e.GetProperty("message").GetString().Should().Contain("5 entities"));
            var refused = response.ErrorList.Select(e => e.GetProperty("path")[0].GetString()!).ToList();
            var answered = sizes.Keys.Except(refused).ToList();
            foreach (var field in refused)
            {
                response.Data.GetProperty(field).ValueKind.Should().Be(JsonValueKind.Null);
            }

            if (ContextFactory)
            {
                // The fields run side by side and reserve before they load (a list one more than its page, or what is
                // left): whichever reserve first are answered, the rest refused, and never more than the cap.
                answered.Should().NotBeEmpty();
                answered.Sum(f => sizes[f]).Should().BeInRange(1, 5);
                refused.Should().HaveCountGreaterThanOrEqualTo(2);
            }
            else
            {
                // One after another: a and b fill four, c does not fit after its load and exhausts the cap, so d and e
                // are refused before they load.
                answered.Should().BeEquivalentTo(["a", "b"], $"request {request} starts with the whole cap");
                refused.Should().BeEquivalentTo(["c", "d", "e"]);
                (host.Commands.Count - before).Should().Be(3, "d and e are refused before they run a query");
            }

            Nodes(response.Data, answered.First(f => f != "d")).Should().HaveCount(2);
        }
    }

    [Theory]
    [InlineData("products { nodes { name stockLevels { quantity } } }", "products")]
    [InlineData("products { nodes { name } } p2: product(id: 1) { stockLevels { warehouse } }", "p2")]
    [InlineData("products(where: { stockLevels: { some: { quantity: { gt: 0 } } } }) { nodes { name } }", "products")]
    [InlineData("products(where: { stockLevels: { none: { quantity: { gt: 0 } } } }) { nodes { name } }", "products")]
    public async Task A_denied_type_reached_through_nesting_or_where_nulls_the_root_field_and_spares_its_siblings(string fields, string denied)
    {
        await using var host = await StartHostAsync(
            stockLevels: s => s.Authorize<DenyStockLevels>(),
            services: s => s.AddScoped<DenyStockLevels>());

        var response = await host.Client(tenant: "1").QueryAsync(
            "{ " + fields + " sibling: categories { nodes { name } } }",
            cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("AUTH_NOT_AUTHORIZED");
        response.ErrorList[0].GetProperty("message").GetString().Should().Be("Stock levels are denied by the test.");
        response.ErrorList[0].GetProperty("path").EnumerateArray().Select(p => p.GetString()).Should().Equal(denied);
        response.Data.GetProperty(denied).ValueKind.Should().Be(JsonValueKind.Null);
        Nodes(response.Data, "sibling").Select(n => n.GetProperty("name").GetString()).Should().Equal("Tools", "Garden");
        if (denied == "p2")
        {
            // The list beside the lookup does not reach stock levels and keeps its data.
            Nodes(response.Data, "products").Should().HaveCount(2);
        }
    }

    [Theory]
    [InlineData("categories { nodes { name products { name } } }")]
    [InlineData("""categories(where: { products: { some: { name: { eq: "Hammer" } } } }) { nodes { name } }""")]
    public async Task An_anonymous_caller_reaching_products_through_nesting_or_where_gets_AUTH_NOT_AUTHENTICATED(string field)
    {
        await using var shop = await StartShopAsync();

        var response = await shop.Client(user: null, tenant: "1").QueryAsync(
            "{ " + field + " sibling: categories { nodes { name } } }",
            cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("AUTH_NOT_AUTHENTICATED");
        response.ErrorList[0].GetProperty("message").GetString().Should().Be("Sign in to work with products.");
        response.ErrorList[0].GetProperty("path").EnumerateArray().Select(p => p.GetString()).Should().Equal("categories");
        response.Data.GetProperty("categories").ValueKind.Should().Be(JsonValueKind.Null);
        Nodes(response.Data, "sibling").Select(n => n.GetProperty("name").GetString()).Should().Equal("Tools", "Garden");
    }

    [Fact]
    public async Task Nested_lists_and_connections_carry_list_sizes_for_cost_analysis()
    {
        await using var host = await StartHostAsync(options: o => o.AssumedNestedListSize = 7);

        var sdl = await host.Client().GetStringAsync(GraphQLClient.Path + "?sdl", Ct);

        var flat = Whitespace().Replace(sdl, " ");
        flat.Should().Contain("stockLevels: [StockLevel!]! @listSize(assumedSize: 7)");
        flat.Should().Contain(
            """after: String ): ProductsConnection @listSize( slicingArguments: ["first"] slicingArgumentDefaultValue: 100 sizedFields: ["edges", "nodes"] requireOneSlicingArgument: false )""");
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    /// <summary>
    /// Denies every read of stock levels.
    /// </summary>
    public sealed class DenyStockLevels : IAuthorize<StockLevel>
    {
        public ValueTask<HookResult> Authorize(AuthorizeContext context)
            => HookResult.Reject(ProblemKind.Forbidden, "Stock levels are denied by the test.");
    }

    /// <summary>
    /// Counts the calls of <see cref="RecordingAuthorizer"/>.
    /// </summary>
    public sealed class Recorder
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public void Record() => Interlocked.Increment(ref _calls);
    }

    /// <summary>
    /// Allows every read of products and records that it ran.
    /// </summary>
    /// <param name="recorder">The recorder.</param>
    public sealed class RecordingAuthorizer(Recorder recorder) : IAuthorize<Product>
    {
        public ValueTask<HookResult> Authorize(AuthorizeContext context)
        {
            recorder.Record();
            return HookResult.Continue;
        }
    }
}

/// <summary>
/// <see cref="NestingTests"/> on the Microsoft container, with the plain context registration.
/// </summary>
public sealed class MicrosoftNestingTests : NestingTests
{
    protected override TestContainer Container => TestContainer.Microsoft;
}
