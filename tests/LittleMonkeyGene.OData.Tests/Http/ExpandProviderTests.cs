using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using LittleMonkeyGene.Testing;

namespace LittleMonkeyGene.OData.Tests.Http;

/// <summary>
/// Where expanded collections are limited: in the database, or, where the provider cannot translate a limited
/// collection with a navigation below it (SQLite lacks <c>APPLY</c>), in memory while writing.
/// </summary>
public sealed class ExpandProviderTests
{
    private const string DeepShape = "/odata/Customers(1)?$expand=Orders($top=20;$expand=Lines($top=20;$expand=Allocations($top=20)))";

    private const string ReferenceBelow = "/odata/Customers(1)?$expand=Orders($orderby=Number desc;$skip=2;$top=5;$expand=Lines)";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Limited_collections_with_a_navigation_below_work_on_every_provider()
    {
        await using var host = await SalesHost.StartAsync();

        using var json = await GetAsync(host, DeepShape);

        var orders = json.RootElement.GetProperty("Orders");
        orders.GetArrayLength().Should().Be(20);
        var allocations = orders[0].GetProperty("Lines")[0].GetProperty("Allocations");
        allocations.EnumerateArray().Select(a => a.GetProperty("Quantity").GetInt32()).Should().Equal(Enumerable.Range(1, 20));
    }

    [Fact(Skip = SkipReasons.SqliteNestedLimitBehaviour, SkipUnless = nameof(TestProviders.IsSqlite), SkipType = typeof(TestProviders))]
    public async Task On_sqlite_collections_with_a_navigation_below_are_windowed_in_memory()
    {
        await using var host = await SalesHost.StartAsync();

        using var json = await GetAsync(host, DeepShape);

        var sql = host.Sql.Single(s => s.Contains("Allocations", StringComparison.Ordinal));

        // Each window partitions by the foreign key its collection hangs on.
        WindowPartitionedBy(sql, "OrderLineId").Should().BeTrue("Allocations are limited in SQL");
        WindowPartitionedBy(sql, "CustomerId").Should().BeFalse("Orders are windowed in memory");
        WindowPartitionedBy(sql, "OrderId").Should().BeFalse("Lines are windowed in memory");
    }

    [Fact(Skip = SkipReasons.SqliteLacksApply, SkipUnless = nameof(TestProviders.IsSqlite), SkipType = typeof(TestProviders))]
    public async Task Forced_on_sqlite_a_navigation_below_an_expanded_collection_fails()
    {
        await using var host = await SalesHost.StartAsync(o => o.LimitNestedCollectionsInDatabase = true);

        var response = await host.Client.GetAsync(DeepShape, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
    }

    [Fact(Skip = SkipReasons.ServerApplyBehaviour, SkipUnless = nameof(TestProviders.IsServer), SkipType = typeof(TestProviders))]
    public async Task On_servers_expanded_collections_are_limited_in_the_database_by_default()
    {
        await using var host = await SalesHost.StartAsync();
        using var json = await GetAsync(host, DeepShape);
        var sql = host.Sql.Single(s => s.Contains("Allocations", StringComparison.Ordinal));

        SqlLimits.IsLimitedInSql(sql).Should().BeTrue();
        sql.Should().MatchRegex(@"(ROW_NUMBER|APPLY|LATERAL)");
        sql.Should().Contain(SqlPatterns.Identifier("Orders"));
        sql.Should().Contain(SqlPatterns.Identifier("OrderLines"));

        await using var inMemory = await SalesHost.StartAsync(o => o.LimitNestedCollectionsInDatabase = false);
        using var other = await GetAsync(inMemory, DeepShape);
        json.RootElement.GetRawText().Should().Be(other.RootElement.GetRawText());
    }

    [Fact(Skip = SkipReasons.ServerApplyBehaviour, SkipUnless = nameof(TestProviders.IsServer), SkipType = typeof(TestProviders))]
    public async Task On_servers_the_in_memory_window_matches_the_sql_window()
    {
        await using var inMemory = await SalesHost.StartAsync(o => o.LimitNestedCollectionsInDatabase = false);
        using var memory = await GetAsync(inMemory, ReferenceBelow);
        await using var inSql = await SalesHost.StartAsync(o => o.LimitNestedCollectionsInDatabase = true);
        using var sql = await GetAsync(inSql, ReferenceBelow);

        memory.RootElement.GetProperty("Orders").GetArrayLength().Should().Be(5);
        memory.RootElement.GetRawText().Should().Be(sql.RootElement.GetRawText());
    }

    [Fact]
    public async Task Leaf_collections_are_limited_in_sql_on_every_provider()
    {
        await using var host = await SalesHost.StartAsync();

        using var json = await GetAsync(host, "/odata/Customers(1)?$expand=Orders($top=5)");

        host.Sql.Should().Contain(s => s.Contains("ROW_NUMBER() OVER(PARTITION BY", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Limiting_is_logged_once()
    {
        await using var host = await SalesHost.StartAsync();

        using var first = await GetAsync(host, "/odata/Customers(1)?$expand=Orders($top=5)");
        using var second = await GetAsync(host, "/odata/Customers(1)?$expand=Orders($top=5)");

        var message = host.Logs.Entries.Single(e => e.Message.StartsWith("OData: expanded collections limited in the database", StringComparison.Ordinal)).Message;
        message.Should().Contain(TestProviders.IsSqlite ? "limited in the database: False" : "limited in the database: True");
        message.Should().Contain($"provider {host.ProviderName}");
    }

    private static bool WindowPartitionedBy(string sql, string foreignKey)
        => Regex.IsMatch(sql, @"ROW_NUMBER\(\) OVER\(PARTITION BY [^,)]*" + SqlPatterns.IdentifierPattern(foreignKey));

    private static async Task<JsonDocument> GetAsync(SalesHost host, string url)
    {
        var response = await host.Client.GetAsync(url, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);
    }
}
