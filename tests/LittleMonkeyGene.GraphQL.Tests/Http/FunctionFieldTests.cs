using System.Globalization;
using System.Text.Json;
using LittleMonkeyGene.Samples.Shop;
using LittleMonkeyGene.Testing;
using LittleMonkeyGene.Testing.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Account = LittleMonkeyGene.GraphQL.Tests.Models.Account;

namespace LittleMonkeyGene.GraphQL.Tests.Http;

public sealed record Interval(double From, double? To);

public sealed record EchoArgs(int Count, string? Note, Interval? Window);

/// <summary>
/// An unbound function of <see cref="LedgerHost"/> that echoes its arguments, one of them nullable and a nullable record.
/// </summary>
public sealed class Echo : IFunction<EchoArgs, string>
{
    public string Invoke(EchoArgs args, FunctionContext context)
    {
        var window = args.Window is { } w
            ? string.Create(CultureInfo.InvariantCulture, $"{w.From}-{(w.To is { } to ? to.ToString(CultureInfo.InvariantCulture) : "open")}")
            : "none";
        return string.Create(CultureInfo.InvariantCulture, $"{args.Count}|{args.Note ?? "none"}|{window}");
    }
}

/// <summary>
/// An unbound function of <see cref="LedgerHost"/> with an entity result.
/// </summary>
public sealed class FirstAccount : IFunction<NoArgs, Account?>
{
    public Account? Invoke(NoArgs args, FunctionContext context)
        => context.Query.Set<Account>().OrderBy(a => a.Id).FirstOrDefault();
}

/// <summary>
/// An unbound function of <see cref="LedgerHost"/> with an entity-list result.
/// </summary>
public sealed class AllAccounts : IFunction<NoArgs, IReadOnlyList<Account>>
{
    public IReadOnlyList<Account> Invoke(NoArgs args, FunctionContext context)
        => [.. context.Query.Set<Account>().OrderBy(a => a.Id)];
}

/// <summary>
/// A composable function of <see cref="GraphQLTestHost"/> that orders its products itself, cheapest first.
/// </summary>
public sealed class ByPrice : IFunction<NoArgs, IQueryable<Product>>
{
    public IQueryable<Product> Invoke(NoArgs args, FunctionContext context)
        => context.Query.Set<Product>().OrderBy(p => p.Price);
}

public sealed class FunctionFieldTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Scalar_function()
    {
        // Tenant 1 sees the hammer (10) and the saw (20) of ShopSeed; the drill (30) is tenant 2's, and the rake (8) is
        // retired and hidden from everyone.
        await using var host = await GraphQLTestHost.StartAsync();

        var response = await host.Client().QueryAsync("{ priceCount(minPrice: 10) }", cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        response.Data.GetProperty("priceCount").GetInt32().Should().Be(2);
    }

    [Fact]
    public async Task Composable_function_with_where_order_and_nodes()
    {
        await using var host = await GraphQLTestHost.StartAsync();
        var client = host.Client();

        var all = await client.QueryAsync(
            "{ cheapProducts(maxPrice: 25, order: [{ price: DESC }]) { totalCount nodes { name } } }",
            cancellationToken: Ct);
        var filtered = await client.QueryAsync(
            "{ cheapProducts(maxPrice: 25, where: { discontinued: { eq: false } }) { totalCount nodes { name category { name } } } }",
            cancellationToken: Ct);
        var tenant2 = await host.Client(tenant: "2").QueryAsync(
            "{ cheapProducts(maxPrice: 25) { nodes { name } } }",
            cancellationToken: Ct);

        all.ErrorList.Should().BeEmpty();
        Names(all.Data.GetProperty("cheapProducts")).Should().Equal("Saw", "Hammer");
        all.Data.GetProperty("cheapProducts").GetProperty("totalCount").GetInt32().Should().Be(2);
        filtered.ErrorList.Should().BeEmpty();
        var hammer = filtered.Data.GetProperty("cheapProducts");
        Names(hammer).Should().Equal("Hammer");
        hammer.GetProperty("totalCount").GetInt32().Should().Be(1);
        hammer.GetProperty("nodes")[0].GetProperty("category").GetProperty("name").GetString().Should().Be("Tools");

        // The products' own filters apply on top of the function: tenant 2 sees its own lantern only.
        Names(tenant2.Data.GetProperty("cheapProducts")).Should().Equal("Lantern");
    }

    [Theory]
    [InlineData("")]
    [InlineData("order: [{ name: DESC }]")]
    public async Task Composable_function_pages_with_after(string order)
    {
        // The 200 bulk products cost 1, the 50 spares 2.
        await using var shop = await ShopFactory.StartAsync(bulkProducts: ShopSeed.SmokeBulkProducts);
        var client = shop.Client(tenant: "1");
        var expected = await client.QueryAsync(
            $"{{ products(first: 100 {order} where: {{ price: {{ lte: 1.5 }} }}) {{ nodes {{ id }} }} }}",
            cancellationToken: Ct);
        expected.ErrorList.Should().BeEmpty();

        var ids = new List<int>();
        var sizes = new List<int>();
        string? after = null;
        var hasNextPage = true;
        while (hasNextPage)
        {
            sizes.Count.Should().BeLessThan(3, "two pages hold 200 products");
            var argument = after is null ? string.Empty : $"after: \"{after}\"";
            var page = await client.QueryAsync(
                $"{{ cheapProducts(maxPrice: 1.5 first: 100 {order} {argument}) {{ totalCount edges {{ cursor node {{ id }} }} pageInfo {{ hasNextPage endCursor }} }} }}",
                cancellationToken: Ct);
            page.ErrorList.Should().BeEmpty();
            var products = page.Data.GetProperty("cheapProducts");
            var edges = products.GetProperty("edges").EnumerateArray().ToList();
            products.GetProperty("totalCount").GetInt32().Should().Be(200);
            ids.AddRange(edges.Select(e => e.GetProperty("node").GetProperty("id").GetInt32()));
            sizes.Add(edges.Count);
            after = products.GetProperty("pageInfo").GetProperty("endCursor").GetString();
            after.Should().Be(edges[^1].GetProperty("cursor").GetString());
            hasNextPage = products.GetProperty("pageInfo").GetProperty("hasNextPage").GetBoolean();
        }

        sizes.Should().Equal(100, 100);
        ids.Should().OnlyHaveUniqueItems().And.HaveCount(200);
        ids.Take(100).Should().Equal(
            expected.Data.GetProperty("products").GetProperty("nodes").EnumerateArray().Select(n => n.GetProperty("id").GetInt32()),
            "the function's pages follow the same ordering as the set's");
    }

    [Fact]
    public async Task Bound_function_returns_record()
    {
        await using var host = await GraphQLTestHost.StartAsync();

        var response = await host.Client().QueryAsync("{ categorySummaryCategory(id: 1) { products averagePrice } }", cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        var stats = response.Data.GetProperty("categorySummaryCategory");
        stats.GetProperty("products").GetInt32().Should().Be(2);
        stats.GetProperty("averagePrice").GetDouble().Should().Be(15);
    }

    [Theory]
    [InlineData(3)] // the archive, which ArchivedCategoryFilter hides
    [InlineData(99)] // no such category
    public async Task Bound_function_on_hidden_entity_is_null_with_NOT_FOUND(int id)
    {
        await using var host = await GraphQLTestHost.StartAsync();

        var response = await host.Client(tenant: "2").QueryAsync(
            $"{{ categorySummaryCategory(id: {id}) {{ products }} priceCount(minPrice: 0) }}",
            cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("NOT_FOUND");
        response.ErrorList[0].GetProperty("path")[0].GetString().Should().Be("categorySummaryCategory");
        response.Data.GetProperty("categorySummaryCategory").ValueKind.Should().Be(JsonValueKind.Null);
        response.Data.GetProperty("priceCount").GetInt32().Should().Be(2, "the other root field keeps its data");
    }

    [Fact]
    public async Task Omitted_nullable_argument_is_null()
    {
        await using var host = await StartLedgerAsync();

        var omitted = await host.QueryAsync("{ echo(count: 3) }");
        var given = await host.QueryAsync("""{ echo(count: 3, note: "hi", window: { from: 1.5 }) }""");
        var variables = await host.QueryAsync(
            "query($w: IntervalInput) { echo(count: 4, window: $w) }",
            new { w = new { from = 2, to = 4 } });

        omitted.ErrorList.Should().BeEmpty();
        omitted.Data.GetProperty("echo").GetString().Should().Be("3|none|none");
        given.ErrorList.Should().BeEmpty();
        given.Data.GetProperty("echo").GetString().Should().Be("3|hi|1.5-open", "the record's nullable member left out is null");
        variables.ErrorList.Should().BeEmpty();
        variables.Data.GetProperty("echo").GetString().Should().Be("4|none|2-4");
    }

    [Fact]
    public async Task Missing_required_argument_is_a_validation_error_without_a_code()
    {
        // Hot Chocolate's validation refuses the document before any resolver runs: a 400 whose error has no
        // extensions.code, not INVALID_ARGUMENT.
        await using var host = await GraphQLTestHost.StartAsync();

        var response = await host.Client().QueryAsync("{ priceCount }", cancellationToken: Ct);

        response.Status.Should().Be(System.Net.HttpStatusCode.BadRequest);
        response.Data.ValueKind.Should().Be(JsonValueKind.Undefined);
        response.ErrorCodes.Should().Equal([null]);
        response.ErrorList[0].GetProperty("message").GetString().Should().Be("The argument `minPrice` is required.");
    }

    [Fact]
    public async Task Factory_bug_is_INTERNAL_not_INVALID_ARGUMENT()
    {
        // Only the table's refusal of a required parameter is a bad argument; any other exception of the factory is a
        // bug in the table, answered without detail.
        await using var host = await StartLedgerAsync(_ => throw new ArgumentNullException("values"));

        var response = await host.QueryAsync("{ echo(count: 3) }");

        response.ErrorCodes.Should().Equal("INTERNAL");
        response.ErrorList[0].GetProperty("message").GetString().Should().Be("The server could not process the request.");
    }

    [Fact]
    public async Task Function_counts_against_root_fields()
    {
        await using var host = await GraphQLTestHost.StartAsync(options: o => o.MaxRootFieldsPerRequest = 32);
        var query = "{ " + string.Join(" ", Enumerable.Range(0, 33).Select(i => $"a{i}: priceCount(minPrice: 10)")) + " }";

        var response = await host.Client().QueryAsync(query, cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("INVALID_ARGUMENT");
        response.ErrorList[0].GetProperty("message").GetString().Should().Contain("more than 32 root fields");
        var values = Enumerable.Range(0, 33).Select(i => response.Data.GetProperty($"a{i}")).ToList();
        values.Count(v => v.ValueKind == JsonValueKind.Null).Should().Be(1);
        values.Where(v => v.ValueKind != JsonValueKind.Null).Should().AllSatisfy(v => v.GetInt32().Should().Be(2));
    }

    [Fact]
    public async Task Denied_result_type_is_AUTH_NOT_AUTHORIZED()
    {
        await using var host = await GraphQLTestHost.StartAsync(
            products: p => p.Authorize<DenyProductReads>(),
            services: s => s.AddScoped<DenyProductReads>());

        var response = await host.Client().QueryAsync(
            "{ cheapProducts(maxPrice: 100) { nodes { name } } priceCount(minPrice: 0) }",
            cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("AUTH_NOT_AUTHORIZED", "AUTH_NOT_AUTHORIZED");
        response.ErrorList.Should().AllSatisfy(e => e.GetProperty("message").GetString().Should().Be("No reading products."));
        response.Data.GetProperty("cheapProducts").ValueKind.Should().Be(JsonValueKind.Null);
        response.Data.GetProperty("priceCount").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Entity_results_are_read_again_with_their_selection()
    {
        // Account 2 is hidden by HiddenAccountFilter; account 1 has postings of 5 and 7.
        await using var host = await StartLedgerAsync();

        var response = await host.QueryAsync(
            "{ firstAccount { name postings { amount } } allAccounts { id name postings { amount } } }");

        response.ErrorList.Should().BeEmpty();
        var first = response.Data.GetProperty("firstAccount");
        first.GetProperty("name").GetString().Should().Be("First");
        first.GetProperty("postings").EnumerateArray().Select(p => p.GetProperty("amount").GetInt32()).Should().BeEquivalentTo([5, 7]);
        var all = response.Data.GetProperty("allAccounts").EnumerateArray().ToList();
        all.Select(a => a.GetProperty("id").GetInt32()).Should().Equal(1);
        all[0].GetProperty("postings").EnumerateArray().Select(p => p.GetProperty("amount").GetInt32()).Should().BeEquivalentTo([5, 7]);
    }

    [Fact]
    public async Task Entity_results_without_navigations_are_answered_as_read()
    {
        await using var host = await StartLedgerAsync();

        var response = await host.QueryAsync("{ firstAccount { id name balance } allAccounts { name } }");

        response.ErrorList.Should().BeEmpty();
        response.Data.GetProperty("firstAccount").GetProperty("balance").GetInt32().Should().Be(10);
        response.Data.GetProperty("allAccounts").EnumerateArray().Select(a => a.GetProperty("name").GetString()).Should().Equal("First");
    }

    [Fact]
    public async Task Entity_results_with_navigations_are_read_once_after_the_body()
    {
        await using var host = await StartLedgerAsync();

        var response = await host.QueryAsync("{ allAccounts { id postings { amount } } }");

        response.ErrorList.Should().BeEmpty();
        var all = response.Data.GetProperty("allAccounts").EnumerateArray().ToList();
        all.Select(a => a.GetProperty("id").GetInt32()).Should().Equal(1);
        all[0].GetProperty("postings").EnumerateArray().Select(p => p.GetProperty("amount").GetInt32()).Should().BeEquivalentTo([5, 7]);
        host.Commands.Should().HaveCount(2, "the body reads once, and Core reads the result once, with the field's selection");
    }

    [Fact]
    public async Task Entity_result_with_navigations_gives_its_concurrency_token()
    {
        await using var host = await StartLedgerAsync();

        var response = await host.QueryAsync("{ firstAccount { concurrencyToken postings { amount } } account(id: 1) { concurrencyToken } }");

        response.ErrorList.Should().BeEmpty();
        var token = response.Data.GetProperty("firstAccount").GetProperty("concurrencyToken").GetString();
        token.Should().NotBeNullOrEmpty();
        token.Should().Be(response.Data.GetProperty("account").GetProperty("concurrencyToken").GetString());
    }

    [Fact]
    public async Task Self_ordered_composable_function_keeps_its_order_on_the_first_page()
    {
        // Tenant 2 sees the drill (id 3, 30) and the lantern (id 4, 15): by price the lantern comes first, by key the
        // drill.
        await using var host = await StartByPriceAsync();
        var client = host.Client(tenant: "2");

        var all = await client.QueryAsync("{ byPrice { nodes { name } } }", cancellationToken: Ct);
        var first = await client.QueryAsync("{ byPrice(first: 1) { nodes { name } pageInfo { hasNextPage } } }", cancellationToken: Ct);

        all.ErrorList.Should().BeEmpty();
        Names(all.Data.GetProperty("byPrice")).Should().Equal("Lantern", "Drill");
        first.ErrorList.Should().BeEmpty();
        Names(first.Data.GetProperty("byPrice")).Should().Equal("Lantern");
        first.Data.GetProperty("byPrice").GetProperty("pageInfo").GetProperty("hasNextPage").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task Self_ordered_composable_function_refuses_after_without_order()
    {
        await using var host = await StartByPriceAsync();
        var client = host.Client(tenant: "2");
        var page = await client.QueryAsync("{ byPrice(first: 1) { pageInfo { endCursor } } }", cancellationToken: Ct);
        var cursor = page.Data.GetProperty("byPrice").GetProperty("pageInfo").GetProperty("endCursor").GetString();

        var response = await client.QueryAsync(
            $"{{ byPrice(first: 1, after: \"{cursor}\") {{ nodes {{ name }} }} priceCount(minPrice: 0) }}",
            cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("INVALID_ARGUMENT");
        response.ErrorList[0].GetProperty("message").GetString().Should().Be("byPrice orders its results itself; give 'order' to page it with 'after'.");
        response.Data.GetProperty("byPrice").ValueKind.Should().Be(JsonValueKind.Null);
        response.Data.GetProperty("priceCount").GetInt32().Should().Be(2);
    }

    [Fact]
    public async Task Self_ordered_composable_function_pages_with_after_and_order()
    {
        await using var host = await StartByPriceAsync();
        var client = host.Client(tenant: "2");

        var names = new List<string?>();
        string? after = null;
        var hasNextPage = true;
        while (hasNextPage)
        {
            names.Count.Should().BeLessThan(3);
            var argument = after is null ? string.Empty : $"after: \"{after}\"";
            var page = await client.QueryAsync(
                $"{{ byPrice(first: 1, order: {{ name: ASC }} {argument}) {{ nodes {{ name }} pageInfo {{ hasNextPage endCursor }} }} }}",
                cancellationToken: Ct);
            page.ErrorList.Should().BeEmpty();
            var byPrice = page.Data.GetProperty("byPrice");
            names.AddRange(Names(byPrice));
            after = byPrice.GetProperty("pageInfo").GetProperty("endCursor").GetString();
            hasNextPage = byPrice.GetProperty("pageInfo").GetProperty("hasNextPage").GetBoolean();
        }

        names.Should().Equal("Drill", "Lantern");
    }

    private static Task<GraphQLTestHost> StartByPriceAsync()
        => GraphQLTestHost.StartAsync(
            services: s => s.AddScoped<ByPrice>(),
            model: m => m.Function<ByPrice, NoArgs, IQueryable<Product>>("ByPrice"),
            operations: [new OperationEntry<NoArgs>("ByPrice", typeof(ByPrice), null, [], [], false, _ => NoArgs.Value)]);

    private static Task<LedgerHost> StartLedgerAsync(Func<IReadOnlyDictionary<string, object?>, EchoArgs>? echoArgs = null)
    {
        var window = new RecordEntry<Interval>(
            [
                new RecordMember<Interval>("From", typeof(double), false, false, null, r => r.From),
                new RecordMember<Interval>("To", typeof(double), true, false, null, r => r.To),
            ],
            v => new Interval((double)v["From"]!, v.TryGetValue("To", out var to) ? (double?)to : null));
        return LedgerHost.StartAsync(
            m => m
                .Function<Echo, EchoArgs, string>("Echo")
                .Function<FirstAccount, NoArgs, Account?>("FirstAccount")
                .Function<AllAccounts, NoArgs, IReadOnlyList<Account>>("AllAccounts"),
            [
                new OperationEntry<EchoArgs>(
                    "Echo",
                    typeof(Echo),
                    null,
                    [
                        new ParameterEntry("Count", typeof(int), false, false, null),
                        new ParameterEntry("Note", typeof(string), true, false, null),
                        new ParameterEntry("Window", typeof(Interval), true, false, typeof(Interval)),
                    ],
                    [window],
                    false,
                    echoArgs ?? CreateEchoArgs),
                new OperationEntry<NoArgs>("FirstAccount", typeof(FirstAccount), null, [], [], true, _ => NoArgs.Value),
                new OperationEntry<NoArgs>("AllAccounts", typeof(AllAccounts), null, [], [], false, _ => NoArgs.Value),
            ],
            s => s.AddScoped<Echo>().AddScoped<FirstAccount>().AddScoped<AllAccounts>());
    }

    private static EchoArgs CreateEchoArgs(IReadOnlyDictionary<string, object?> v)
        => new(
            (int)v["Count"]!,
            v.TryGetValue("Note", out var note) ? (string?)note : null,
            v.TryGetValue("Window", out var w) ? (Interval?)w : null);

    private static IEnumerable<string?> Names(JsonElement connection)
        => connection.GetProperty("nodes").EnumerateArray().Select(n => n.GetProperty("name").GetString());

    /// <summary>
    /// Denies every read of products.
    /// </summary>
    public sealed class DenyProductReads : IAuthorize<Product>
    {
        public ValueTask<HookResult> Authorize(AuthorizeContext context)
            => context.Operation == Operation.Read
                ? HookResult.Reject(ProblemKind.Forbidden, "No reading products.")
                : HookResult.Continue;
    }
}
