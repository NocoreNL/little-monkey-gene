using System.Security.Claims;
using LittleMonkeyGene.GraphQL.Tests.Http;
using LittleMonkeyGene.Samples.Shop;
using LittleMonkeyGene.Samples.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.GraphQL.Tests.Parity;

/// <summary>
/// The sample's <see cref="StockLevelProductCheck"/> copies the read filters of <see cref="Product"/> by hand, since a
/// hook gets no caller of its own; this holds the copy to the filters: for every seeded product and both tenants, the
/// check accepts a stock level exactly for the products that tenant sees through the in-process API. The sample makes
/// stock levels nested-only, so no caller of its own can insert one; the check is asked through the test host, whose
/// hook table has the sample's hooks with stock levels as a top-level set.
/// </summary>
public sealed class StockLevelProductCheckTests
{
    private static readonly ClaimsPrincipal Alice = new(new ClaimsIdentity([new Claim(ClaimTypes.Name, "alice")], "test"));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task The_check_accepts_exactly_the_products_the_tenant_can_read(int tenant)
    {
        // The seed's products: both tenants', a discontinued and a retired one.
        await using var shop = await GraphQLTestHost.StartAsync();
        List<int> all;
        await using (var scope = shop.Services.CreateAsyncScope())
        {
            all = await scope.ServiceProvider.GetRequiredService<ShopContext>().Products
                .IgnoreQueryFilters().Select(p => p.Id).OrderBy(id => id).ToListAsync(Ct);
        }

        List<int> visible;
        await using (var scope = shop.Services.CreateAsyncScope())
        {
            var read = await Caller(scope, tenant).Query<Product>().ToListAsync(Ct);
            read.IsSuccess.Should().BeTrue();
            visible = [.. read.Value.Select(p => p.Id).Order()];
        }

        var accepted = new List<int>();
        foreach (var id in all)
        {
            await using var scope = shop.Services.CreateAsyncScope();
            var result = await Caller(scope, tenant).InsertAsync(
                new StockLevel { ProductId = id, Warehouse = $"Check {tenant}", Quantity = 1 },
                Ct);
            if (result.IsSuccess)
            {
                accepted.Add(id);
            }
            else
            {
                result.Problem!.Kind.Should().Be(ProblemKind.Invalid);
                result.Problem.Message.Should().Be("The product does not exist.");
            }
        }

        all.Should().Contain(visible).And.HaveCountGreaterThan(visible.Count, "some products are hidden from the tenant");
        visible.Should().NotBeEmpty();
        accepted.Should().Equal(visible);
    }

    private static ApiCaller<ShopContext> Caller(AsyncServiceScope scope, int tenant)
        => scope.ServiceProvider.GetRequiredService<IApi<ShopContext>>().For(Alice).For(new Tenant(tenant));
}
