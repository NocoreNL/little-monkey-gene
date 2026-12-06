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

    private static readonly Regex LimitPosition = new(
        @"(?:<=|\bTOP\s*\(|\bFETCH\s+NEXT|\bLIMIT)\s*(?<operand>@?\w+)",
        RegexOptions.None,
        TimeSpan.FromSeconds(5));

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

    [Fact(Skip = SkipReasons.SqliteLacksApply, SkipUnless = nameof(TestProviders.IsSqlite), SkipType = typeof(TestProviders))]
    public async Task Sqlite_listed_as_a_lateral_join_provider_fails_as_forced_on()
    {
        await using var host = await SalesHost.StartAsync(o => o.LateralJoinProviders.Add("Microsoft.EntityFrameworkCore.Sqlite"));

        var response = await host.Client.GetAsync(DeepShape, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
    }

    [Fact(Skip = SkipReasons.ServerApplyBehaviour, SkipUnless = nameof(TestProviders.IsServer), SkipType = typeof(TestProviders))]
    public async Task On_servers_a_provider_left_out_of_the_lateral_join_providers_is_limited_in_memory()
    {
        const string url = "/odata/Customers(1)?$expand=Orders($top=9;$expand=Lines($top=6;$expand=Allocations($top=3)))";
        await using var host = await SalesHost.StartAsync(o => o.LateralJoinProviders.Remove(TestProviders.IsSqlServer ? "Microsoft.EntityFrameworkCore.SqlServer" : "Npgsql.EntityFrameworkCore.PostgreSQL"));
        using var json = await GetAsync(host, url);
        var command = host.Commands.Single(c => c.Text.Contains("Allocations", StringComparison.Ordinal));

        ReachesSqlAsLimit(command, 4).Should().BeTrue("the leaf Allocations are limited in SQL on every provider");
        ReachesSqlAsLimit(command, 10).Should().BeFalse("Orders are windowed in memory");
        ReachesSqlAsLimit(command, 7).Should().BeFalse("Lines are windowed in memory");
        host.Logs.Entries.Should().Contain(e => e.Message.Contains("limited in the database: False", StringComparison.Ordinal));

        await using var inSql = await SalesHost.StartAsync();
        using var other = await GetAsync(inSql, url);
        json.RootElement.GetRawText().Should().Be(other.RootElement.GetRawText());
    }

    [Theory]
    [InlineData(null, "Microsoft.EntityFrameworkCore.SqlServer", true)]
    [InlineData(null, "Npgsql.EntityFrameworkCore.PostgreSQL", true)]
    [InlineData(null, "Microsoft.EntityFrameworkCore.Sqlite", false)]
    [InlineData(null, "Pomelo.EntityFrameworkCore.MySql", false)]
    [InlineData(null, "microsoft.entityframeworkcore.sqlserver", false)]
    [InlineData(null, null, false)]
    [InlineData(true, "Pomelo.EntityFrameworkCore.MySql", true)]
    [InlineData(false, "Microsoft.EntityFrameworkCore.SqlServer", false)]
    public void Limiting_follows_the_option_then_the_lateral_join_providers(bool? option, string? provider, bool expected)
        => ExpandTranslator.LimitsInDatabase(new ODataOptions { LimitNestedCollectionsInDatabase = option }, provider).Should().Be(expected);

    [Fact]
    public void Added_provider_is_limited_in_the_database()
    {
        var options = new ODataOptions();
        options.LateralJoinProviders.Add("Pomelo.EntityFrameworkCore.MySql");

        ExpandTranslator.LimitsInDatabase(options, "Pomelo.EntityFrameworkCore.MySql").Should().BeTrue();
    }

    [Fact]
    public void Lateral_join_providers_default_to_sql_server_and_postgresql()
        => new ODataOptions().LateralJoinProviders.Should().BeEquivalentTo("Microsoft.EntityFrameworkCore.SqlServer", "Npgsql.EntityFrameworkCore.PostgreSQL");

    [Fact(Skip = SkipReasons.ServerApplyBehaviour, SkipUnless = nameof(TestProviders.IsServer), SkipType = typeof(TestProviders))]
    public async Task On_servers_expanded_collections_are_limited_in_the_database_by_default()
    {
        // A distinct $top per level: a level reads one more than its page, $top + 1, and is limited in SQL only if
        // that value reaches the command as a limit. The values 10, 7 and 4 are neither another level's $top nor its limit.
        const string url = "/odata/Customers(1)?$expand=Orders($top=9;$expand=Lines($top=6;$expand=Allocations($top=3)))";
        await using var host = await SalesHost.StartAsync();
        using var json = await GetAsync(host, url);
        var command = host.Commands.Single(c => c.Text.Contains("Allocations", StringComparison.Ordinal));

        SqlLimits.IsLimitedInSql(command.Text).Should().BeTrue();
        foreach (var limit in new[] { 10, 7, 4 })
        {
            ReachesSqlAsLimit(command, limit).Should().BeTrue($"the level with $top={limit - 1} is limited in SQL to {limit}");
        }

        await using var inMemory = await SalesHost.StartAsync(o => o.LimitNestedCollectionsInDatabase = false);
        using var other = await GetAsync(inMemory, url);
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
        message.Should().Be(TestProviders.IsSqlite
            ? $"OData: expanded collections limited in the database: False (provider {host.ProviderName} is not in LateralJoinProviders, LimitNestedCollectionsInDatabase default)"
            : $"OData: expanded collections limited in the database: True (provider {host.ProviderName} is in LateralJoinProviders, LimitNestedCollectionsInDatabase default)");
    }

    [Theory]
    [InlineData("SELECT TOP(@p1) x FROM t", true)]
    [InlineData("SELECT x FROM t ORDER BY x OFFSET 0 ROWS FETCH NEXT @p1 ROWS ONLY", true)]
    [InlineData("SELECT x FROM t ORDER BY x LIMIT @p1", true)]
    [InlineData("SELECT x FROM w WHERE w.row <= @p1", true)]
    [InlineData("SELECT x FROM w WHERE w.row <= 10", true)]
    [InlineData("SELECT x FROM t WHERE t.Id = @p1", false)]
    [InlineData("SELECT x FROM w WHERE w.row < 10", false)]
    [InlineData("SELECT TOP(@p2) x FROM t WHERE t.Id = @p1", false)]
    public void Limit_is_matched_only_in_a_limit_position(string sql, bool expected)
        => ReachesSqlAsLimit(new CapturedCommand(sql, [("@p1", 10), ("@p2", 3)]), 10).Should().Be(expected);

    // The limit is in a limit position, as a literal or as a parameter whose value it is: a ROW_NUMBER bound (<=), or
    // TOP, FETCH NEXT or LIMIT in an APPLY or LATERAL. A parameter with the value used elsewhere does not count.
    private static bool ReachesSqlAsLimit(CapturedCommand command, int limit)
    {
        var text = limit.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return LimitPosition.Matches(command.Text).Any(match =>
        {
            var operand = match.Groups["operand"].Value;
            return operand == text
                || command.Parameters.Any(p => p.Name == operand && Convert.ToString(p.Value, System.Globalization.CultureInfo.InvariantCulture) == text);
        });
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
