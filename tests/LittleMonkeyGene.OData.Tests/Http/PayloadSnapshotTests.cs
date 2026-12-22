using System.Net;
using System.Text;
using LittleMonkeyGene.OData.Tests.Models;
using LittleMonkeyGene.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.OData.Tests.Http;

/// <summary>
/// Pins the whole body and the named headers of every kind of answer, as the request handler writes them today, so that
/// the split of the handler into a parser and a dispatch cannot change a byte. Every fixture is seeded with fixed keys
/// and versions, so that the bodies are the same on every run.
/// </summary>
public sealed class PayloadSnapshotTests
{
    private const string Json = "application/json; odata.metadata=minimal; odata.streaming=true; IEEE754Compatible=false; charset=utf-8";

    private const string Order1Etag = "W/\"WyIwMDAwMDAwMC0wMDAwLTAwMDAtMDAwMC0wMDAwMDAwMDAwMDEiXQ\"";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Flat_feed_with_count_next_link_and_etags()
    {
        await using var host = await SalesHost.StartAsync(o => o.PageSize = 2);

        var response = await host.Client.GetAsync("/odata/Orders?$count=true", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        HeaderOf(response, "OData-Version").Should().Be("4.0");
        HeaderOf(response, "ETag").Should().BeNull();
        response.Content.Headers.ContentType!.ToString().Should().Be(Json);
        (await response.Content.ReadAsStringAsync(Ct)).Should().Be(
            """{"@odata.context":"http://localhost/odata/$metadata#Orders","@odata.count":26,"@odata.nextLink":"http://localhost/odata/Orders?$count=true&$skip=2","value":[{"@odata.etag":"W/\"WyIwMDAwMDAwMC0wMDAwLTAwMDAtMDAwMC0wMDAwMDAwMDAwMDEiXQ\"","Id":1,"CustomerId":1,"Number":"A-01","Placed":"2026-01-01T12:00:00Z","Version":"00000000-0000-0000-0000-000000000001","InternalNote":"Q7X9-01"},{"@odata.etag":"W/\"WyIwMDAwMDAwMC0wMDAwLTAwMDAtMDAwMC0wMDAwMDAwMDAwMDIiXQ\"","Id":2,"CustomerId":1,"Number":"A-02","Placed":"2026-01-02T12:00:00Z","Version":"00000000-0000-0000-0000-000000000002","InternalNote":"Q7X9-02"}]}""");
    }

    [Fact]
    public async Task Flat_entity()
    {
        await using var host = await SalesHost.StartAsync();

        var response = await host.Client.GetAsync("/odata/Orders(1)", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        HeaderOf(response, "OData-Version").Should().Be("4.0");
        HeaderOf(response, "ETag").Should().Be(Order1Etag);
        response.Content.Headers.ContentType!.ToString().Should().Be(Json);
        (await response.Content.ReadAsStringAsync(Ct)).Should().Be(
            """{"@odata.context":"http://localhost/odata/$metadata#Orders/$entity","@odata.etag":"W/\"WyIwMDAwMDAwMC0wMDAwLTAwMDAtMDAwMC0wMDAwMDAwMDAwMDEiXQ\"","Id":1,"CustomerId":1,"Number":"A-01","Placed":"2026-01-01T12:00:00Z","Version":"00000000-0000-0000-0000-000000000001","InternalNote":"Q7X9-01"}""");
    }

    [Fact]
    public async Task Insert_read_back_is_201_with_location()
    {
        await using var host = await SalesHost.StartAsync();

        var response = await SendAsync(host.Client, "POST", "/odata/Customers", """{"Name":"Cy"}""");

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        HeaderOf(response, "OData-Version").Should().Be("4.0");
        HeaderOf(response, "Location").Should().Be("http://localhost/odata/Customers(3)");
        HeaderOf(response, "OData-EntityId").Should().Be("http://localhost/odata/Customers(3)");
        HeaderOf(response, "ETag").Should().BeNull();
        HeaderOf(response, "Preference-Applied").Should().BeNull();
        response.Content.Headers.ContentType!.ToString().Should().Be(Json);
        (await response.Content.ReadAsStringAsync(Ct)).Should().Be(
            """{"@odata.context":"http://localhost/odata/$metadata#Customers/$entity","Id":3,"Name":"Cy"}""");
    }

    [Fact]
    public async Task Update_with_return_minimal_is_204_without_a_body()
    {
        await using var host = await SalesHost.StartAsync();

        // No hook gives the order a new version, so that the ETag the update answers is the one the read answers.
        var response = await SendAsync(host.Client, "PATCH", "/odata/Orders(1)", """{"Number":"A-01x"}""", "return=minimal");

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        HeaderOf(response, "OData-Version").Should().Be("4.0");
        HeaderOf(response, "ETag").Should().Be(Order1Etag);
        HeaderOf(response, "Preference-Applied").Should().Be("return=minimal");
        HeaderOf(response, "Location").Should().BeNull();
        (await response.Content.ReadAsStringAsync(Ct)).Should().BeEmpty();
    }

    [Fact]
    public async Task Expanded_feed_with_a_nested_next_link()
    {
        await using var host = await SalesHost.StartAsync(o => o.ExpandPageSize = 1);

        var response = await host.Client.GetAsync("/odata/Customers?$expand=Orders($select=Number)&$count=true", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        HeaderOf(response, "OData-Version").Should().Be("4.0");
        HeaderOf(response, "ETag").Should().BeNull();
        response.Content.Headers.ContentType!.ToString().Should().Be(Json);
        (await response.Content.ReadAsStringAsync(Ct)).Should().Be(
            """{"@odata.context":"http://localhost/odata/$metadata#Customers(Orders(Number))","@odata.count":2,"value":[{"Id":1,"Name":"Ada","Orders@odata.nextLink":"http://localhost/odata/Customers(1)/Orders?$select=Number&$skip=1","Orders":[{"@odata.etag":"W/\"WyIwMDAwMDAwMC0wMDAwLTAwMDAtMDAwMC0wMDAwMDAwMDAwMDEiXQ\"","Id":1,"Number":"A-01"}]},{"Id":2,"Name":"Bob","Orders":[{"@odata.etag":"W/\"WyIwMDAwMDAwMC0wMDAwLTAwMDAtMDAwMC0wMDAwMDAwMDAwMjYiXQ\"","Id":26,"Number":"B-01"}]}]}""");
    }

    [Fact]
    public async Task Expanded_entity()
    {
        await using var host = await SalesHost.StartAsync();

        var response = await host.Client.GetAsync("/odata/Orders(1)?$expand=Lines($select=Quantity)", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        HeaderOf(response, "OData-Version").Should().Be("4.0");
        HeaderOf(response, "ETag").Should().Be(Order1Etag);
        response.Content.Headers.ContentType!.ToString().Should().Be(Json);
        (await response.Content.ReadAsStringAsync(Ct)).Should().Be(
            """{"@odata.context":"http://localhost/odata/$metadata#Orders(Lines(Quantity))/$entity","@odata.etag":"W/\"WyIwMDAwMDAwMC0wMDAwLTAwMDAtMDAwMC0wMDAwMDAwMDAwMDEiXQ\"","Id":1,"CustomerId":1,"Number":"A-01","Placed":"2026-01-01T12:00:00Z","Version":"00000000-0000-0000-0000-000000000001","InternalNote":"Q7X9-01","Lines":[{"Id":1,"Quantity":3},{"Id":2,"Quantity":5},{"Id":3,"Quantity":7}]}""");
    }

    [Fact]
    public async Task Composable_function_returning_an_entity_list()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().GetAsync("/odata/CheapProducts(maxPrice=15)", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        HeaderOf(response, "OData-Version").Should().Be("4.0");
        HeaderOf(response, "ETag").Should().BeNull();
        response.Content.Headers.ContentType!.ToString().Should().Be(Json);
        (await response.Content.ReadAsStringAsync(Ct)).Should().Be(
            """{"@odata.context":"http://localhost/odata/$metadata#Products","value":[{"Id":1,"Name":"Hammer","Price":10.0,"Discontinued":false,"Status":"Active","TenantId":1,"CategoryId":1,"ReplacedById":null}]}""");
    }

    [Fact]
    public async Task Function_returning_an_entity_list()
    {
        await using var host = await ODataTestHost.StartAsync(
            model: m => m.Function<Shelves, NoArgs, IReadOnlyList<Category>>("Shelves"),
            operations: [new OperationEntry<NoArgs>("Shelves", typeof(Shelves), null, [], [], false, _ => NoArgs.Value)],
            services: s => s.AddScoped<Shelves>());
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<ShopContext>();
            context.Categories.AddRange(new Category { Id = 1, Name = "Tools" }, new Category { Id = 2, Name = "Garden" });
            await context.SaveChangesAsync(Ct);
        }

        var response = await host.Client.GetAsync("/odata/Shelves()", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        HeaderOf(response, "OData-Version").Should().Be("4.0");
        HeaderOf(response, "ETag").Should().BeNull();
        response.Content.Headers.ContentType!.ToString().Should().Be(Json);
        (await response.Content.ReadAsStringAsync(Ct)).Should().Be(
            """{"@odata.context":"http://localhost/odata/$metadata#Categories","value":[{"Id":1,"Name":"Tools"},{"Id":2,"Name":"Garden"}]}""");
    }

    [Fact]
    public async Task Action_without_a_result_is_204_without_a_body()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await SendAsync(shop.Client(), "POST", "/odata/RestockAll", """{"quantity":2}""");

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        HeaderOf(response, "OData-Version").Should().Be("4.0");
        HeaderOf(response, "ETag").Should().BeNull();
        HeaderOf(response, "Location").Should().BeNull();
        HeaderOf(response, "Preference-Applied").Should().BeNull();
        (await response.Content.ReadAsStringAsync(Ct)).Should().BeEmpty();
    }

    [Fact(Skip = "The SQL text is the provider's own; it is pinned for SQLite.", SkipUnless = nameof(TestProviders.IsSqlite), SkipType = typeof(TestProviders))]
    public async Task Expanded_collection_with_count_sql_is_unchanged()
    {
        await using var host = await SalesHost.StartAsync(o => o.ExpandPageSize = 1);

        var response = await host.Client.GetAsync("/odata/Customers?$expand=Orders($select=Number)&$count=true", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        host.Sql.Should().Equal(
            "SELECT COUNT(*)\nFROM \"Customers\" AS \"c\"",
            """
            SELECT "c0"."Id", "c0"."Name", "o1"."Id", "o1"."Number", "o1"."Version"
            FROM (
                SELECT "c"."Id", "c"."Name"
                FROM "Customers" AS "c"
                ORDER BY "c"."Id"
                LIMIT @p
            ) AS "c0"
            LEFT JOIN (
                SELECT "o0"."Id", "o0"."Number", "o0"."Version", "o0"."CustomerId"
                FROM (
                    SELECT "o"."Id", "o"."Number", "o"."Version", "o"."CustomerId", ROW_NUMBER() OVER(PARTITION BY "o"."CustomerId" ORDER BY "o"."Id") AS "row"
                    FROM "Orders" AS "o"
                ) AS "o0"
                WHERE "o0"."row" <= @value
            ) AS "o1" ON "c0"."Id" = "o1"."CustomerId"
            ORDER BY "c0"."Id", "o1"."CustomerId", "o1"."Id"
            """);
    }

    private static string? HeaderOf(HttpResponseMessage response, string name)
        => response.Headers.TryGetValues(name, out var values) ? string.Join("|", values) : null;

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, string method, string url, string body, string? prefer = null)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), url)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        if (prefer is not null)
        {
            request.Headers.Add("Prefer", prefer);
        }

        return client.SendAsync(request, Ct);
    }
}
