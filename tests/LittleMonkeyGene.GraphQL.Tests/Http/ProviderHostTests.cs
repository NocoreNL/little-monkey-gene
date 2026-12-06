using System.Text.RegularExpressions;
using LittleMonkeyGene.Samples.Shop;
using LittleMonkeyGene.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.GraphQL.Tests.Http;

public sealed class ProviderHostTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Context_factory_uses_the_test_provider()
    {
        await using var factory = await ShopFactory.StartAsync(contextFactory: true);
        await using var scope = factory.Services.CreateAsyncScope();

        await using var context = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<ShopContext>>().CreateDbContextAsync(Ct);

        context.Database.ProviderName.Should().EndWith(TestProviders.Current switch
        {
            TestProvider.Sqlite => "Sqlite",
            TestProvider.SqlServer => "SqlServer",
            _ => "PostgreSQL",
        });
        (await context.Products.CountAsync(Ct)).Should().BePositive("the factory's contexts reach the seeded database");
    }

    [Fact]
    public async Task Nested_lists_are_limited_in_sql_by_default_on_servers()
    {
        await using var host = await GraphQLTestHost.StartAsync();

        var before = host.Commands.Count;
        var response = await host.Client(tenant: "1").QueryAsync(
            "{ products { nodes { name stockLevels { quantity } } } }", cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        var stockLevels = host.Commands.Skip(before).Should().ContainSingle("the products and their stock levels are one query").Which;
        stockLevels.Should().Contain(SqlPatterns.Identifier("StockLevels"));

        // Inside a projection a row limit is a rank per parent, cut at a parameter, on every provider.
        if (TestProviders.IsServer)
        {
            stockLevels.Should().MatchRegex(
                @"ROW_NUMBER\(\) OVER\(PARTITION BY .*\s+FROM " + Regex.Escape(SqlPatterns.Identifier("StockLevels")),
                "the stock levels are ranked per product");
            stockLevels.Should().MatchRegex(SqlPatterns.IdentifierPattern("row") + @" <= @\w+", "and cut at the limit in the database");
        }
        else
        {
            stockLevels.Should().NotContain("ROW_NUMBER", "SQLite loads the nested list in full");
        }
    }
}
