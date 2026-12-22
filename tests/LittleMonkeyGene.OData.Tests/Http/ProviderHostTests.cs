using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using LittleMonkeyGene.Samples.Shop;
using LittleMonkeyGene.Testing;
using LittleMonkeyGene.Testing.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.OData.Tests.Http;

public sealed class ProviderHostTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Factory_uses_the_test_provider()
    {
        await using var factory = await ShopFactory.StartAsync();
        await using var scope = factory.Services.CreateAsyncScope();

        var name = scope.ServiceProvider.GetRequiredService<ShopContext>().Database.ProviderName;

        name.Should().EndWith(TestProviders.Current switch
        {
            TestProvider.Sqlite => "Sqlite",
            TestProvider.SqlServer => "SqlServer",
            _ => "PostgreSQL",
        });
    }

    [Fact]
    public async Task Two_factories_do_not_share_rows()
    {
        var factories = await Task.WhenAll(ShopFactory.StartAsync(), ShopFactory.StartAsync());
        await using var first = factories[0];
        await using var second = factories[1];

        var post = await first.Client().PostAsync("/odata/Products", Body("""{"Name":"Only-A","Price":5,"CategoryId":1}"""), Ct);
        post.StatusCode.Should().Be(HttpStatusCode.Created);

        var onFirst = await ValuesAsync(first.Client(), "/odata/Products?$filter=Name eq 'Only-A'");
        var onSecond = await ValuesAsync(second.Client(), "/odata/Products?$filter=Name eq 'Only-A'");

        onFirst.GetArrayLength().Should().Be(1);
        onSecond.GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Insert_after_bulk_seed_gets_a_new_key()
    {
        await using var factory = await ShopFactory.StartAsync(bulkProducts: 248);
        var client = factory.Client();
        var top = await ValuesAsync(client, "/odata/Products?$orderby=Id desc&$top=1");
        var max = top[0].GetProperty("Id").GetInt32();

        var response = await client.PostAsync("/odata/Products", Body("""{"Name":"After-Bulk","Price":5,"CategoryId":1}"""), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        json.RootElement.GetProperty("Id").GetInt32().Should().BeGreaterThan(max);
    }

    [Fact]
    public void Bug_skip_reasons_link_an_issue()
    {
        // A skip for a library bug names its issue; the test passes vacuously while no such reason exists.
        var bugs = typeof(SkipReasons).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string) && f.Name.EndsWith("Bug", StringComparison.Ordinal));

        foreach (var bug in bugs)
        {
            ((string)bug.GetRawConstantValue()!).Should().MatchRegex(
                @"https://github\.com/NocoreNL/little-monkey-gene/issues/\d+", $"{bug.Name} is a skip for a library bug");
        }
    }

    private static StringContent Body(string json) => new(json, Encoding.UTF8, "application/json");

    private static async Task<JsonElement> ValuesAsync(HttpClient client, string url)
    {
        using var json = JsonDocument.Parse(await client.GetStringAsync(url, Ct));
        return json.RootElement.GetProperty("value").Clone();
    }
}
