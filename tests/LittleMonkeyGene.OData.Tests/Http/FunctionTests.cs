using System.Globalization;
using System.Net;
using System.Text.Json;
using LittleMonkeyGene.OData.Tests.Models;
using LittleMonkeyGene.Testing.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.OData.Tests.Http;

public sealed record Span(double From, double? To);

public sealed record JoinArgs(IReadOnlyList<string> Words);

/// <summary>
/// An unbound function over a collection of a non-nullable reference type.
/// </summary>
public sealed class Join : IFunction<JoinArgs, string>
{
    public string Invoke(JoinArgs args, FunctionContext context) => string.Join(" ", args.Words);
}

public sealed record TallyArgs(ProductStatus Status, IReadOnlyList<int> Counts, Span Window, string? Note);

/// <summary>
/// An unbound function that echoes its arguments, to show how each kind of parameter arrives.
/// </summary>
public sealed class Tally : IFunction<TallyArgs, string>
{
    public string Invoke(TallyArgs args, FunctionContext context)
        => string.Create(
            CultureInfo.InvariantCulture,
            $"{args.Status}|{string.Join(",", args.Counts)}|{args.Window.From}-{args.Window.To?.ToString(CultureInfo.InvariantCulture) ?? "open"}|{args.Note ?? "none"}");
}

public sealed record NameArgs(string Name);

/// <summary>
/// An unbound function with an entity result: the product with a name, or none.
/// </summary>
public sealed class ProductNamed : IFunction<NameArgs, Product?>
{
    public Product? Invoke(NameArgs args, FunctionContext context)
        => context.Query.Set<Product>().FirstOrDefault(p => p.Name == args.Name);
}

public sealed record PriceyArgs(double MinPrice);

/// <summary>
/// An unbound function with an entity-list result, cheapest first.
/// </summary>
public sealed class Pricey : IFunction<PriceyArgs, IReadOnlyList<Product>>
{
    public IReadOnlyList<Product> Invoke(PriceyArgs args, FunctionContext context)
        => [.. context.Query.Set<Product>().Where(p => p.Price >= args.MinPrice).OrderByDescending(p => p.Price)];
}

/// <summary>
/// A composable function over the products, for a model whose products deny reading.
/// </summary>
public sealed class Cheap : IFunction<PriceyArgs, IQueryable<Product>>
{
    public IQueryable<Product> Invoke(PriceyArgs args, FunctionContext context)
        => context.Query.Set<Product>().Where(p => p.Price <= args.MinPrice);
}

/// <summary>
/// An unbound function with a collection of primitives.
/// </summary>
public sealed class Words : IFunction<NoArgs, IReadOnlyList<string>>
{
    public IReadOnlyList<string> Invoke(NoArgs args, FunctionContext context) => ["a", "b"];
}

/// <summary>
/// An unbound function with a collection of complex values.
/// </summary>
public sealed class Spans : IFunction<NoArgs, IReadOnlyList<Span>>
{
    public IReadOnlyList<Span> Invoke(NoArgs args, FunctionContext context) => [new Span(1, 2), new Span(3, null)];
}

public sealed record Digest(ProductStatus Status, Span Window, Span? Gap, IReadOnlyList<int> Counts, IReadOnlyList<Span> Parts, IReadOnlyList<int>? More, IReadOnlyList<Span>? Extra);

/// <summary>
/// An unbound function with a complex value holding every kind of member.
/// </summary>
public sealed class Summary : IFunction<NoArgs, Digest>
{
    public Digest Invoke(NoArgs args, FunctionContext context)
        => new(ProductStatus.Retired, new Span(1, null), null, [1, 2], [new Span(5, 6)], null, null);
}

/// <summary>
/// Hides retired products, except from what an operation reads.
/// </summary>
public sealed class RetiredHiddenOutsideOperations : IFilter<Product>
{
    public System.Linq.Expressions.Expression<Func<Product, bool>> Filter(ReadContext context)
        => context.Invocation is null ? p => p.Status != ProductStatus.Retired : p => true;
}

/// <summary>
/// Denies every read of products.
/// </summary>
public sealed class DenyProductReads : IAuthorize<Product>
{
    public ValueTask<HookResult> Authorize(AuthorizeContext context)
        => context.Operation == Operation.Read ? HookResult.Reject(ProblemKind.Forbidden, "No reading products.") : HookResult.Continue;
}

/// <summary>
/// Denies every read of categories.
/// </summary>
public sealed class DenyCategoryReads : IAuthorize<Category>
{
    public ValueTask<HookResult> Authorize(AuthorizeContext context)
        => context.Operation == Operation.Read ? HookResult.Reject(ProblemKind.Forbidden, "No reading categories.") : HookResult.Continue;
}

/// <summary>
/// An unbound function with an entity result whose type has a concurrency token.
/// </summary>
public sealed class FirstAccount : IFunction<NoArgs, Account?>
{
    public Account? Invoke(NoArgs args, FunctionContext context)
        => context.Query.Set<Account>().OrderBy(a => a.Id).FirstOrDefault();
}

/// <summary>
/// An unbound function with a long entity-list result in an order that is not the key's.
/// </summary>
public sealed class BulkDescending : IFunction<NoArgs, IReadOnlyList<Product>>
{
    public IReadOnlyList<Product> Invoke(NoArgs args, FunctionContext context)
        => [.. context.Query.Set<Product>().Where(p => p.Name.StartsWith("Bulk")).OrderByDescending(p => p.Name)];
}

/// <summary>
/// An unbound function with a list of categories, to expand their products.
/// </summary>
public sealed class Shelves : IFunction<NoArgs, IReadOnlyList<Category>>
{
    public IReadOnlyList<Category> Invoke(NoArgs args, FunctionContext context) => [.. context.Query.Set<Category>()];
}

/// <summary>
/// A composable function over the categories, to expand their products.
/// </summary>
public sealed class ShelfQuery : IFunction<NoArgs, IQueryable<Category>>
{
    public IQueryable<Category> Invoke(NoArgs args, FunctionContext context) => context.Query.Set<Category>();
}

public sealed class FunctionTests
{
    private const string Namespace = "LittleMonkeyGene.Samples.Shop";
    private const string TestNamespace = "LittleMonkeyGene.OData.Tests.Models";

    // Tenant 1 sees the hammer (10) and the saw (20) of ShopSeed; the drill (30) is tenant 2's, and the rake (8) is
    // retired and hidden from everyone.
    private const int AtLeastTen = 2;
    private const int AtLeastFifteen = 1;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Unbound_function_returns_a_scalar()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().GetAsync("/odata/PriceCount(minPrice=10)", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        json.RootElement.GetProperty("@odata.context").GetString().Should().EndWith("/odata/$metadata#Edm.Int32");
        json.RootElement.GetProperty("value").GetInt32().Should().Be(AtLeastTen);
    }

    [Fact]
    public async Task Qualified_name_resolves()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().GetAsync($"/odata/{Namespace}.PriceCount(minPrice=10)", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        json.RootElement.GetProperty("value").GetInt32().Should().Be(AtLeastTen);
    }

    [Fact]
    public async Task Names_match_case_insensitively_when_nothing_matches_exactly()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().GetAsync("/odata/pricecount(MinPrice=10)", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        json.RootElement.GetProperty("value").GetInt32().Should().Be(AtLeastTen);
    }

    [Fact]
    public async Task Alias_parameter()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().GetAsync("/odata/PriceCount(minPrice=@p)?@p=15", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        json.RootElement.GetProperty("value").GetInt32().Should().Be(AtLeastFifteen);
    }

    [Fact]
    public async Task Undefined_alias_is_400()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().GetAsync("/odata/PriceCount(minPrice=@p)", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var error = await ErrorOf(response);
        error.Code.Should().Be("BadRequest");
        error.Message.Should().Be("The parameter alias @p is not defined.");
    }

    [Theory]
    [InlineData("/odata/PriceCount()")]
    [InlineData("/odata/PriceCount")]
    public async Task Missing_parameter_is_400(string url)
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().GetAsync(url, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var error = await ErrorOf(response);
        error.Code.Should().Be("BadRequest");
        error.Message.Should().Be("The parameter minPrice of PriceCount is required.");
    }

    [Theory]
    [InlineData("/odata/PriceCount(minPrice=null)")]
    [InlineData("/odata/PriceCount(minPrice=@p)?@p=null")]
    public async Task Null_for_a_required_parameter_is_400(string url)
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().GetAsync(url, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorOf(response)).Message.Should().Be("Cannot bind the literal 'null' to the non-nullable type 'Edm.Double'. Non-nullable types must have a value.");
    }

    [Fact]
    public async Task Enum_collection_and_record_parameters_arrive_converted()
    {
        await using var host = await TallyHostAsync();

        var inline = await host.Client.GetAsync(
            "/odata/Tally(status=LittleMonkeyGene.OData.Tests.Models.ProductStatus'Retired',counts=[1,2],window={\"From\":1.5,\"To\":4},note='hi')",
            Ct);
        var aliased = await host.Client.GetAsync(
            "/odata/Tally(status=@s,counts=@c,window=@w,note=null)?@s=LittleMonkeyGene.OData.Tests.Models.ProductStatus'Active'&@c=[]&@w={\"From\":2}",
            Ct);

        inline.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var json = await Json(inline))
        {
            json.RootElement.GetProperty("@odata.context").GetString().Should().EndWith("/odata/$metadata#Edm.String");
            json.RootElement.GetProperty("value").GetString().Should().Be("Retired|1,2|1.5-4|hi");
        }

        aliased.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var json = await Json(aliased))
        {
            json.RootElement.GetProperty("value").GetString().Should().Be("Active||2-open|none");
        }
    }

    [Theory]
    [InlineData("/odata/Tally(status=LittleMonkeyGene.OData.Tests.Models.ProductStatus'Active',counts=[1],window={\"To\":1},note=null)", "The parameter From of Tally is required.")]
    [InlineData("/odata/Tally(status=LittleMonkeyGene.OData.Tests.Models.ProductStatus'Active',counts=[1],window={\"From\":1,\"Wide\":true},note=null)", "The parameter window has no member Wide.")]
    [InlineData("/odata/Tally(status=LittleMonkeyGene.OData.Tests.Models.ProductStatus'Active',counts=[1.5],window={\"From\":1},note=null)", "Cannot bind the literal '1.5' to the expected type 'Edm.Int32'.")]
    public async Task Invalid_structured_parameters_are_400(string url, string message)
    {
        await using var host = await TallyHostAsync();

        var response = await host.Client.GetAsync(url, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorOf(response)).Message.Should().Be(message);
    }

    [Fact]
    public async Task Invalid_parameter_value_is_400()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().GetAsync("/odata/PriceCount(minPrice='ten')", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorOf(response)).Message.Should().Be("Cannot bind the literal ''ten'' to the expected type 'Edm.Double'.");
    }

    [Fact]
    public async Task Null_in_a_collection_parameter_is_400()
    {
        await using var host = await TallyHostAsync();

        var joined = await host.Client.GetAsync("/odata/Join(words=['a','b'])", Ct);
        var withNull = await host.Client.GetAsync("/odata/Join(words=['a',null])", Ct);

        joined.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var json = await Json(joined))
        {
            json.RootElement.GetProperty("value").GetString().Should().Be("a b");
        }

        // The EDM declares the elements non-nullable, so ODataLib refuses the null before the adapter sees it.
        withNull.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorOf(withNull)).Message.Should().Be("Cannot bind the literal 'null' to the non-nullable type 'Edm.String'. Non-nullable types must have a value.");
    }

    [Fact]
    public async Task Composable_function_with_query_options()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().GetAsync(
            "/odata/CheapProducts(maxPrice=100)?$filter=Discontinued eq false&$orderby=Name&$select=Name&$count=true", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        json.RootElement.GetProperty("@odata.context").GetString().Should().EndWith("/odata/$metadata#Products(Name)");
        json.RootElement.GetProperty("@odata.count").GetInt64().Should().Be(1);
        Names(json).Should().Equal("Hammer");
        Members(json.RootElement.GetProperty("value")[0]).Should().BeEquivalentTo("Id", "Name");
    }

    [Fact]
    public async Task Composable_function_with_expand()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().GetAsync("/odata/CheapProducts(maxPrice=100)?$expand=Category&$orderby=Name", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        Names(json).Should().Equal("Hammer", "Saw");
        json.RootElement.GetProperty("value").EnumerateArray()
            .Select(p => p.GetProperty("Category").GetProperty("Name").GetString())
            .Should().Equal("Tools", "Tools");
    }

    [Fact]
    public async Task Composable_function_count_segment()
    {
        await using var shop = await ShopFactory.StartAsync();
        var client = shop.Client();

        var all = await client.GetAsync("/odata/CheapProducts(maxPrice=100)/$count", Ct);
        var filtered = await client.GetAsync("/odata/CheapProducts(maxPrice=100)/$count?$filter=Discontinued eq true", Ct);

        all.StatusCode.Should().Be(HttpStatusCode.OK);
        all.Content.Headers.ContentType!.MediaType.Should().Be("text/plain");
        (await all.Content.ReadAsStringAsync(Ct)).Should().Be("2");
        (await filtered.Content.ReadAsStringAsync(Ct)).Should().Be("1");
    }

    [Fact]
    public async Task Next_link_of_a_composable_function_repeats_the_call()
    {
        // Tenant 1 sees 200 Bulk products at 1, 48 Spare products at 2, the hammer and the saw; the page size is 100.
        await using var shop = await ShopFactory.StartAsync(bulkProducts: 248);
        var client = shop.Client();

        var first = await client.GetAsync("/odata/CheapProducts(maxPrice=@max)?@max=1&$filter=Name ne 'Bulk001'&$count=true", Ct);

        first.StatusCode.Should().Be(HttpStatusCode.OK);
        using var page1 = await Json(first);
        page1.RootElement.GetProperty("@odata.count").GetInt64().Should().Be(199);
        var next = page1.RootElement.GetProperty("@odata.nextLink").GetString()!;
        Uri.UnescapeDataString(next).Should().Contain("/odata/CheapProducts(maxPrice=@max)?")
            .And.Contain("@max=1").And.Contain("$filter=Name ne 'Bulk001'").And.Contain("$skip=100");

        var second = await client.GetAsync(next, Ct);

        second.StatusCode.Should().Be(HttpStatusCode.OK);
        using var page2 = await Json(second);
        page2.RootElement.TryGetProperty("@odata.nextLink", out _).Should().BeFalse();
        var names = Names(page1).Concat(Names(page2)).ToList();
        names.Should().HaveCount(199).And.OnlyHaveUniqueItems().And.NotContain("Bulk001");
        names.Should().OnlyContain(n => n!.StartsWith("Bulk", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("/odata/PriceCount(minPrice=10)?$format=json")]
    [InlineData("/odata/CheapProducts(maxPrice=100)?$format=json")]
    [InlineData("/odata/Categories(1)/CategorySummary()?$format=application/json")]
    public async Task Format_is_accepted_on_operation_results(string url)
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().GetAsync(url, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/json");
    }

    [Fact]
    public async Task Next_link_keeps_the_last_value_of_a_repeated_alias()
    {
        await using var shop = await ShopFactory.StartAsync(bulkProducts: 248);
        var client = shop.Client();

        var first = await client.GetAsync("/odata/CheapProducts(maxPrice=@max)?@max=0.5&@max=1", Ct);

        first.StatusCode.Should().Be(HttpStatusCode.OK);
        using var page1 = await Json(first);
        var next = Uri.UnescapeDataString(page1.RootElement.GetProperty("@odata.nextLink").GetString()!);
        next.Should().Contain("@max=1&").And.NotContain("0.5");
        var second = await client.GetAsync(next, Ct);
        second.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Bound_function_returns_a_complex_value()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().GetAsync("/odata/Categories(1)/CategorySummary()", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        json.RootElement.GetProperty("@odata.context").GetString().Should().EndWith($"/odata/$metadata#{Namespace}.CategoryStats");

        // The hammer (10) and the saw (20); the drill is tenant 2's.
        json.RootElement.GetProperty("Products").GetInt32().Should().Be(2);
        json.RootElement.GetProperty("AveragePrice").GetDouble().Should().Be(15);
    }

    [Theory]
    [InlineData("/odata/Categories(3)/CategorySummary()")]
    [InlineData("/odata/Categories(99)/CategorySummary()")]
    public async Task Bound_function_on_a_hidden_entity_is_404(string url)
    {
        // Category 3 is the archive, which ArchivedCategoryFilter hides; category 99 does not exist.
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client(tenant: "2").GetAsync(url, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ErrorOf(response)).Code.Should().Be("NotFound");
    }

    [Theory]
    [InlineData("/odata/PriceCount(minPrice=10)?$top=1", "$top cannot be applied to the result of PriceCount.")]
    [InlineData("/odata/PriceCount(minPrice=10)?$filter=true", "$filter cannot be applied to the result of PriceCount.")]
    [InlineData("/odata/PriceCount(minPrice=10)?$select=Name", "$select cannot be applied to the result of PriceCount.")]
    [InlineData("/odata/Categories(1)/CategorySummary()?$select=Products", "$select cannot be applied to the result of CategorySummary.")]
    [InlineData("/odata/Categories(1)/CategorySummary()?$COUNT=true", "$COUNT cannot be applied to the result of CategorySummary.")]
    public async Task Query_option_on_a_value_result_is_400(string url, string message)
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().GetAsync(url, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var error = await ErrorOf(response);
        error.Code.Should().Be("BadRequest");
        error.Message.Should().Be(message);
    }

    [Fact]
    public async Task Function_result_hides_filtered_rows()
    {
        await using var shop = await ShopFactory.StartAsync();

        var tenant1 = await shop.Client().GetAsync("/odata/CheapProducts(maxPrice=100)?$orderby=Name", Ct);
        var tenant2 = await shop.Client(tenant: "2").GetAsync("/odata/CheapProducts(maxPrice=100)?$orderby=Name", Ct);

        // The drill is tenant 2's; the rake is retired and hidden from everyone.
        using (var json = await Json(tenant1))
        {
            Names(json).Should().Equal("Hammer", "Saw");
        }

        using (var json = await Json(tenant2))
        {
            Names(json).Should().Equal("Drill", "Lantern");
        }
    }

    [Fact]
    public async Task Denied_result_type_is_403()
    {
        await using var host = await ShapesHostAsync(products: p => p.Authorize<DenyProductReads>());
        var client = host.Client;

        var composed = await client.GetAsync("/odata/Cheap(minPrice=100)", Ct);
        var entity = await client.GetAsync("/odata/ProductNamed(name='Hammer')", Ct);
        var list = await client.GetAsync("/odata/Pricey(minPrice=0)", Ct);

        foreach (var response in new[] { composed, entity, list })
        {
            response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await ErrorOf(response)).Message.Should().Be("No reading products.");
        }
    }

    [Fact]
    public async Task Entity_result()
    {
        await using var host = await ShapesHostAsync();

        var response = await host.Client.GetAsync("/odata/ProductNamed(name='Hammer')", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        json.RootElement.GetProperty("@odata.context").GetString().Should().EndWith("/odata/$metadata#Products/$entity");
        json.RootElement.GetProperty("Name").GetString().Should().Be("Hammer");
        json.RootElement.GetProperty("Price").GetDouble().Should().Be(10);
    }

    [Theory]
    [InlineData("/odata/ProductNamed(name='Nothing')")]
    [InlineData("/odata/ProductNamed(name='Rake')")]
    [InlineData("/odata/ProductNamed(name='Rake')?$select=Name")]
    [InlineData("/odata/ProductNamed(name='Rake')?$expand=Category")]
    public async Task Missing_or_hidden_entity_result_is_204(string url)
    {
        // The rake is retired: the function sees it, but what leaves the function is read again through the filters.
        await using var host = await ShapesHostAsync();

        var response = await host.Client.GetAsync(url, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Entity_result_with_select_and_expand()
    {
        await using var host = await ShapesHostAsync();

        var response = await host.Client.GetAsync("/odata/ProductNamed(name='Hammer')?$select=Name&$expand=Category", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        json.RootElement.GetProperty("@odata.context").GetString().Should().EndWith("/odata/$metadata#Products(Name,Category())/$entity");
        Members(json.RootElement).Should().BeEquivalentTo("Id", "Name", "Category");
        json.RootElement.GetProperty("Category").GetProperty("Name").GetString().Should().Be("Tools");
    }

    [Fact]
    public async Task Factory_bug_is_500_not_400()
    {
        // Only the table's refusal of a required parameter is a bad request; any other exception of the factory is a
        // bug in the table, answered without detail.
        await using var host = await LedgerHost.StartAsync(
            model: m => m.Function<FirstAccount, NoArgs, Account?>("FirstAccount"),
            services: s => s
                .AddScoped<FirstAccount>()
                .AddSingleton(new OperationTable<LedgerContext>(
                    () => [new OperationEntry<NoArgs>("FirstAccount", typeof(FirstAccount), null, [], [], true, _ => throw new ArgumentNullException("values"))])));

        var result = await host.Client.GetAsync("/odata/FirstAccount()", Ct);

        result.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        (await result.Content.ReadAsStringAsync(Ct)).Should().NotContain("values");
    }

    [Fact]
    public async Task Entity_result_carries_its_etag()
    {
        await using var host = await LedgerHost.StartAsync(
            model: m => m.Function<FirstAccount, NoArgs, Account?>("FirstAccount"),
            services: s => s
                .AddScoped<FirstAccount>()
                .AddSingleton(new OperationTable<LedgerContext>(
                    () => [new OperationEntry<NoArgs>("FirstAccount", typeof(FirstAccount), null, [], [], true, _ => NoArgs.Value)])));

        var read = await host.Client.GetAsync("/odata/Accounts(1)", Ct);
        var result = await host.Client.GetAsync("/odata/FirstAccount()", Ct);

        result.StatusCode.Should().Be(HttpStatusCode.OK);
        var expected = read.Headers.ETag!.ToString();
        result.Headers.ETag!.ToString().Should().Be(expected);
        using var json = await Json(result);
        json.RootElement.GetProperty("@odata.etag").GetString().Should().Be(expected);
    }

    [Fact]
    public async Task Entity_result_with_expand_carries_its_etag()
    {
        await using var host = await LedgerHost.StartAsync(
            model: m => m.Function<FirstAccount, NoArgs, Account?>("FirstAccount"),
            services: s => s
                .AddScoped<FirstAccount>()
                .AddSingleton(new OperationTable<LedgerContext>(
                    () => [new OperationEntry<NoArgs>("FirstAccount", typeof(FirstAccount), null, [], [], true, _ => NoArgs.Value)])));

        var read = await host.Client.GetAsync("/odata/Accounts(1)", Ct);
        var result = await host.Client.GetAsync("/odata/FirstAccount()?$expand=Postings", Ct);

        result.StatusCode.Should().Be(HttpStatusCode.OK, await result.Content.ReadAsStringAsync(Ct));
        using var json = await Json(result);
        json.RootElement.GetProperty("@odata.etag").GetString().Should().Be(read.Headers.ETag!.ToString());
        json.RootElement.GetProperty("Postings").GetArrayLength().Should().Be(2);
    }

    [Fact]
    public async Task Entity_list_result()
    {
        await using var host = await ShapesHostAsync();

        var response = await host.Client.GetAsync("/odata/Pricey(minPrice=0)", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        json.RootElement.GetProperty("@odata.context").GetString().Should().EndWith("/odata/$metadata#Products");

        // The function's order, priciest first; the rake is read again through the filters, which hide it.
        Names(json).Should().Equal("Saw", "Hammer");
    }

    [Theory]
    [InlineData("/odata/Pricey(minPrice=0)?$select=Name", false)]
    [InlineData("/odata/Pricey(minPrice=0)?$select=Name&$expand=Category", true)]
    public async Task Entity_list_result_with_select_and_expand_keeps_the_function_order(string url, bool expanded)
    {
        await using var host = await ShapesHostAsync();

        var response = await host.Client.GetAsync(url, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        Names(json).Should().Equal("Saw", "Hammer");
        foreach (var item in json.RootElement.GetProperty("value").EnumerateArray())
        {
            Members(item).Should().BeEquivalentTo(expanded ? ["Id", "Name", "Category"] : ["Id", "Name"]);
            if (expanded)
            {
                item.GetProperty("Category").GetProperty("Name").GetString().Should().Be("Tools");
            }
        }
    }

    [Fact]
    public async Task Long_entity_list_result_with_expand_is_read_in_chunks_in_the_function_order()
    {
        // 150 entities: two chunks of keys, each well under SQL Server's parameter limit; the page must hold them all.
        await using var host = await ShapesHostAsync(bulk: 150, configure: o => o.PageSize = 200);

        var response = await host.Client.GetAsync("/odata/BulkDescending()?$expand=Category", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        Names(json).Should().Equal(Enumerable.Range(1, 150).Reverse().Select(i => (string?)$"Bulk{i:D3}"));
        json.RootElement.GetProperty("value").EnumerateArray()
            .Should().AllSatisfy(p => p.GetProperty("Category").GetProperty("Name").GetString().Should().Be("Tools"));
    }

    [Theory]
    [InlineData("/odata/Shelves()?$expand=Products($orderby=Name)")]
    [InlineData("/odata/ShelfQuery()?$expand=Products($orderby=Name)")]
    public async Task Nested_next_link_of_an_operation_result_addresses_the_entity_set(string url)
    {
        await using var host = await ShapesHostAsync(configure: o => o.ExpandPageSize = 1);

        var response = await host.Client.GetAsync(url, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        var tools = json.RootElement.GetProperty("value")[0];
        tools.GetProperty("Products").EnumerateArray().Select(p => p.GetProperty("Name").GetString()).Should().Equal("Hammer");
        var next = tools.GetProperty("Products@odata.nextLink").GetString()!;
        Uri.UnescapeDataString(next).Should().Contain("/odata/Categories(1)/Products?");

        var followed = await host.Client.GetAsync(next, Ct);

        followed.StatusCode.Should().Be(HttpStatusCode.OK);
        using var page = await Json(followed);
        Names(page).Should().Equal("Saw");
    }

    [Fact]
    public async Task Paging_option_on_an_entity_list_result_is_400()
    {
        await using var host = await ShapesHostAsync();

        var response = await host.Client.GetAsync("/odata/Pricey(minPrice=0)?$top=1", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorOf(response)).Message.Should().Be("$top cannot be applied to the result of Pricey.");
    }

    [Fact]
    public async Task Collection_of_primitives()
    {
        await using var host = await ShapesHostAsync();

        var response = await host.Client.GetAsync("/odata/Words()", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        json.RootElement.GetProperty("@odata.context").GetString().Should().EndWith("/odata/$metadata#Collection(Edm.String)");
        json.RootElement.GetProperty("value").EnumerateArray().Select(e => e.GetString()).Should().Equal("a", "b");
    }

    [Fact]
    public async Task Collection_of_complex_values()
    {
        await using var host = await ShapesHostAsync();

        var response = await host.Client.GetAsync("/odata/Spans()", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        json.RootElement.GetProperty("@odata.context").GetString().Should().EndWith($"/odata/$metadata#Collection({TestNamespace}.Span)");
        var spans = json.RootElement.GetProperty("value").EnumerateArray().ToList();
        spans.Should().HaveCount(2);
        spans[0].GetProperty("From").GetDouble().Should().Be(1);
        spans[0].GetProperty("To").GetDouble().Should().Be(2);
        spans[1].GetProperty("To").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Complex_value_with_every_kind_of_member()
    {
        await using var host = await ShapesHostAsync();

        var response = await host.Client.GetAsync("/odata/Summary()", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        var root = json.RootElement;
        root.GetProperty("@odata.context").GetString().Should().EndWith($"/odata/$metadata#{TestNamespace}.Digest");
        root.GetProperty("Status").GetString().Should().Be("Retired");
        root.GetProperty("Window").GetProperty("From").GetDouble().Should().Be(1);
        root.GetProperty("Window").GetProperty("To").ValueKind.Should().Be(JsonValueKind.Null);
        root.GetProperty("Gap").ValueKind.Should().Be(JsonValueKind.Null);
        root.GetProperty("Counts").EnumerateArray().Select(e => e.GetInt32()).Should().Equal(1, 2);
        root.GetProperty("Parts").EnumerateArray().Select(e => e.GetProperty("From").GetDouble()).Should().Equal(5);

        // Null collections are written as empty ones.
        root.GetProperty("More").GetArrayLength().Should().Be(0);
        root.GetProperty("Extra").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Unknown_extra_parameter_is_404()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().GetAsync("/odata/PriceCount(minPrice=10,other=1)", Ct);

        // No overload of PriceCount takes these parameters, so ODataLib finds no such resource.
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ErrorOf(response)).Message.Should().Be("Resource not found for the segment 'PriceCount'.");
    }

    [Fact]
    public async Task Alias_cycle_is_400()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().GetAsync("/odata/PriceCount(minPrice=@p)?@p=@p", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorOf(response)).Code.Should().Be("BadRequest");
    }

    [Fact]
    public async Task POST_to_a_function_is_405_with_Allow_GET()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().PostAsync("/odata/PriceCount(minPrice=10)", new StringContent("{}"), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
        response.Content.Headers.Allow.Should().Equal("GET");
        var error = await ErrorOf(response);
        error.Code.Should().Be("MethodNotAllowed");
        error.Message.Should().Be("The function PriceCount answers GET only.");
    }

    [Fact]
    public async Task Wrong_methods_on_operations_are_405()
    {
        await using var shop = await ShopFactory.StartAsync();
        var client = shop.Client();

        var patch = await client.PatchAsync("/odata/PriceCount(minPrice=10)", new StringContent("{}"), Ct);
        var get = await client.GetAsync("/odata/Products(1)/Discontinue", Ct);
        var delete = await client.DeleteAsync("/odata/Products(1)/Discontinue", Ct);

        patch.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
        patch.Content.Headers.Allow.Should().Equal("GET");
        foreach (var response in new[] { get, delete })
        {
            response.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
            response.Content.Headers.Allow.Should().Equal("POST");
            (await ErrorOf(response)).Message.Should().Be("The action Discontinue answers POST only.");
        }
    }

    [Theory]
    [InlineData("/odata/PriceCount(minPrice=10)/$value")]
    [InlineData("/odata/PriceCount(minPrice=10)/$count")]
    [InlineData("/odata/PriceCount(minPrice=10)/Name")]
    public async Task Segment_after_a_function_is_404(string url)
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().GetAsync(url, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var error = await ErrorOf(response);
        error.Code.Should().Be("NotFound");
        error.Message.Should().Be("Nothing can follow the operation PriceCount in the path.");
    }

    [Fact]
    public async Task Refused_paths_keep_their_own_error()
    {
        await using var shop = await ShopFactory.StartAsync();
        var client = shop.Client();

        var nope = await client.GetAsync("/odata/Products(1)/Category/Nope", Ct);
        var one = await client.GetAsync("/odata/Products/x", Ct);
        var several = await client.GetAsync("/odata/Products" + string.Concat(Enumerable.Repeat("/x", 50)), Ct);
        var started = System.Diagnostics.Stopwatch.StartNew();
        var many = await client.GetAsync("/odata/Products" + string.Concat(Enumerable.Repeat("/x", 2000)), Ct);
        started.Stop();

        nope.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ErrorOf(nope)).Message.Should().Be("Resource not found for the segment 'Nope'.");
        several.StatusCode.Should().Be(one.StatusCode);
        (await ErrorOf(several)).Message.Should().Be((await ErrorOf(one)).Message);
        many.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorOf(many)).Message.Should().Be("Too many segments in URI.");
        started.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public void A_refused_path_is_parsed_again_at_most_once()
    {
        var junk = OperationPrefix.Split(string.Join('/', Enumerable.Repeat("x", 2000)));
        var lookups = 0;

        OperationPrefix.Length(junk, _ => ++lookups < 0).Should().BeNull();
        lookups.Should().Be(1999);
        OperationPrefix.Length(OperationPrefix.Split("Products(1)/Ns.PriceCount(minPrice=1)/x/y"), n => n == "PriceCount").Should().Be(2);
        OperationPrefix.Length(OperationPrefix.Split("Suppliers('a/b')/x"), _ => false).Should().BeNull();
        OperationPrefix.Split("Suppliers('a/b')/x").Should().Equal("Suppliers('a/b')", "x");
    }

    [Fact]
    public async Task Expanded_result_without_entities_authorizes_no_expanded_type()
    {
        // Nothing is read with the expansion, so a type the caller may not read answers no denial.
        await using var host = await ShapesHostAsync(categories: c => c.Authorize<DenyCategoryReads>());

        var none = await host.Client.GetAsync("/odata/ProductNamed(name='Nothing')?$expand=Category", Ct);
        var empty = await host.Client.GetAsync("/odata/Pricey(minPrice=1000)?$expand=Category", Ct);

        none.StatusCode.Should().Be(HttpStatusCode.NoContent, await none.Content.ReadAsStringAsync(Ct));
        empty.StatusCode.Should().Be(HttpStatusCode.OK, await empty.Content.ReadAsStringAsync(Ct));
        using var json = await Json(empty);
        json.RootElement.GetProperty("value").GetArrayLength().Should().Be(0);
    }

    private static Task<ODataTestHost> TallyHostAsync()
    {
        var span = SpanEntry();
        return ODataTestHost.StartAsync(
            model: m => m.Function<Tally, TallyArgs, string>("Tally").Function<Join, JoinArgs, string>("Join"),
            operations:
            [
                new OperationEntry<TallyArgs>(
                    "Tally",
                    typeof(Tally),
                    null,
                    [
                        new ParameterEntry("Status", typeof(ProductStatus), false, false, null),
                        new ParameterEntry("Counts", typeof(int), false, true, null),
                        new ParameterEntry("Window", typeof(Span), false, false, typeof(Span)),
                        new ParameterEntry("Note", typeof(string), true, false, null),
                    ],
                    [span],
                    false,
                    v => new TallyArgs(
                        (ProductStatus)v["Status"]!,
                        [.. ((System.Collections.IEnumerable)v["Counts"]!).Cast<int>()],
                        (Span)v["Window"]!,
                        v.TryGetValue("Note", out var note) ? (string?)note : null)),
                new OperationEntry<JoinArgs>(
                    "Join",
                    typeof(Join),
                    null,
                    [new ParameterEntry("Words", typeof(string), false, true, null)],
                    [],
                    false,
                    v => new JoinArgs([.. ((System.Collections.IEnumerable)v["Words"]!).Cast<string>()])),
            ],
            services: s => s.AddScoped<Tally>().AddScoped<Join>());
    }

    private static async Task<ODataTestHost> ShapesHostAsync(
        Action<EntityBuilder<Product>>? products = null,
        int bulk = 0,
        Action<ODataOptions>? configure = null,
        Action<EntityBuilder<Category>>? categories = null)
    {
        var span = SpanEntry();
        var report = new RecordEntry<Digest>(
            [
                new RecordMember<Digest>("Status", typeof(ProductStatus), false, false, null, r => r.Status),
                new RecordMember<Digest>("Window", typeof(Span), false, false, typeof(Span), r => r.Window),
                new RecordMember<Digest>("Gap", typeof(Span), true, false, typeof(Span), r => r.Gap),
                new RecordMember<Digest>("Counts", typeof(int), false, true, null, r => r.Counts),
                new RecordMember<Digest>("Parts", typeof(Span), false, true, typeof(Span), r => r.Parts),
                new RecordMember<Digest>("More", typeof(int), true, true, null, r => r.More),
                new RecordMember<Digest>("Extra", typeof(Span), true, true, typeof(Span), r => r.Extra),
            ],
            null);
        var host = await ODataTestHost.StartAsync(
            model: m => m
                .Reference<Product, Category>("Category", p => p.Category)
                .Collection<Category, Product>("Products", c => c.Products)
                .Function<BulkDescending, NoArgs, IReadOnlyList<Product>>("BulkDescending")
                .Function<Shelves, NoArgs, IReadOnlyList<Category>>("Shelves")
                .Function<ShelfQuery, NoArgs, IQueryable<Category>>("ShelfQuery")
                .Function<ProductNamed, NameArgs, Product?>("ProductNamed")
                .Function<Pricey, PriceyArgs, IReadOnlyList<Product>>("Pricey")
                .Function<Cheap, PriceyArgs, IQueryable<Product>>("Cheap")
                .Function<Words, NoArgs, IReadOnlyList<string>>("Words")
                .Function<Spans, NoArgs, IReadOnlyList<Span>>("Spans")
                .Function<Summary, NoArgs, Digest>("Summary"),
            products: p =>
            {
                p.Filter<RetiredHiddenOutsideOperations>();
                products?.Invoke(p);
            },
            categories: categories,
            operations:
            [
                new OperationEntry<NameArgs>(
                    "ProductNamed",
                    typeof(ProductNamed),
                    null,
                    [new ParameterEntry("Name", typeof(string), false, false, null)],
                    [],
                    true,
                    v => new NameArgs((string)v["Name"]!)),
                new OperationEntry<PriceyArgs>(
                    "Pricey",
                    typeof(Pricey),
                    null,
                    [new ParameterEntry("MinPrice", typeof(double), false, false, null)],
                    [],
                    false,
                    v => new PriceyArgs((double)v["MinPrice"]!)),
                new OperationEntry<PriceyArgs>(
                    "Cheap",
                    typeof(Cheap),
                    null,
                    [new ParameterEntry("MinPrice", typeof(double), false, false, null)],
                    [],
                    false,
                    v => new PriceyArgs((double)v["MinPrice"]!)),
                new OperationEntry<NoArgs>("BulkDescending", typeof(BulkDescending), null, [], [], false, _ => NoArgs.Value),
                new OperationEntry<NoArgs>("Shelves", typeof(Shelves), null, [], [], false, _ => NoArgs.Value),
                new OperationEntry<NoArgs>("ShelfQuery", typeof(ShelfQuery), null, [], [], false, _ => NoArgs.Value),
                new OperationEntry<NoArgs>("Words", typeof(Words), null, [], [], false, _ => NoArgs.Value),
                new OperationEntry<NoArgs>("Spans", typeof(Spans), null, [], [span], false, _ => NoArgs.Value),
                new OperationEntry<NoArgs>("Summary", typeof(Summary), null, [], [span, report], false, _ => NoArgs.Value),
            ],
            configure: configure,
            services: s => s
                .AddScoped<BulkDescending>()
                .AddScoped<Shelves>()
                .AddScoped<ShelfQuery>()
                .AddScoped<ProductNamed>()
                .AddScoped<Pricey>()
                .AddScoped<Cheap>()
                .AddScoped<Words>()
                .AddScoped<Spans>()
                .AddScoped<Summary>()
                .AddScoped<RetiredHiddenOutsideOperations>()
                .AddScoped<DenyProductReads>()
                .AddScoped<DenyCategoryReads>());
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<ShopContext>();
            var tools = new Category { Id = 1, Name = "Tools" };
            context.Products.AddRange(
                new Product { Id = 1, Name = "Hammer", Price = 10, Category = tools },
                new Product { Id = 2, Name = "Saw", Price = 20, Category = tools },
                new Product { Id = 3, Name = "Rake", Price = 8, Status = ProductStatus.Retired, Category = tools });
            context.Products.AddRange(Enumerable.Range(1, bulk).Select(i => new Product { Id = 100 + i, Name = $"Bulk{i:D3}", Price = 1, Category = tools }));
            await context.SaveChangesAsync(Ct);
        }

        return host;
    }

    private static RecordEntry<Span> SpanEntry()
        => new(
            [
                new RecordMember<Span>("From", typeof(double), false, false, null, w => w.From),
                new RecordMember<Span>("To", typeof(double), true, false, null, w => w.To),
            ],
            v => new Span((double)v["From"]!, v.TryGetValue("To", out var to) ? (double?)to : null));

    private static List<string?> Names(JsonDocument json)
        => [.. json.RootElement.GetProperty("value").EnumerateArray().Select(e => e.GetProperty("Name").GetString())];

    private static List<string> Members(JsonElement item)
        => [.. item.EnumerateObject().Select(p => p.Name).Where(n => !n.StartsWith('@'))];

    private static async Task<JsonDocument> Json(HttpResponseMessage response)
        => await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);

    private static async Task<(string? Code, string? Message)> ErrorOf(HttpResponseMessage response)
    {
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/json");
        using var json = await Json(response);
        var error = json.RootElement.GetProperty("error");
        return (error.GetProperty("code").GetString(), error.GetProperty("message").GetString());
    }
}
