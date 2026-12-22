using System.Net;
using System.Text;
using System.Text.Json;
using LittleMonkeyGene.Samples.Shop;
using LittleMonkeyGene.Testing;
using LittleMonkeyGene.Testing.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.OData.Tests.Http;

/// <summary>
/// Writes on keys the database generates itself: IDENTITY columns on SQL Server, which most applications have and the
/// other fixtures replace with sequences so that their seeds can insert explicit keys. A write that sent an explicit
/// value to such a key would fail there with "Cannot insert explicit value for identity column".
/// </summary>
public sealed class IdentityKeyTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Post_and_patch_write_through_identity_keys()
    {
        var (factory, toolsId) = await ShopFactory.StartWithIdentityKeysAsync();
        await using var _ = factory;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<ShopContext>();
            (await factory.Database.IsIdentityKeyAsync(context, typeof(Product), Ct)).Should().Be(TestProviders.IsSqlServer);
            (await factory.Database.IsIdentityKeyAsync(context, typeof(AuditEntry), Ct)).Should().Be(TestProviders.IsSqlServer);
        }

        var client = factory.Client();

        var first = await PostAsync(client, $$"""{"Name":"Nail","Price":1,"CategoryId":{{toolsId}}}""");
        var second = await PostAsync(client, $$"""{"Name":"Screw","Price":1,"CategoryId":{{toolsId}}}""");

        first.Should().BePositive();
        second.Should().BeGreaterThan(first);

        // The sample's ProductAudit step adds an audit entry, whose key is IDENTITY too, in the update's transaction.
        using var patch = new HttpRequestMessage(HttpMethod.Patch, $"/odata/Products({first})")
        {
            Content = new StringContent("""{"Price":2}""", Encoding.UTF8, "application/json"),
        };
        using var patched = await client.SendAsync(patch, Ct);
        patched.IsSuccessStatusCode.Should().BeTrue(await patched.Content.ReadAsStringAsync(Ct));

        await using var check = factory.Services.CreateAsyncScope();
        var audit = await check.ServiceProvider.GetRequiredService<ShopContext>().Set<AuditEntry>().ToListAsync(Ct);
        audit.Should().ContainSingle().Which.ProductId.Should().Be(first);
    }

    private static async Task<int> PostAsync(HttpClient client, string body)
    {
        using var response = await client.PostAsync("/odata/Products", new StringContent(body, Encoding.UTF8, "application/json"), Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return json.RootElement.GetProperty("Id").GetInt32();
    }
}
