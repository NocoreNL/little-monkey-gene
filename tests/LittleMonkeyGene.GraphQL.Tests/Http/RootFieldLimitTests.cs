using System.Text.Json;
using LittleMonkeyGene.Samples.Shop;
using LittleMonkeyGene.Testing.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.GraphQL.Tests.Http;

/// <summary>
/// <c>MaxRootFieldsPerRequest</c> against mutations and actions: every root field is counted first, before its input
/// or selection is read, a refused field still uses its slot, and the fields before the refused one have committed.
/// Mutation root fields run one after another, so which field is refused is known.
/// </summary>
public sealed class RootFieldLimitTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Third_insert_is_refused_and_the_first_two_commit()
    {
        await using var host = await GraphQLTestHost.StartAsync(options: o => o.MaxRootFieldsPerRequest = 2);

        var response = await host.Client().QueryAsync(
            """
            mutation {
              a: createProduct(input: { name: "Limit A", price: 1, categoryId: 1 }) { id }
              b: createProduct(input: { name: "Limit B", price: 1, categoryId: 1 }) { id }
              c: createProduct(input: { name: "Limit C", price: 1, categoryId: 1 }) { id }
            }
            """,
            cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("INVALID_ARGUMENT");
        response.ErrorList[0].GetProperty("message").GetString().Should().Be(Refused(2));
        Path(response.ErrorList[0]).Should().Equal("c");
        response.Data.GetProperty("a").GetProperty("id").ValueKind.Should().Be(JsonValueKind.Number);
        response.Data.GetProperty("b").GetProperty("id").ValueKind.Should().Be(JsonValueKind.Number);
        response.Data.GetProperty("c").ValueKind.Should().Be(JsonValueKind.Null);
        (await ProductNamesAsync(host)).Should().Contain(["Limit A", "Limit B"]).And.NotContain("Limit C");
    }

    [Fact]
    public async Task A_refused_insert_still_uses_a_root_field()
    {
        await using var host = await GraphQLTestHost.StartAsync(options: o => o.MaxRootFieldsPerRequest = 2);

        var response = await host.Client().QueryAsync(
            """
            mutation {
              a: createProduct(input: { name: null, price: 1, categoryId: 1 }) { id }
              b: createProduct(input: { name: "Limit B", price: 1, categoryId: 1 }) { id }
              c: createProduct(input: { name: "Limit C", price: 1, categoryId: 1 }) { id }
            }
            """,
            cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("INVALID_ARGUMENT", "INVALID_ARGUMENT");
        response.ErrorList[0].GetProperty("message").GetString().Should().Be("The property 'name' of Product cannot be null.");
        Path(response.ErrorList[0]).Should().Equal("a");
        response.ErrorList[1].GetProperty("message").GetString().Should().Be(Refused(2));
        Path(response.ErrorList[1]).Should().Equal("c");
        response.Data.GetProperty("a").ValueKind.Should().Be(JsonValueKind.Null);
        response.Data.GetProperty("b").GetProperty("id").ValueKind.Should().Be(JsonValueKind.Number);
        response.Data.GetProperty("c").ValueKind.Should().Be(JsonValueKind.Null);
        (await ProductNamesAsync(host)).Should().Contain("Limit B").And.NotContain("Limit C");
    }

    [Fact]
    public async Task Update_delete_and_action_count_as_root_fields()
    {
        await using var host = await GraphQLTestHost.StartAsync(options: o => o.MaxRootFieldsPerRequest = 3);

        var response = await host.Client().QueryAsync(
            """
            mutation {
              a: updateProduct(input: { id: 1, name: "Renamed" }) { id }
              b: deleteStockLevel(input: { productId: 1, warehouse: "North" }) { productId }
              c: discontinueProduct(input: { id: 1, reason: "old" }) { id }
              d: createProduct(input: { name: "Limit D", price: 1, categoryId: 1 }) { id }
            }
            """,
            cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("INVALID_ARGUMENT");
        response.ErrorList[0].GetProperty("message").GetString().Should().Be(Refused(3));
        Path(response.ErrorList[0]).Should().Equal("d");
        response.Data.GetProperty("a").GetProperty("id").GetInt32().Should().Be(1);
        response.Data.GetProperty("b").GetProperty("productId").GetInt32().Should().Be(1);
        response.Data.GetProperty("c").GetProperty("id").GetInt32().Should().Be(1);
        response.Data.GetProperty("d").ValueKind.Should().Be(JsonValueKind.Null);
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ShopContext>();
        var product = await db.Products.AsNoTracking().SingleAsync(p => p.Id == 1, Ct);
        product.Name.Should().Be("Renamed");
        product.Discontinued.Should().BeTrue();
        (await db.StockLevels.AnyAsync(l => l.ProductId == 1 && l.Warehouse == "North", Ct)).Should().BeFalse();
        (await db.Products.AnyAsync(p => p.Name == "Limit D", Ct)).Should().BeFalse();
    }

    [Fact]
    public async Task A_refused_lookup_still_uses_a_root_field()
    {
        await using var host = await GraphQLTestHost.StartAsync(options: o =>
        {
            o.MaxRootFieldsPerRequest = 1;
            o.MaxSelectionDepth = 1;
        });

        // Query root fields run side by side, so either may be counted first: the one counted second is refused with
        // the root-field message, not the depth error its selection would give, and the other gets the depth error.
        var response = await host.Client().QueryAsync(
            "{ a: product(id: 1) { category { products { name } } } b: product(id: 1) { category { products { name } } } }",
            cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("INVALID_ARGUMENT", "INVALID_ARGUMENT");
        var errors = response.ErrorList
            .Select(e => (Path: string.Join("/", Path(e)), Message: e.GetProperty("message").GetString()))
            .OrderBy(e => e.Message, StringComparer.Ordinal)
            .ToList();
        errors.Select(e => e.Message).Should().Equal(
            "Selection too deep at product/category/products (maximum 1).",
            Refused(1));
        errors.Select(e => e.Path).Should().BeEquivalentTo(["a", "b"]);
        response.Data.GetProperty("a").ValueKind.Should().Be(JsonValueKind.Null);
        response.Data.GetProperty("b").ValueKind.Should().Be(JsonValueKind.Null);
    }

    private static string Refused(int max)
        => $"The request has more than {max} root fields of the API, the most one request may have; send fewer fields or aliases.";

    private static IReadOnlyList<string> Path(JsonElement error)
        => [.. error.GetProperty("path").EnumerateArray().Select(p => p.ToString())];

    private static async Task<List<string>> ProductNamesAsync(GraphQLTestHost host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ShopContext>().Products.Select(p => p.Name).ToListAsync(Ct);
    }
}
