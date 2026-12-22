using System.Text.RegularExpressions;
using LittleMonkeyGene.Samples.Shop;
using LittleMonkeyGene.Testing;
using LittleMonkeyGene.Testing.Hosting;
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

    [Fact(Skip = SkipReasons.ServerApplyBehaviour, SkipUnless = nameof(TestProviders.IsServer), SkipType = typeof(TestProviders))]
    public async Task On_servers_a_provider_left_out_of_the_lateral_join_providers_loads_nested_lists_in_full()
    {
        const string Query = "{ products(order: { id: ASC }) { nodes { name stockLevels { warehouse quantity product { name } } } } }";
        await using var host = await GraphQLTestHost.StartAsync(options: o => o.LateralJoinProviders.Remove(
            TestProviders.IsSqlServer ? "Microsoft.EntityFrameworkCore.SqlServer" : "Npgsql.EntityFrameworkCore.PostgreSQL"));
        var schema = await host.Services.GetRequiredService<GraphQLService<ShopContext>>().GetSchemaAsync();

        var before = host.Commands.Count;
        var response = await host.Client(tenant: "1").QueryAsync(Query, cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        schema.LimitsNestedCollectionsInDatabase.Should().BeFalse("the running provider is not listed");
        host.Commands.Skip(before).Should().ContainSingle().Which.Should().NotMatchRegex("ROW_NUMBER|APPLY|LATERAL", "nothing is limited in SQL");

        await using var inSql = await GraphQLTestHost.StartAsync();
        before = inSql.Commands.Count;
        var limited = await inSql.Client(tenant: "1").QueryAsync(Query, cancellationToken: Ct);

        limited.ErrorList.Should().BeEmpty();
        inSql.Commands.Skip(before).Should().ContainSingle().Which.Should().MatchRegex("APPLY|LATERAL", "the default run limits the stock levels in SQL, below which a navigation is selected");
        response.Data.GetRawText().Should().Be(limited.Data.GetRawText());
    }

    [Fact(Skip = SkipReasons.SqliteLacksApply, SkipUnless = nameof(TestProviders.IsSqlite), SkipType = typeof(TestProviders))]
    public async Task Sqlite_listed_as_a_lateral_join_provider_answers_INTERNAL_as_forced_on()
    {
        await using var host = await GraphQLTestHost.StartAsync(options: o => o.LateralJoinProviders.Add("Microsoft.EntityFrameworkCore.Sqlite"));

        var response = await host.Client(tenant: "1").QueryAsync(
            "{ products { nodes { stockLevels { product { name } } } } sibling: categories { nodes { name } } }",
            cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("INTERNAL");
        response.ErrorList[0].GetProperty("path").EnumerateArray().Select(p => p.GetString()).Should().Equal("products");
        response.Data.GetProperty("sibling").GetProperty("nodes").GetArrayLength().Should().Be(2);
        host.Logs.Entries.Should().Contain(e => e.Exception != null && e.Exception.Message.Contains("APPLY", StringComparison.Ordinal));
    }
}
