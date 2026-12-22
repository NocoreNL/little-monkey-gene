using LittleMonkeyGene.Samples.Shop;
using LittleMonkeyGene.Testing;
using LittleMonkeyGene.Testing.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.GraphQL.Tests.Http;

/// <summary>
/// Writes on keys the database generates itself: IDENTITY columns on SQL Server, which most applications have and the
/// other fixtures replace with sequences so that their seeds can insert explicit keys. A write that sent an explicit
/// value to such a key would fail there with "Cannot insert explicit value for identity column".
/// </summary>
public sealed class IdentityKeyTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Create_and_update_write_through_identity_keys()
    {
        var (factory, toolsId) = await ShopFactory.StartWithIdentityKeysAsync();
        await using var _ = factory;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<ShopContext>();
            (await factory.Database.IsIdentityKeyAsync(context, typeof(Product), Ct)).Should().Be(TestProviders.IsSqlServer);
        }

        var client = factory.Client();

        var first = await CreateAsync(client, "Nail", toolsId);
        var second = await CreateAsync(client, "Screw", toolsId);

        first.Should().BePositive();
        second.Should().BeGreaterThan(first);

        // The sample's ProductAudit step adds an audit entry, whose key is IDENTITY too, in the update's transaction.
        var updated = await client.QueryAsync(
            $"mutation {{ updateProduct(input: {{ id: {first}, price: 2 }}) {{ product {{ price }} }} }}", cancellationToken: Ct);
        updated.ErrorList.Should().BeEmpty();
        updated.Data.GetProperty("updateProduct").GetProperty("product").GetProperty("price").GetDouble().Should().Be(2);
    }

    private static async Task<int> CreateAsync(HttpClient client, string name, int categoryId)
    {
        var response = await client.QueryAsync(
            $$"""mutation { createProduct(input: { name: "{{name}}", price: 1, categoryId: {{categoryId}} }) { id } }""", cancellationToken: Ct);
        response.ErrorList.Should().BeEmpty();
        return response.Data.GetProperty("createProduct").GetProperty("id").GetInt32();
    }
}
