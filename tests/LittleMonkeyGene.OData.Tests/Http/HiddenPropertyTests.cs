using System.Net;
using System.Text;
using System.Text.Json;
using LittleMonkeyGene.OData.Tests.Models.Sales;
using LittleMonkeyGene.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.OData.Tests.Http;

/// <summary>
/// A hidden scalar property over OData: an order's <see cref="Order.InternalNote"/>, seeded with values that start with
/// <see cref="Value"/>, is hidden by the API configuration. It is absent from <c>$metadata</c>, <c>$openapi</c> and every
/// response, refused as an unknown property in queries and writes, never selected for a client, and kept by a PUT.
/// </summary>
public sealed class HiddenPropertyTests
{
    /// <summary>
    /// The hidden property's name.
    /// </summary>
    private const string Hidden = "InternalNote";

    /// <summary>
    /// An unknown property's name of the same length as <see cref="Hidden"/>.
    /// </summary>
    private const string Unknown = "ExternalNote";

    /// <summary>
    /// The start of every value of the hidden property, the seeded ones and the one <see cref="NoteOnInsert"/> sets.
    /// </summary>
    private const string Value = "Q7X9";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Metadata_and_openapi_do_not_name_the_property()
    {
        await using var plain = await SalesHost.StartAsync();
        await using var host = await StartAsync();

        // The control: without the configuration every document names the property.
        (await plain.Client.GetStringAsync("/odata/$metadata", Ct)).Should().Contain($"<Property Name=\"{Hidden}\"");
        (await plain.Client.GetStringAsync("/odata/$openapi", Ct)).Should().Contain(Hidden);
        (await plain.Client.GetStringAsync("/odata/$openapi?version=3.0", Ct)).Should().Contain(Hidden);

        var metadata = await host.Client.GetStringAsync("/odata/$metadata", Ct);
        var openapi = await host.Client.GetStringAsync("/odata/$openapi", Ct);
        var openapi30 = await host.Client.GetStringAsync("/odata/$openapi?version=3.0", Ct);

        metadata.Should().Contain("<Property Name=\"Number\"").And.NotContain(Hidden).And.NotContain(Value);
        openapi.Should().Contain("Number").And.NotContain(Hidden).And.NotContain(Value);
        openapi30.Should().Contain("\"openapi\": \"3.0").And.Contain("Number").And.NotContain(Hidden).And.NotContain(Value);
    }

    [Theory]
    [InlineData("/odata/Orders")]
    [InlineData("/odata/Orders(1)")]
    [InlineData("/odata/Orders(1)?$select=*")]
    [InlineData("/odata/Orders?$filter=Number eq 'A-01'&$orderby=Id desc&$top=3")]
    [InlineData("/odata/Customers(1)/Orders")]
    [InlineData("/odata/Customers?$expand=Orders")]
    [InlineData("/odata/Customers(1)?$expand=Orders($select=*)")]
    [InlineData("/odata/Customers(1)?$expand=Orders($filter=Number ne 'A-02';$orderby=Number desc;$top=5;$expand=Lines)")]
    [InlineData("/odata/OrderLines(1)?$expand=Order")]
    [InlineData("/odata/Orders(1)/Lines(1)?$expand=Order($select=*)")]
    public async Task Responses_do_not_contain_the_property(string url)
    {
        await using var plain = await SalesHost.StartAsync(linesAtRoot: true);
        await using var host = await StartAsync();

        var control = await BodyAsync(await plain.Client.GetAsync(url, Ct));
        var body = await BodyAsync(await host.Client.GetAsync(url, Ct));

        // The control: without the configuration the same response carries the property and its value.
        control.Should().Contain(Hidden).And.Contain(Value);
        body.Should().Contain("Number").And.NotContain(Hidden).And.NotContain(Value);
    }

    [Fact]
    public async Task Write_responses_do_not_contain_the_property()
    {
        await using var host = await StartAsync();

        using var post = await SendAsync(
            host,
            HttpMethod.Post,
            "/odata/Orders",
            """{"CustomerId":1,"Number":"C-01","Placed":"2026-03-01T12:00:00Z"}""",
            prefer: "return=representation");
        var postBody = await post.Content.ReadAsStringAsync(Ct);
        post.StatusCode.Should().Be(HttpStatusCode.Created, postBody);
        using var posted = JsonDocument.Parse(postBody);
        var id = posted.RootElement.GetProperty("Id").GetInt32();

        using var patch = await SendAsync(
            host,
            HttpMethod.Patch,
            "/odata/Orders(1)",
            """{"Number":"A-90"}""",
            prefer: "return=representation",
            ifMatch: await ETagOfAsync(host, "/odata/Orders(1)"));
        using var put = await SendAsync(
            host,
            HttpMethod.Put,
            "/odata/Orders(2)",
            """{"Id":2,"CustomerId":1,"Number":"A-91","Placed":"2026-01-02T12:00:00Z","Version":"00000000-0000-0000-0000-000000000002"}""",
            prefer: "return=representation",
            ifMatch: await ETagOfAsync(host, "/odata/Orders(2)"));

        // The control: the step set the hidden property on insert, and the updates kept the seeded values.
        (await NotesAsync(host)).Should().Contain([(1, "Q7X9-01"), (2, "Q7X9-02"), (id, NoteOnInsert.Note)]);
        postBody.Should().Contain("C-01").And.NotContain(Hidden).And.NotContain(Value);
        Headers(post).Should().NotContain(Hidden).And.NotContain(Value);
        foreach (var response in new[] { patch, put })
        {
            var body = await response.Content.ReadAsStringAsync(Ct);
            response.StatusCode.Should().Be(HttpStatusCode.OK, body);
            body.Should().Contain("\"Number\":\"A-9").And.NotContain(Hidden).And.NotContain(Value);
            Headers(response).Should().NotContain(Hidden).And.NotContain(Value);
        }
    }

    [Theory]
    [InlineData("/odata/Orders?$select={0}")]
    [InlineData("/odata/Orders?$select=Id,{0}")]
    [InlineData("/odata/Orders(1)?$select={0}")]
    [InlineData("/odata/Orders?$filter={0} eq 'Q7X9-01'")]
    [InlineData("/odata/Orders?$filter=startswith({0}, 'Q7X9')")]
    [InlineData("/odata/Orders?$orderby={0} desc")]
    [InlineData("/odata/Orders/$count?$filter={0} eq 'Q7X9-01'")]
    [InlineData("/odata/Orders?$count=true&$filter={0} ne null")]
    [InlineData("/odata/Customers?$expand=Orders($select={0})")]
    [InlineData("/odata/Customers?$expand=Orders($filter={0} eq 'Q7X9-01')")]
    [InlineData("/odata/Customers?$expand=Orders($orderby={0})")]
    [InlineData("/odata/Customers?$expand=Orders($expand=Lines;$select=Id,{0})")]
    [InlineData("/odata/Customers?$filter=Orders/any(o: o/{0} eq 'Q7X9-01')")]
    [InlineData("/odata/Customers?$filter=Orders/all(o: o/{0} ne null)")]
    [InlineData("/odata/Customers(1)/Orders?$filter={0} eq 'Q7X9-01'")]
    [InlineData("/odata/OrderLines?$filter=Order/{0} eq 'Q7X9-01'")]
    [InlineData("/odata/OrderLines?$orderby=Order/{0}")]
    public async Task Select_filter_orderby_on_it_answer_as_unknown(string template)
    {
        await using var host = await StartAsync();

        var control = await host.Client.GetAsync(Url(template, "Number").Replace("'Q7X9-01'", "'A-01'", StringComparison.Ordinal), Ct);
        var hidden = await host.Client.GetAsync(Url(template, Hidden), Ct);
        var unknown = await host.Client.GetAsync(Url(template, Unknown), Ct);

        control.StatusCode.Should().Be(HttpStatusCode.OK, await control.Content.ReadAsStringAsync(Ct));
        await ShouldAnswerAsUnknownAsync(hidden, unknown);
    }

    [Theory]
    [InlineData("POST", "/odata/Orders", """{"CustomerId":1,"Number":"C-01","Placed":"2026-03-01T12:00:00Z"{0}}""")]
    [InlineData("PATCH", "/odata/Orders(1)", """{"Number":"A-90"{0}}""")]
    [InlineData("PUT", "/odata/Orders(1)", """{"Id":1,"CustomerId":1,"Number":"A-90","Placed":"2026-01-01T12:00:00Z","Version":"00000000-0000-0000-0000-000000000001"{0}}""")]
    public async Task Post_and_patch_naming_it_answer_as_unknown(string method, string url, string template)
    {
        await using var host = await StartAsync();

        var hidden = await SendAsync(host, new HttpMethod(method), url, Body(template, $",\"{Hidden}\":\"x\""));
        var unknown = await SendAsync(host, new HttpMethod(method), url, Body(template, $",\"{Unknown}\":\"x\""));
        var notes = await NotesAsync(host);
        var control = await SendAsync(host, new HttpMethod(method), url, Body(template, string.Empty), ifMatch: method == "POST" ? null : "*");

        await ShouldAnswerAsUnknownAsync(hidden, unknown);
        notes.Should().HaveCount(26).And.OnlyContain(n => n.Note!.StartsWith(Value, StringComparison.Ordinal));
        control.IsSuccessStatusCode.Should().BeTrue(await control.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Put_keeps_the_database_value()
    {
        await using var host = await StartAsync();

        var response = await SendAsync(
            host,
            HttpMethod.Put,
            "/odata/Orders(1)",
            """{"Id":1,"CustomerId":1,"Number":"A-90","Placed":"2026-01-01T12:00:00Z","Version":"00000000-0000-0000-0000-000000000001"}""",
            ifMatch: await ETagOfAsync(host, "/odata/Orders(1)"));

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Ct));
        var order = await host.InScopeAsync(c => c.Orders.AsNoTracking().SingleAsync(o => o.Id == 1, Ct));
        order.Number.Should().Be("A-90");
        order.InternalNote.Should().Be("Q7X9-01");
    }

    [Theory]
    [InlineData("/odata/Orders(1)/{0}")]
    [InlineData("/odata/Orders(1)/{0}/$value")]
    public async Task Property_path_answers_as_unknown(string template)
    {
        await using var host = await StartAsync();

        var exposed = await host.Client.GetAsync(Url(template, "Number"), Ct);
        var hidden = await host.Client.GetAsync(Url(template, Hidden), Ct);
        var unknown = await host.Client.GetAsync(Url(template, Unknown), Ct);

        // The control is deliberately a 400, not a 200: property paths are unsupported, so an exposed property is
        // refused too, but differently; the hidden one is not found, as the unknown one is.
        exposed.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await exposed.Content.ReadAsStringAsync(Ct)).Should().Contain("The path segment 'Number' is not supported.");
        await ShouldAnswerAsUnknownAsync(hidden, unknown, HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("/odata/Customers?$expand=Orders")]
    [InlineData("/odata/Customers(1)?$expand=Orders($select=*;$expand=Lines)")]
    [InlineData("/odata/Customers(1)/Orders?$expand=Lines")]
    [InlineData("/odata/Orders?$expand=Lines")]
    [InlineData("/odata/Orders(1)?$expand=Customer")]
    [InlineData("/odata/OrderLines?$expand=Order")]
    [InlineData("/odata/OrderLines(1)?$expand=Order($select=Number)")]
    public async Task Expand_does_not_select_the_column(string url)
    {
        await using var host = await StartAsync();

        var response = await host.Client.GetAsync(url, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        var orders = host.Sql.Where(s => s.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase) && s.Contains("Orders", StringComparison.Ordinal)).ToList();
        orders.Should().NotBeEmpty("the request reads orders");
        orders.Should().AllSatisfy(s => s.Should().MatchRegex(SqlPatterns.IdentifierPattern("Number")).And.NotContain(Hidden));

        // The control: a read of the database itself selects the column.
        var before = host.Sql.Count;
        await host.InScopeAsync(c => c.Orders.AsNoTracking().ToListAsync(Ct));
        host.Sql.Skip(before).Should().ContainSingle().Which.Should().MatchRegex(SqlPatterns.IdentifierPattern(Hidden));
    }

    [Fact]
    public async Task Etag_is_still_written_for_a_type_with_hidden_properties()
    {
        await using var plain = await SalesHost.StartAsync();
        await using var host = await StartAsync();

        var control = await ETagOfAsync(plain, "/odata/Orders(1)");
        var single = await host.Client.GetAsync("/odata/Orders(1)", Ct);
        using var list = JsonDocument.Parse(await host.Client.GetStringAsync("/odata/Orders?$filter=Id eq 1", Ct));
        var metadata = await host.Client.GetStringAsync("/odata/$metadata", Ct);

        // The ETag is the token's, the same as without the configuration.
        single.Headers.ETag.Should().NotBeNull();
        single.Headers.ETag!.ToString().Should().Be(control);
        list.RootElement.GetProperty("value")[0].GetProperty("@odata.etag").GetString().Should().Be(control);
        metadata.Should().Contain("Org.OData.Core.V1.OptimisticConcurrency").And.Contain("<PropertyPath>Version</PropertyPath>");
    }

    [Theory]
    [InlineData("GET", "/odata/FirstOrder()")]
    [InlineData("GET", "/odata/FirstOrder()?$expand=Lines")]
    [InlineData("GET", "/odata/AllOrders()")]
    [InlineData("GET", "/odata/AllOrders()?$expand=Customer")]
    [InlineData("GET", "/odata/NotedOrders()")]
    [InlineData("GET", "/odata/NotedOrders()?$expand=Lines&$orderby=Id desc")]
    [InlineData("POST", "/odata/TouchOrder")]
    public async Task Operation_results_do_not_contain_the_property(string method, string url)
    {
        await using var plain = await StartWithOperationsAsync(hide: false);
        await using var host = await StartWithOperationsAsync(hide: true);

        var control = await BodyAsync(await SendAsync(plain, new HttpMethod(method), url, "{}"));
        var body = await BodyAsync(await SendAsync(host, new HttpMethod(method), url, "{}"));

        // The control: without the configuration the operation's result carries the property and its value.
        control.Should().Contain(Hidden).And.Contain(Value);
        body.Should().Contain("Number").And.NotContain(Hidden).And.NotContain(Value);
    }

    private static Task<SalesHost> StartAsync()
        => SalesHost.StartAsync(
            model: m => m.Configure(static r => new ApiConfiguration<SalesContext>(r).Hide<Order>(o => o.InternalNote)),
            services: s => s.AddScoped<NoteOnInsert>(),
            linesAtRoot: true,
            orders: o => o.BeforeInsert<NoteOnInsert>());

    // The operations read and filter on the hidden note, as host code may; their results go to the client.
    private static Task<SalesHost> StartWithOperationsAsync(bool hide)
        => SalesHost.StartAsync(
            model: m =>
            {
                m.Function<FirstOrder, NoArgs, Order>("FirstOrder")
                    .Function<AllOrders, NoArgs, IReadOnlyList<Order>>("AllOrders")
                    .Function<NotedOrders, NoArgs, IQueryable<Order>>("NotedOrders")
                    .Action<TouchOrder, NoArgs, Order>("TouchOrder");
                if (hide)
                {
                    m.Configure(static r => new ApiConfiguration<SalesContext>(r).Hide<Order>(o => o.InternalNote));
                }
            },
            operations:
            [
                new OperationEntry<NoArgs>("FirstOrder", typeof(FirstOrder), null, [], [], false, _ => NoArgs.Value),
                new OperationEntry<NoArgs>("AllOrders", typeof(AllOrders), null, [], [], false, _ => NoArgs.Value),
                new OperationEntry<NoArgs>("NotedOrders", typeof(NotedOrders), null, [], [], false, _ => NoArgs.Value),
                new OperationEntry<NoArgs>("TouchOrder", typeof(TouchOrder), null, [], [], false, _ => NoArgs.Value),
            ],
            services: s => s.AddScoped<FirstOrder>().AddScoped<AllOrders>().AddScoped<NotedOrders>().AddScoped<TouchOrder>(),
            linesAtRoot: true);

    private static string Url(string template, string name) => template.Replace("{0}", name, StringComparison.Ordinal);

    private static string Body(string template, string extra) => template.Replace("{0}", extra, StringComparison.Ordinal);

    /// <summary>
    /// Asserts that the answer for the hidden name is the answer for the unknown one, with the name as typed.
    /// </summary>
    private static async Task ShouldAnswerAsUnknownAsync(
        HttpResponseMessage hidden,
        HttpResponseMessage unknown,
        HttpStatusCode expected = HttpStatusCode.BadRequest)
    {
        var hiddenBody = await hidden.Content.ReadAsStringAsync(Ct);
        var unknownBody = await unknown.Content.ReadAsStringAsync(Ct);
        unknown.StatusCode.Should().Be(expected, unknownBody);
        using (var json = JsonDocument.Parse(unknownBody))
        {
            json.RootElement.GetProperty("error").GetProperty("code").GetString().Should().Be(expected.ToString());
            json.RootElement.GetProperty("error").GetProperty("message").GetString().Should().Contain(Unknown);
        }

        hidden.StatusCode.Should().Be(unknown.StatusCode);
        hiddenBody.Replace(Hidden, Unknown, StringComparison.Ordinal).Should().Be(unknownBody);
        hiddenBody.Should().NotContain(Value);
    }

    private static async Task<string> BodyAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        return body;
    }

    private static string Headers(HttpResponseMessage response)
        => string.Join('\n', response.Headers.Concat(response.Content.Headers).Select(h => $"{h.Key}: {string.Join(", ", h.Value)}"));

    private static Task<List<(int Id, string? Note)>> NotesAsync(SalesHost host)
        => host.InScopeAsync(async c => (await c.Orders.AsNoTracking().OrderBy(o => o.Id).Select(o => new { o.Id, o.InternalNote }).ToListAsync(Ct))
            .ConvertAll(o => (o.Id, o.InternalNote)));

    private static async Task<string> ETagOfAsync(SalesHost host, string url)
    {
        var response = await host.Client.GetAsync(url, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return response.Headers.ETag!.ToString();
    }

    private static async Task<HttpResponseMessage> SendAsync(
        SalesHost host,
        HttpMethod method,
        string url,
        string json,
        string? prefer = null,
        string? ifMatch = null)
    {
        using var request = new HttpRequestMessage(method, url)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        if (prefer is not null)
        {
            request.Headers.TryAddWithoutValidation("Prefer", prefer).Should().BeTrue();
        }

        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch).Should().BeTrue();
        }

        return await host.Client.SendAsync(request, Ct);
    }

    /// <summary>
    /// Sets the hidden note of every new order, as a host sets a hidden property no client may write.
    /// </summary>
    public sealed class NoteOnInsert : IBeforeInsert<Order>
    {
        /// <summary>
        /// The note a new order gets.
        /// </summary>
        public const string Note = "Q7X9-NEW";

        /// <inheritdoc />
        public ValueTask<HookResult> BeforeInsert(Order item, WriteContext<Order> context)
        {
            item.InternalNote = Note;
            return ValueTask.FromResult(HookResult.Continue);
        }
    }

    /// <summary>
    /// Returns the first order with a hidden note, read through <c>ctx.Query</c>.
    /// </summary>
    public sealed class FirstOrder : IFunction<NoArgs, Order>
    {
        /// <inheritdoc />
        public Order Invoke(NoArgs args, FunctionContext context)
            => context.Query.Set<Order>().Where(o => o.InternalNote!.StartsWith(Value)).OrderBy(o => o.Id).First();
    }

    /// <summary>
    /// Returns the orders as a list, read through <c>ctx.Query</c>.
    /// </summary>
    public sealed class AllOrders : IFunction<NoArgs, IReadOnlyList<Order>>
    {
        /// <inheritdoc />
        public IReadOnlyList<Order> Invoke(NoArgs args, FunctionContext context)
            => [.. context.Query.Set<Order>().OrderBy(o => o.Id)];
    }

    /// <summary>
    /// A composable function over the orders with a hidden note.
    /// </summary>
    public sealed class NotedOrders : IFunction<NoArgs, IQueryable<Order>>
    {
        /// <inheritdoc />
        public IQueryable<Order> Invoke(NoArgs args, FunctionContext context)
            => context.Query.Set<Order>().Where(o => o.InternalNote!.StartsWith(Value));
    }

    /// <summary>
    /// Reads the first order through <c>ctx.Db</c>, sees its note and returns it.
    /// </summary>
    public sealed class TouchOrder : IAction<NoArgs, Order>
    {
        /// <inheritdoc />
        public async ValueTask<ApiResult<Order>> InvokeAsync(NoArgs args, ActionContext context, CancellationToken cancellationToken)
        {
            var order = await context.Db.Set<Order>().OrderBy(o => o.Id).FirstAsync(cancellationToken);
            return order.InternalNote!.StartsWith(Value, StringComparison.Ordinal)
                ? order
                : new Problem(ProblemKind.Invalid, "The action did not see the note.");
        }
    }
}
