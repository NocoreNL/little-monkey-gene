using System.Collections.Concurrent;
using System.Data.Common;
using System.Linq.Expressions;
using System.Net;
using System.Text;
using System.Text.Json;
using LittleMonkeyGene.OData.Tests.Models;
using LittleMonkeyGene.Testing.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Sample = LittleMonkeyGene.Samples.Shop;

namespace LittleMonkeyGene.OData.Tests.Http;

/// <summary>
/// Bound operations at the end of a navigation path: the path is walked as for a read, each hop checked, and the
/// operation runs on the entity or the collection the path addresses.
/// </summary>
public sealed class OperationPathTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Bound_action_at_the_end_of_a_path()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await PostAsync(shop.Client(), "/odata/Categories(1)/Products(1)/Discontinue", """{"reason":"old"}""");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        json.RootElement.GetProperty("Name").GetString().Should().Be("Hammer");
        json.RootElement.GetProperty("Discontinued").GetBoolean().Should().BeTrue();
        (await ProductAsync(shop, 1))!.Discontinued.Should().BeTrue();
    }

    [Fact]
    public async Task Hidden_middle_hop_is_404()
    {
        await using var shop = await ShopFactory.StartAsync();

        // The lantern is tenant 2's, in the hidden archive category.
        var response = await PostAsync(shop.Client(tenant: "2"), "/odata/Categories(3)/Products(4)/Discontinue", """{"reason":"old"}""");
        var read = await shop.Client(tenant: "2").GetAsync("/odata/Categories(3)/Products(4)", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Message(response)).Should().Be("There is no Categories with key 3.").And.Be(await Message(read));
        (await ProductAsync(shop, 4))!.Discontinued.Should().BeFalse();
    }

    [Fact]
    public async Task Key_not_under_the_parent_is_404()
    {
        await using var shop = await ShopFactory.StartAsync();

        // The hammer is a tool, not a garden product.
        var response = await PostAsync(shop.Client(), "/odata/Categories(2)/Products(1)/Discontinue", """{"reason":"old"}""");
        var read = await shop.Client().GetAsync("/odata/Categories(2)/Products(1)", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Message(response)).Should().Be("There is no Products with key 1.").And.Be(await Message(read));
        (await ProductAsync(shop, 1))!.Discontinued.Should().BeFalse();
    }

    [Fact]
    public async Task Collection_action_on_a_path_acts_on_that_collection_only()
    {
        await using var shop = await ShopFactory.StartAsync();
        await AddShearsAsync(shop);

        var response = await PostAsync(shop.Client(), "/odata/Categories(1)/Products/ArchiveDiscontinued", null);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        json.RootElement.GetProperty("value").GetInt32().Should().Be(1);
        (await ProductAsync(shop, 2)).Should().BeNull();
        (await ProductAsync(shop, 60))!.Discontinued.Should().BeTrue();
        (await ProductAsync(shop, 1)).Should().NotBeNull();
    }

    [Fact]
    public async Task Collection_action_under_a_hidden_parent_is_404()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await PostAsync(shop.Client(tenant: "2"), "/odata/Categories(3)/Products/ArchiveDiscontinued", null);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Message(response)).Should().Be("There is no Categories with key 3.");
    }

    [Fact]
    public async Task Bound_function_at_the_end_of_a_reference()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().GetAsync("/odata/Products(1)/Category/CategorySummary()", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        json.RootElement.GetProperty("Products").GetInt32().Should().Be(2);
    }

    [Fact]
    public async Task Bound_function_at_the_end_of_a_hidden_reference_is_404()
    {
        await using var shop = await ShopFactory.StartAsync();

        // The lantern's category is the hidden archive.
        var response = await shop.Client(tenant: "2").GetAsync("/odata/Products(4)/Category/CategorySummary()", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Message(response)).Should().Be("The path 'Products(4)/Category' addresses no visible entity.");
    }

    [Fact]
    public async Task Path_over_the_limit_is_400()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await PostAsync(
            shop.Client(),
            "/odata/Categories(1)/Products(1)/Category/Products(1)/Category/Products(1)/Discontinue",
            """{"reason":"old"}""");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Message(response)).Should().Be("The path has 5 navigations; at most 4 are allowed (ODataOptions.MaxPathNavigations).");
        (await ProductAsync(shop, 1))!.Discontinued.Should().BeFalse();
    }

    [Fact]
    public async Task If_match_current_on_a_path_bound_action_is_200()
    {
        await using var host = await ActionTests.AccountHostAsync(Wider);
        var etag = await ETagOfAsync(host, "/odata/Accounts(1)");

        var response = await PostAsync(host.Client, "/odata/Branches(1)/Accounts(1)/RenameAccount", """{"name":"Renamed"}""", etag);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.ETag!.ToString().Should().Be(await ETagOfAsync(host, "/odata/Accounts(1)"));
        (await AccountAsync(host, 1)).Name.Should().Be("Renamed");
    }

    [Fact]
    public async Task If_match_stale_on_a_path_bound_action_is_412()
    {
        await using var host = await ActionTests.AccountHostAsync(Wider);
        var stale = await ETagOfAsync(host, "/odata/Accounts(1)");
        (await PostAsync(host.Client, "/odata/Accounts(1)/RenameAccount", """{"name":"Once"}""")).StatusCode.Should().Be(HttpStatusCode.OK);

        var response = await PostAsync(host.Client, "/odata/Branches(1)/Accounts(1)/RenameAccount", """{"name":"Twice"}""", stale);

        response.StatusCode.Should().Be(HttpStatusCode.PreconditionFailed);
        (await Message(response)).Should().Be("The entity was changed by someone else since it was read.");
        (await AccountAsync(host, 1)).Name.Should().Be("Once");
    }

    [Theory]
    [InlineData("/odata/Branches(1)/Accounts(3)/RenameAccount", "There is no Accounts with key 3.")]
    [InlineData("/odata/Branches(1)/Accounts(4)/RenameAccount", "There is no Accounts with key 4.")]
    [InlineData("/odata/Branches(99)/Accounts(1)/RenameAccount", "There is no Branches with key 99.")]
    public async Task If_match_star_on_a_path_that_addresses_nothing_is_412(string path, string message)
    {
        await using var host = await ActionTests.AccountHostAsync(Wider);

        var star = await PostAsync(host.Client, path, """{"name":"Seen"}""", "*");
        var none = await PostAsync(host.Client, path, """{"name":"Seen"}""");

        star.StatusCode.Should().Be(HttpStatusCode.PreconditionFailed);
        (await Message(star)).Should().Be(message);
        none.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Message(none)).Should().Be(message);
        (await host.InScopeAsync(db => db.Accounts.CountAsync(a => a.Name == "Seen", Ct))).Should().Be(0);
    }

    [Fact]
    public async Task Path_bound_action_is_one_locate()
    {
        var commands = new CommandRecorder();
        await using var host = await ActionTests.AccountHostAsync(
            Wider,
            services: s => s.ConfigureDbContext<LedgerContext>(o => o.AddInterceptors(commands)));
        commands.Clear();

        var response = await PostAsync(host.Client, "/odata/Branches(1)/Accounts(1)/RenameAccount", """{"name":"Renamed"}""");

        // The walk's commands, those that reach the branch: its anchor check, then the action's one locate of the
        // account through it; no separate check of the account under its branch.
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var walk = commands.Texts.Where(t => t.Contains("Branches", StringComparison.Ordinal)).ToList();
        walk.Should().HaveCount(2);
        walk[0].Should().NotContain("Accounts");
        walk[1].Should().Contain("Accounts").And.NotContain("EXISTS");
    }

    [Fact]
    public async Task Path_bound_action_orders_the_rows_its_locate_limits()
    {
        // The locate reads two rows through the walked path; a row limit without an ordering throws here.
        await using var host = await ActionTests.AccountHostAsync(
            Wider,
            services: s => s.ConfigureDbContext<LedgerContext>(
                o => o.ConfigureWarnings(w => w.Throw(CoreEventId.RowLimitingOperationWithoutOrderByWarning))));

        var response = await PostAsync(host.Client, "/odata/Branches(1)/Accounts(1)/RenameAccount", """{"name":"Renamed"}""");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await AccountAsync(host, 1)).Name.Should().Be("Renamed");
    }

    [Fact]
    public async Task Middle_hop_hidden_after_the_walk_is_404()
    {
        // The branch passes the walk's anchor check and is hidden from then on, inside the action's locate.
        await using var host = await ActionTests.AccountHostAsync(
            Wider,
            services: s => s.AddScoped<HiddenInOperationsBranchFilter>(),
            branch: b => b.Filter<HiddenInOperationsBranchFilter>());

        var response = await PostAsync(host.Client, "/odata/Branches(1)/Accounts(1)/RenameAccount", """{"name":"Renamed"}""");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Message(response)).Should().Be("There is no Accounts with key 1.");
        (await AccountAsync(host, 1)).Name.Should().NotBe("Renamed");
    }

    /// <summary>
    /// Adds a hidden account in branch 1 and a visible account in no branch.
    /// </summary>
    private static void Wider(LedgerContext context)
        => context.Accounts.AddRange(
            new Account { Id = 3, Name = "Hidden", Version = Guid.NewGuid(), BranchId = 1 },
            new Account { Id = 4, Name = "Other", Version = Guid.NewGuid() });

    /// <summary>
    /// Adds tenant 1's discontinued shears to the garden, so that a discontinued product the caller sees lies outside
    /// the tools.
    /// </summary>
    private static async Task AddShearsAsync(ShopFactory shop)
    {
        await using var scope = shop.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<Sample.ShopContext>();
        context.Products.Add(new Sample.Product { Id = 60, Name = "Shears", Price = 12.0, Discontinued = true, TenantId = 1, CategoryId = 2 });
        await context.SaveChangesAsync(Ct);
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string path, string? body, string? ifMatch = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path);
        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch).Should().BeTrue();
        }

        return await client.SendAsync(request, Ct);
    }

    private static async Task<string> ETagOfAsync(LedgerHost host, string path)
    {
        var response = await host.Client.GetAsync(path, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return response.Headers.ETag!.ToString();
    }

    private static Task<Account> AccountAsync(LedgerHost host, int id)
        => host.InScopeAsync(db => db.Accounts.AsNoTracking().SingleAsync(a => a.Id == id, Ct));

    private static async Task<Sample.Product?> ProductAsync(ShopFactory shop, int id)
    {
        await using var scope = shop.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<Sample.ShopContext>();
        return await context.Products.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, Ct);
    }

    private static async Task<string?> Message(HttpResponseMessage response)
    {
        using var json = await Json(response);
        return json.RootElement.GetProperty("error").GetProperty("message").GetString();
    }

    private static async Task<JsonDocument> Json(HttpResponseMessage response)
        => await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);

    /// <summary>
    /// Hides every branch from a read inside an operation, as if it were hidden after the request walked its path.
    /// </summary>
    private sealed class HiddenInOperationsBranchFilter : IFilter<Branch>
    {
        public Expression<Func<Branch, bool>> Filter(ReadContext context)
            => context.Invocation is null ? b => true : b => false;
    }

    /// <summary>
    /// Keeps the text of every command the database runs.
    /// </summary>
    private sealed class CommandRecorder : DbCommandInterceptor
    {
        private readonly ConcurrentQueue<string> _texts = new();

        public IReadOnlyList<string> Texts => [.. _texts];

        public void Clear() => _texts.Clear();

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            _texts.Enqueue(command.CommandText);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            _texts.Enqueue(command.CommandText);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<object> result,
            CancellationToken cancellationToken = default)
        {
            _texts.Enqueue(command.CommandText);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            _texts.Enqueue(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }
}
