using System.Text.Json;
using LittleMonkeyGene.GraphQL.Tests.Models;
using LittleMonkeyGene.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene.GraphQL.Tests.Http;

/// <summary>
/// Serves <see cref="Sample"/>, which has a property of every supported scalar, over HTTP: the schema builds with Hot
/// Chocolate's real scalars, <c>where</c> reads a value of each, and cursors page over each ordering column.
/// </summary>
public sealed class ScalarTests
{
    // Five rows; maybeInt has nulls and a tie, so the key breaks ties and SQLite's NULL order shows.
    private const int RowCount = 5;

    public static TheoryData<string, string> Filters => new()
    {
        { "long", "5000000003" },
        { "decimal", "10.03" },
        { "guid", "\"00000000-0000-0000-0000-000000000003\"" },
        { "when", "\"2026-12-04T09:03:00Z\"" },
        { "day", "\"2026-12-07\"" },
        { "time", "\"10:03:00\"" },
        { "span", "\"PT3H\"" },
        { "maybeInt", "5" },
        { "short", "3" },
        { "byte", "203" },
        { "double", "3.5" },
        { "single", "0.5" },
        { "text", "\"t3\"" },
        { "status", "OUT_OF_STOCK" },
        { "bool", "true" },
        { "bytes", "\"AwM=\"" },
    };

    public static TheoryData<string> Orderings =>
    [
        "long", "decimal", "day", "time", "maybeInt", "short", "byte", "double", "single", "text", "status", "maybeStatus", "id",
    ];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Every_scalar_is_read()
    {
        await using var host = await StartAsync();

        var response = await host.Client.QueryAsync(
            "{ sample(id: 2) { id long short byte decimal double single bool text guid when day time span bytes status maybeInt } }",
            cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        var sample = response.Data.GetProperty("sample");
        sample.GetProperty("long").GetInt64().Should().Be(5000000002);
        sample.GetProperty("byte").GetInt32().Should().Be(202);
        sample.GetProperty("decimal").GetDecimal().Should().Be(10.02m);
        sample.GetProperty("guid").GetString().Should().Be("00000000-0000-0000-0000-000000000002");
        sample.GetProperty("when").GetString().Should().StartWith("2026-12-04T09:02:00");
        sample.GetProperty("day").GetString().Should().Be("2026-12-06");
        sample.GetProperty("time").GetString().Should().StartWith("10:02:00");
        sample.GetProperty("span").GetString().Should().Be("PT2H");
        sample.GetProperty("bytes").GetString().Should().Be("AgI=");
        sample.GetProperty("maybeInt").GetInt32().Should().Be(5);
    }

    [Fact]
    public async Task Schema_uses_hot_chocolates_scalars()
    {
        await using var host = await StartAsync();

        var response = await host.Client.QueryAsync(
            """{ __type(name: "Sample") { fields { name type { name ofType { name } } } } }""", cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        var types = response.Data.GetProperty("__type").GetProperty("fields").EnumerateArray().ToDictionary(
            f => f.GetProperty("name").GetString()!,
            f => f.GetProperty("type").GetProperty("name").GetString() ?? f.GetProperty("type").GetProperty("ofType").GetProperty("name").GetString());
        types.Should().Contain(new Dictionary<string, string?>
        {
            ["long"] = "Long",
            ["byte"] = "UnsignedByte",
            ["decimal"] = "Decimal",
            ["guid"] = "UUID",
            ["when"] = "DateTime",
            ["day"] = "Date",
            ["time"] = "LocalTime",
            ["span"] = "Duration",
            ["maybeInt"] = "Int",
        });
    }

    [Theory]
    [MemberData(nameof(Filters))]
    public async Task Where_reads_a_value_of_each_scalar(string field, string value)
    {
        await using var host = await StartAsync();

        var response = await host.Client.QueryAsync(
            $"{{ samples(where: {{ {field}: {{ eq: {value} }} }}) {{ nodes {{ id }} }} }}", cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        var ids = Ids(response.Data);
        ids.Should().NotBeEmpty().And.Contain(field is "maybeInt" ? 2 : 3);
    }

    [Theory]
    [MemberData(nameof(Orderings))]
    public async Task Cursor_pages_one_row_at_a_time_over_each_ordering(string field)
    {
        await using var host = await StartAsync();
        foreach (var direction in new[] { "ASC", "DESC" })
        {
            var all = await host.Client.QueryAsync(
                $"{{ samples(order: {{ {field}: {direction} }}) {{ nodes {{ id }} }} }}", cancellationToken: Ct);
            all.ErrorList.Should().BeEmpty();

            var paged = await PageAsync(host.Client, $"order: {{ {field}: {direction} }}");

            paged.Should().Equal(Ids(all.Data), $"{field} {direction}");
            paged.Should().HaveCount(RowCount);
        }
    }

    [Theory(Skip = SkipReasons.SqliteStoresTextValues, SkipUnless = nameof(TestProviders.IsSqlite), SkipType = typeof(TestProviders))]
    [InlineData("span")]
    [InlineData("when")]
    public async Task Ordering_sqlite_cannot_translate_is_INTERNAL(string field)
    {
        // SQLite stores TimeSpan and DateTimeOffset as text and EF Core refuses to order by them (a provider limit);
        // their cursors round-trip (CursorTests), and other providers order them.
        await using var host = await StartAsync();

        var response = await host.Client.QueryAsync($"{{ samples(order: {{ {field}: ASC }}) {{ nodes {{ id }} }} }}", cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("INTERNAL");
    }

    [Theory(Skip = SkipReasons.SqliteStoresTextValues, SkipWhen = nameof(TestProviders.IsSqlite), SkipType = typeof(TestProviders))]
    [InlineData("span", "ASC", new[] { 1, 2, 3, 4, 5 })]
    [InlineData("span", "DESC", new[] { 5, 4, 3, 2, 1 })]
    [InlineData("when", "ASC", new[] { 1, 2, 3, 4, 5 })]
    [InlineData("when", "DESC", new[] { 5, 4, 3, 2, 1 })]
    public async Task Ordering_by_span_and_when_works_on_servers(string field, string direction, int[] expected)
    {
        // Each row's span and when grow with its id; descending shows the ordering is applied, not the key's order.
        await using var host = await StartAsync();

        var response = await host.Client.QueryAsync($"{{ samples(order: {{ {field}: {direction} }}) {{ nodes {{ id }} }} }}", cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        Ids(response.Data).Should().Equal(expected);
    }

    [Fact(
        Skip = "Non-UTC DateTimeOffset literals: Npgsql refuses them and SQLite compares them as text, so the same instant does not match; issue to be filed in task 5.",
        SkipUnless = nameof(TestProviders.IsSqlServer),
        SkipType = typeof(TestProviders))]
    public async Task Where_on_when_accepts_a_non_utc_offset()
    {
        // The same instant as row 3's when, written at +01:00.
        await using var host = await StartAsync();

        var response = await host.Client.QueryAsync(
            """{ samples(where: { when: { eq: "2026-12-04T10:03:00+01:00" } }) { nodes { id } } }""", cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        Ids(response.Data).Should().Equal(3);
    }

    [Fact]
    public async Task Keyset_over_keys_without_ordering_operators_translates()
    {
        // UUID and Boolean are not offered in order, but a key of either type ends every ordering.
        await using var host = await StartAsync();
        var set = (GraphQLEntitySet<Sample>)SampleGraphQL.Sets[0];
        await using var scope = host.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<SampleContext>();

        var afterGuid = KeysetPredicate.Build<Sample>([(set.FindProperty("Guid")!, false)], [Guid.Parse("00000000-0000-0000-0000-000000000002")]);
        var beforeGuid = KeysetPredicate.Build<Sample>([(set.FindProperty("Guid")!, true)], [Guid.Parse("00000000-0000-0000-0000-000000000002")]);
        var afterFalse = KeysetPredicate.Build<Sample>([(set.FindProperty("Bool")!, false), (set.FindProperty("Id")!, false)], [false, 2]);
        var afterTrue = KeysetPredicate.Build<Sample>([(set.FindProperty("Bool")!, true), (set.FindProperty("Id")!, false)], [true, 3]);

        (await context.Samples.Where(afterGuid).Select(s => s.Id).OrderBy(i => i).ToListAsync(Ct)).Should().Equal(3, 4, 5);
        (await context.Samples.Where(beforeGuid).Select(s => s.Id).ToListAsync(Ct)).Should().Equal(1);
        (await context.Samples.Where(afterFalse).Select(s => s.Id).OrderBy(i => i).ToListAsync(Ct)).Should().Equal(3, 4, 5);
        (await context.Samples.Where(afterTrue).Select(s => s.Id).OrderBy(i => i).ToListAsync(Ct)).Should().Equal(1, 2, 4, 5);
    }

    [Fact]
    public async Task Null_sorts_first_ascending_and_last_descending_in_pages_too()
    {
        await using var host = await StartAsync();

        var ascending = await PageAsync(host.Client, "order: { maybeInt: ASC }");
        var descending = await PageAsync(host.Client, "order: { maybeInt: DESC }");

        ascending.Should().Equal(1, 4, 3, 2, 5);
        descending.Should().Equal(2, 5, 3, 1, 4);
    }

    [Fact]
    public async Task Second_column_after_a_nullable_one()
    {
        await using var host = await StartAsync();

        var paged = await PageAsync(host.Client, "order: [{ maybeInt: DESC }, { short: DESC }]");

        paged.Should().Equal(5, 2, 3, 1, 4);
    }

    [Fact]
    public async Task Where_on_a_nullable_enum_matches_a_value_and_null()
    {
        await using var host = await StartAsync();

        var value = await host.Client.QueryAsync(
            "{ samples(where: { maybeStatus: { eq: OUT_OF_STOCK } }) { nodes { id } } }", cancellationToken: Ct);
        var none = await host.Client.QueryAsync(
            "{ samples(where: { maybeStatus: { eq: null } }) { nodes { id } } }", cancellationToken: Ct);

        value.ErrorList.Should().BeEmpty();
        none.ErrorList.Should().BeEmpty();
        Ids(value.Data).Should().BeEquivalentTo([2, 5]);
        Ids(none.Data).Should().BeEquivalentTo([1, 4]);
    }

    [Fact]
    public async Task Nullable_enum_pages_across_its_nulls()
    {
        await using var host = await StartAsync();

        // Enums order by their numbers (Active 0, OutOfStock 1); null first ascending, last descending.
        var ascending = await PageAsync(host.Client, "order: { maybeStatus: ASC }");
        var descending = await PageAsync(host.Client, "order: { maybeStatus: DESC }");

        ascending.Should().Equal(1, 4, 3, 2, 5);
        descending.Should().Equal(2, 5, 3, 1, 4);
    }

    [Fact]
    public async Task Nullable_enum_cursor_round_trips_a_null_and_a_value()
    {
        await using var host = await StartAsync();

        // After the second null (id 4) come the values; after the active row (id 3) come the out-of-stock rows.
        var first = await host.Client.QueryAsync(
            "{ samples(first: 2 order: { maybeStatus: ASC }) { nodes { id } pageInfo { endCursor } } }", cancellationToken: Ct);
        first.ErrorList.Should().BeEmpty();
        Ids(first.Data).Should().Equal(1, 4);
        var afterNull = first.Data.GetProperty("samples").GetProperty("pageInfo").GetProperty("endCursor").GetString();

        var second = await host.Client.QueryAsync(
            $"{{ samples(first: 1 order: {{ maybeStatus: ASC }} after: \"{afterNull}\") {{ nodes {{ id maybeStatus }} pageInfo {{ endCursor }} }} }}",
            cancellationToken: Ct);
        second.ErrorList.Should().BeEmpty();
        Ids(second.Data).Should().Equal(3);
        var afterValue = second.Data.GetProperty("samples").GetProperty("pageInfo").GetProperty("endCursor").GetString();

        var third = await host.Client.QueryAsync(
            $"{{ samples(order: {{ maybeStatus: ASC }} after: \"{afterValue}\") {{ nodes {{ id }} }} }}", cancellationToken: Ct);
        third.ErrorList.Should().BeEmpty();
        Ids(third.Data).Should().Equal(2, 5);
    }

    [Fact]
    public async Task An_enum_value_without_a_member_name_in_an_ordering_column_is_a_logged_INTERNAL_cursor_error()
    {
        await using var host = await StartAsync();
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<SampleContext>();
            var row = await context.Samples.SingleAsync(s => s.Id == 5, Ct);
            row.Status = (ProductStatus)7;
            await context.SaveChangesAsync(Ct);
        }

        // Ascending by status the undefined value (7) comes last, so it ends the page.
        var response = await host.Client.QueryAsync(
            "{ samples(order: { status: ASC }) { nodes { id } pageInfo { hasNextPage endCursor } } }", cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("INTERNAL");
        var error = response.ErrorList[0];
        error.GetProperty("message").GetString().Should().Be("The server could not process the request.");
        error.GetProperty("path").EnumerateArray().Select(p => p.GetString()).Should().Equal("samples", "pageInfo", "endCursor");
        var samples = response.Data.GetProperty("samples");
        samples.GetProperty("nodes").GetArrayLength().Should().Be(RowCount, "only the cursor fails");
        samples.GetProperty("pageInfo").GetProperty("endCursor").ValueKind.Should().Be(JsonValueKind.Null);
        host.Logs.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error && e.Category == "LittleMonkeyGene.GraphQL")
            .Which.Exception!.Message.Should().Contain("no member name");

        // An edge's cursor is not nullable, so its error nulls the page, never with Hot Chocolate's generic error.
        var edges = await host.Client.QueryAsync(
            "{ samples(order: { status: ASC }) { edges { cursor node { id } } } }", cancellationToken: Ct);

        edges.ErrorCodes.Should().Equal("INTERNAL");
        edges.ErrorList[0].GetProperty("path").EnumerateArray().Select(p => p.ValueKind == JsonValueKind.Number ? p.GetInt32().ToString(System.Globalization.CultureInfo.InvariantCulture) : p.GetString())
            .Should().Equal("samples", "edges", "4", "cursor");
    }

    private static async Task<List<int>> PageAsync(HttpClient client, string order)
    {
        var ids = new List<int>();
        string? after = null;
        for (var i = 0; i <= RowCount; i++)
        {
            var argument = after is null ? string.Empty : $"after: \"{after}\"";
            var page = await client.QueryAsync(
                $"{{ samples(first: 1 {order} {argument}) {{ nodes {{ id }} pageInfo {{ hasNextPage endCursor }} }} }}",
                cancellationToken: Ct);
            page.ErrorList.Should().BeEmpty();
            ids.AddRange(Ids(page.Data));
            var pageInfo = page.Data.GetProperty("samples").GetProperty("pageInfo");
            if (!pageInfo.GetProperty("hasNextPage").GetBoolean())
            {
                return ids;
            }

            after = pageInfo.GetProperty("endCursor").GetString();
        }

        throw new InvalidOperationException("The pages do not end.");
    }

    private static List<int> Ids(JsonElement data)
        => [.. data.GetProperty("samples").GetProperty("nodes").EnumerateArray().Select(n => n.GetProperty("id").GetInt32())];

    private static Sample Row(int id, int? maybeInt) => new()
    {
        Id = id,
        Long = 5_000_000_000 + id,
        Short = (short)(id == 1 ? 9 : id),
        Byte = (byte)(200 + id),
        Decimal = 10m + (id / 100m),
        Double = id + 0.5,
        Single = id == 3 ? 0.5f : id,
        Bool = id == 3,
        Text = $"t{id}",
        Guid = Guid.Parse($"00000000-0000-0000-0000-00000000000{id}"),
        When = new DateTimeOffset(2026, 12, 4, 9, id, 0, TimeSpan.Zero),
        Day = new DateOnly(2026, 12, 4 + id),
        Time = new TimeOnly(10, id),
        Span = TimeSpan.FromHours(id),
        Bytes = [(byte)id, (byte)id],
        Status = id % 2 == 1 ? ProductStatus.OutOfStock : ProductStatus.Active,
        MaybeInt = maybeInt,

        // Null, a value and a tie, in an order of their own: 1 and 4 null, 2 and 5 out of stock, 3 active.
        MaybeStatus = id switch
        {
            1 or 4 => null,
            3 => ProductStatus.Active,
            _ => ProductStatus.OutOfStock,
        },
    };

    private static async Task<SampleHost> StartAsync()
    {
        var db = await TestDatabase.CreateAsync(Ct);
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        var logs = new LogCollector();
        builder.Logging.AddProvider(logs);
        builder.Services.AddSingleton(new ApiModelBuilder().Entity<Sample>("Samples", _ => { }).Build());
        builder.Services.AddInProcessApi<SampleContext>();
        builder.Services.AddDbContext<SampleContext>(o => db.Use(o));
        builder.Services.AddGraphQLApi<SampleContext>(() => SampleGraphQL.Sets).DisableIntrospection(false);
        var app = builder.Build();
        app.MapGraphQLApi<SampleContext>("graphql");
        try
        {
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var context = scope.ServiceProvider.GetRequiredService<SampleContext>();
                await context.Database.EnsureCreatedAsync(Ct);
                context.Samples.AddRange(Row(1, null), Row(2, 5), Row(3, 1), Row(4, null), Row(5, 5));
                await context.SaveChangesAsync(Ct);
                await db.ResetKeySequencesAsync(context, Ct);
            }

            await app.StartAsync(Ct);
        }
        catch
        {
            await app.DisposeAsync();
            await db.DisposeAsync();
            throw;
        }

        return new SampleHost(app, db, logs);
    }

    private sealed class SampleHost(WebApplication app, TestDatabase db, LogCollector logs) : IAsyncDisposable
    {
        public HttpClient Client { get; } = app.GetTestClient();

        public LogCollector Logs => logs;

        public IServiceProvider Services => app.Services;

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await app.DisposeAsync();
            await db.DisposeAsync();
        }
    }
}
