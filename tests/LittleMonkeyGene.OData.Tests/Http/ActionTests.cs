using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using LittleMonkeyGene.OData.Tests.Models;
using LittleMonkeyGene.Testing.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sample = LittleMonkeyGene.Samples.Shop;

namespace LittleMonkeyGene.OData.Tests.Http;

/// <summary>
/// An unbound action that echoes its arguments, to show how each kind of parameter arrives in a body.
/// </summary>
public sealed class TallyAction : IAction<TallyArgs, string>
{
    public ValueTask<ApiResult<string>> InvokeAsync(TallyArgs args, ActionContext context, CancellationToken cancellationToken)
        => ValueTask.FromResult<ApiResult<string>>(string.Create(
            CultureInfo.InvariantCulture,
            $"{args.Status}|{string.Join(",", args.Counts)}|{args.Window.From}-{args.Window.To?.ToString(CultureInfo.InvariantCulture) ?? "open"}|{args.Note ?? "none"}"));
}

public sealed record Route(Span Leg, Span? Detour, IReadOnlyList<Span> Stops, IReadOnlyList<int> Marks);

public sealed record MeasureArgs(IReadOnlyList<Route> Routes);

/// <summary>
/// An unbound action over a collection of records with nested records and collections, to show how they arrive.
/// </summary>
public sealed class Measure : IAction<MeasureArgs, string>
{
    public ValueTask<ApiResult<string>> InvokeAsync(MeasureArgs args, ActionContext context, CancellationToken cancellationToken)
        => ValueTask.FromResult<ApiResult<string>>(string.Join(
            ";",
            args.Routes.Select(r => string.Create(
                CultureInfo.InvariantCulture,
                $"{r.Leg.From}|{r.Detour?.From.ToString(CultureInfo.InvariantCulture) ?? "none"}|{string.Join(",", r.Stops.Select(s => s.From))}|{string.Join(",", r.Marks)}"))));
}

public sealed record RestockArgs(int Quantity);

/// <summary>
/// Adds to the stock of every product, each through the API, so that the products' update hooks run.
/// </summary>
public sealed class RestockProducts : IAction<RestockArgs, NoResult>
{
    public async ValueTask<ApiResult<NoResult>> InvokeAsync(RestockArgs args, ActionContext context, CancellationToken cancellationToken)
    {
        var products = await context.Api.Query<Product>().OrderBy(p => p.Id).ToListAsync(cancellationToken);
        foreach (var product in products.Value)
        {
            var stock = (product.Stock ?? 0) + args.Quantity;
            var updated = await context.Api.UpdateAsync<Product>(product.Id, c => c.Set(p => p.Stock, stock), cancellationToken: cancellationToken);
            if (!updated.IsSuccess)
            {
                return updated.Problem!;
            }
        }

        return NoResult.Value;
    }
}

/// <summary>
/// Refuses a change of the saw's stock, the second product a restock reaches.
/// </summary>
public sealed class SawStockRefused : IValidate<Product>
{
    public ValueTask<HookResult> Validate(Product item, WriteContext<Product> context)
        => ValueTask.FromResult(item.Name == "Saw" ? HookResult.Reject(ProblemKind.Invalid, "The saw cannot be restocked.") : HookResult.Continue);
}

public sealed record RenameArgs(string Name);

/// <summary>
/// Renames an account through the API, so that its version stamp moves on.
/// </summary>
public sealed class RenameAccount : IBoundAction<Account, RenameArgs, Account>
{
    public async ValueTask<ApiResult<Account>> InvokeAsync(Account entity, RenameArgs args, ActionContext context, CancellationToken cancellationToken)
    {
        var name = args.Name;
        var updated = await context.Api.UpdateAsync<Account>(entity.Id, c => c.Set(a => a.Name, name), cancellationToken: cancellationToken);
        return updated.IsSuccess ? updated.Value.Item : updated.Problem!;
    }
}

/// <summary>
/// Touches an account without a result.
/// </summary>
public sealed class TouchAccount : IBoundAction<Account, NoArgs, NoResult>
{
    public async ValueTask<ApiResult<NoResult>> InvokeAsync(Account entity, NoArgs args, ActionContext context, CancellationToken cancellationToken)
    {
        var balance = entity.Balance + 1;
        var updated = await context.Api.UpdateAsync<Account>(entity.Id, c => c.Set(a => a.Balance, balance), cancellationToken: cancellationToken);
        return updated.IsSuccess ? NoResult.Value : updated.Problem!;
    }
}

public sealed class ActionTests
{
    private const string Namespace = "LittleMonkeyGene.Samples.Shop";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Discontinue_sets_the_flag_and_returns_the_product()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await PostAsync(shop.Client(), "/odata/Products(1)/Discontinue", """{"reason":"old"}""");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        json.RootElement.GetProperty("@odata.context").GetString().Should().EndWith("/odata/$metadata#Products/$entity");
        json.RootElement.GetProperty("Name").GetString().Should().Be("Hammer");
        json.RootElement.GetProperty("Discontinued").GetBoolean().Should().BeTrue();
        (await ProductAsync(shop, 1))!.Discontinued.Should().BeTrue();
    }

    [Fact]
    public async Task Qualified_action_name_resolves()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await PostAsync(shop.Client(), $"/odata/Products(1)/{Namespace}.Discontinue", """{"reason":"old"}""");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Discontinue_refusal_of_the_body_is_answered()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await PostAsync(shop.Client(), "/odata/Products(1)/Discontinue", """{"reason":" "}""");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Message(response)).Should().Be("Give a reason to discontinue the product.");
        (await ProductAsync(shop, 1))!.Discontinued.Should().BeFalse();
    }

    [Fact]
    public async Task Discontinue_of_a_hidden_product_is_404()
    {
        await using var shop = await ShopFactory.StartAsync();

        // The drill is tenant 2's.
        var response = await PostAsync(shop.Client(), "/odata/Products(3)/Discontinue", """{"reason":"old"}""");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ProductAsync(shop, 3))!.Discontinued.Should().BeFalse();
    }

    [Fact]
    public async Task PATCH_of_Discontinued_is_refused_by_the_hook()
    {
        await using var shop = await ShopFactory.StartAsync();
        using var client = shop.Client();
        using var request = new HttpRequestMessage(HttpMethod.Patch, "/odata/Products(1)")
        {
            Content = new StringContent("""{"Discontinued":true}""", Encoding.UTF8, "application/json"),
        };

        var response = await client.SendAsync(request, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await Message(response)).Should().Be("A product is discontinued through the Discontinue action only.");
        (await ProductAsync(shop, 1))!.Discontinued.Should().BeFalse();
    }

    [Fact]
    public async Task ArchiveDiscontinued_returns_the_count()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await PostAsync(shop.Client(), "/odata/Products/ArchiveDiscontinued", null);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        json.RootElement.GetProperty("@odata.context").GetString().Should().EndWith("/odata/$metadata#Edm.Int32");
        json.RootElement.GetProperty("value").GetInt32().Should().Be(1);
        (await ProductAsync(shop, 2)).Should().BeNull();
        (await ProductAsync(shop, 1)).Should().NotBeNull();
    }

    [Fact]
    public async Task Parameterless_action_takes_an_empty_object()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await PostAsync(shop.Client(), "/odata/Products/ArchiveDiscontinued", "{}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        json.RootElement.GetProperty("value").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task RestockAll_is_204()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await PostAsync(shop.Client(), "/odata/RestockAll", """{"quantity":2}""");

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        response.Headers.GetValues("OData-Version").Should().Equal("4.0");
        (await response.Content.ReadAsStringAsync(Ct)).Should().BeEmpty();

        // Tenant 1 sees the hammer and the saw; the drill, the lantern and the retired rake keep their stock.
        var levels = await StockAsync(shop);
        levels.Should().Equal(
            (1, "North", 7),
            (1, "South", 2),
            (2, "North", 5),
            (3, "North", 2),
            (4, "South", 8),
            (50, "South", 4));
    }

    [Fact]
    public async Task Argument_exception_of_the_generated_args_record_is_400_with_its_message()
    {
        // RestockArgs refuses a quantity that is not positive in its constructor; the sample's table is generated, so
        // the refusal is a bad argument and the client reads the record's own message.
        await using var shop = await ShopFactory.StartAsync();
        var before = await StockAsync(shop);

        var response = await PostAsync(shop.Client(), "/odata/RestockAll", """{"quantity":0}""");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Message(response)).Should().Be("Quantity must be positive. (Parameter 'Quantity')");
        (await StockAsync(shop)).Should().Equal(before);
    }

    [Fact]
    public async Task GET_to_an_action_is_405_with_Allow_POST()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().GetAsync("/odata/RestockAll", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
        response.Content.Headers.Allow.Should().Equal("POST");
        (await Message(response)).Should().Be("The action RestockAll answers POST only.");
    }

    [Fact]
    public async Task Query_option_on_an_action_is_400()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await PostAsync(shop.Client(), "/odata/Products(1)/Discontinue?$select=Name", """{"reason":"old"}""");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Message(response)).Should().Be("The query option '$select' is not supported on POST.");
        (await ProductAsync(shop, 1))!.Discontinued.Should().BeFalse();
    }

    [Fact]
    public async Task Body_member_order_does_not_matter()
    {
        await using var host = await TallyHostAsync();

        var given = await PostAsync(host.Client, "/odata/TallyAction", """{"status":"Retired","counts":[1,2],"window":{"From":1.5,"To":3},"note":"n"}""");
        var reversed = await PostAsync(host.Client, "/odata/TallyAction", """{"note":"n","window":{"To":3,"From":1.5},"counts":[1,2],"status":"Retired"}""");

        given.StatusCode.Should().Be(HttpStatusCode.OK);
        reversed.StatusCode.Should().Be(HttpStatusCode.OK);
        using var first = await Json(given);
        using var second = await Json(reversed);
        first.RootElement.GetProperty("@odata.context").GetString().Should().EndWith("/odata/$metadata#Edm.String");
        first.RootElement.GetProperty("value").GetString().Should().Be("Retired|1,2|1.5-3|n");
        second.RootElement.GetProperty("value").GetString().Should().Be("Retired|1,2|1.5-3|n");
    }

    [Fact]
    public async Task Body_parameters_arrive_converted()
    {
        await using var host = await TallyHostAsync();

        var response = await PostAsync(host.Client, "/odata/TallyAction", """{"status":"Retired","counts":[],"window":{"From":2,"To":null},"note":null}""");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        json.RootElement.GetProperty("value").GetString().Should().Be("Retired||2-open|none");
    }

    [Fact]
    public async Task Collection_of_records_with_nested_records_arrives_converted()
    {
        var span = SpanEntry();
        var route = new RecordEntry<Route>(
            [
                new RecordMember<Route>("Leg", typeof(Span), false, false, typeof(Span), r => r.Leg),
                new RecordMember<Route>("Detour", typeof(Span), true, false, typeof(Span), r => r.Detour),
                new RecordMember<Route>("Stops", typeof(Span), false, true, typeof(Span), r => r.Stops),
                new RecordMember<Route>("Marks", typeof(int), false, true, null, r => r.Marks),
            ],
            v => new Route(
                (Span)v["Leg"]!,
                v.TryGetValue("Detour", out var detour) ? (Span?)detour : null,
                [.. ((System.Collections.IEnumerable)v["Stops"]!).Cast<Span>()],
                [.. ((System.Collections.IEnumerable)v["Marks"]!).Cast<int>()]));
        await using var host = await ODataTestHost.StartAsync(
            model: m => m.Action<Measure, MeasureArgs, string>("Measure"),
            operations:
            [
                new OperationEntry<MeasureArgs>(
                    "Measure",
                    typeof(Measure),
                    null,
                    [new ParameterEntry("Routes", typeof(Route), false, true, typeof(Route))],
                    [span, route],
                    false,
                    v => new MeasureArgs([.. ((System.Collections.IEnumerable)v["Routes"]!).Cast<Route>()])),
            ],
            services: s => s.AddScoped<Measure>());

        var response = await PostAsync(
            host.Client,
            "/odata/Measure",
            """{"routes":[{"Leg":{"From":1},"Detour":{"From":2},"Stops":[{"From":3},{"From":4}],"Marks":[5,6]},{"Leg":{"From":7},"Detour":null,"Stops":[],"Marks":[]}]}""");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        json.RootElement.GetProperty("value").GetString().Should().Be("1|2|3,4|5,6;7|none||");
    }

    [Fact]
    public async Task Unknown_body_member_is_400()
    {
        await using var host = await TallyHostAsync();

        var response = await PostAsync(host.Client, "/odata/TallyAction", """{"status":"Active","counts":[1],"window":{"From":1},"other":1}""");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Message(response)).Should().Be("The parameter 'other' in the request payload is not a valid parameter for the operation 'TallyAction'.");
    }

    [Theory]

    // ODataLib's own refusals.
    [InlineData("""{"counts":[1],"window":{"From":1}}""", "One or more parameters of the operation 'TallyAction' are missing from the request payload. The missing parameters are: status.")]
    [InlineData("""{"status":null,"counts":[1],"window":{"From":1}}""", "A null value was found for the property named 'status', which has the expected type '%TProductStatus[Nullable=False]'. The expected type '%TProductStatus[Nullable=False]' does not allow null values.")]
    [InlineData("""{"status":"Active","counts":[1],"window":{"From":1,"Other":1}}""", "The property 'Other' does not exist on type '%TSpan'. Make sure to only use property names that are defined by the type or mark the type as open type.")]

    // OData JSON gives an enum member as a string.
    [InlineData("""{"status":1,"counts":[1],"window":{"From":1}}""", "Cannot read the value '1' as a quoted JSON string value.")]

    // The adapter's and the table's.
    [InlineData("""{"status":"Bogus","counts":[1],"window":{"From":1}}""", "The value 'Bogus' is not valid for parameter 'status' of type %TProductStatus.")]
    [InlineData("""{"status":"Active","counts":[1.5],"window":{"From":1}}""", "The value '1.5' is not valid for parameter 'counts' of type Edm.Int32.")]
    [InlineData("""{"status":"Active","counts":[1,null],"window":{"From":1}}""", "The parameter counts of TallyAction cannot contain null.")]
    [InlineData("""{"status":"Active","counts":[1],"window":{"To":1}}""", "The parameter From of TallyAction is required.")]
    public async Task Invalid_body_parameters_are_400(string body, string expected)
    {
        await using var host = await TallyHostAsync();

        var response = await PostAsync(host.Client, "/odata/TallyAction", body);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Message(response)).Should().Be(expected.Replace("%T", "LittleMonkeyGene.OData.Tests.Models.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Missing_body_is_400()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await PostAsync(shop.Client(), "/odata/Products(1)/Discontinue", null);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Message(response)).Should().Be("The action Discontinue takes its parameters in a JSON body.");
    }

    [Fact]
    public async Task Parameter_names_are_those_of_the_EDM()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await PostAsync(shop.Client(), "/odata/Products(1)/Discontinue", """{"Reason":"old"}""");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Message(response)).Should().Be("The parameter 'Reason' in the request payload is not a valid parameter for the operation 'Discontinue'.");
    }

    [Fact]
    public async Task Missing_parameter_is_400()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await PostAsync(shop.Client(), "/odata/Products(1)/Discontinue", "{}");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Message(response)).Should().Be(
            "One or more parameters of the operation 'Discontinue' are missing from the request payload. The missing parameters are: reason.");
    }

    [Fact]
    public async Task Wrong_content_type_is_415()
    {
        await using var shop = await ShopFactory.StartAsync();
        using var client = shop.Client();

        var response = await client.PostAsync(
            "/odata/Products(1)/Discontinue",
            new StringContent("""{"reason":"old"}""", Encoding.UTF8, "text/plain"),
            Ct);

        response.StatusCode.Should().Be(HttpStatusCode.UnsupportedMediaType);
        (await Message(response)).Should().Be("The body must be OData JSON (application/json).");
        (await ProductAsync(shop, 1))!.Discontinued.Should().BeFalse();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Body_over_the_limit_is_413(bool withLength)
    {
        await using var host = await TallyHostAsync(o => o.MaxBodySize = 64);
        var body = $$"""{"status":"Active","counts":[1],"window":{"From":1},"note":"{{new string('x', 100)}}"}""";
        HttpContent content = withLength
            ? new StringContent(body, Encoding.UTF8, "application/json")
            : new StreamContent(new UnknownLengthStream(Encoding.UTF8.GetBytes(body)));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        var response = await host.Client.PostAsync("/odata/TallyAction", content, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
    }

    [Fact]
    public async Task If_match_current_is_200_with_the_new_etag()
    {
        await using var host = await AccountHostAsync();
        var before = await ETagOfAsync(host, "/odata/Accounts(1)");

        var response = await PostAsync(host.Client, "/odata/Accounts(1)/RenameAccount", """{"name":"Renamed"}""", before);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var etag = response.Headers.ETag!.ToString();
        etag.Should().NotBe(before);
        etag.Should().Be(await ETagOfAsync(host, "/odata/Accounts(1)"));
        using var json = await Json(response);
        json.RootElement.GetProperty("Name").GetString().Should().Be("Renamed");
        json.RootElement.GetProperty("@odata.etag").GetString().Should().Be(etag);
    }

    [Fact]
    public async Task If_match_stale_is_412()
    {
        await using var host = await AccountHostAsync();
        var stale = await ETagOfAsync(host, "/odata/Accounts(1)");
        (await PostAsync(host.Client, "/odata/Accounts(1)/RenameAccount", """{"name":"Once"}""")).StatusCode.Should().Be(HttpStatusCode.OK);

        var response = await PostAsync(host.Client, "/odata/Accounts(1)/RenameAccount", """{"name":"Twice"}""", stale);
        var patch = await PatchAsync(host.Client, "/odata/Accounts(1)", """{"Name":"Twice"}""", stale);

        response.StatusCode.Should().Be(HttpStatusCode.PreconditionFailed);
        patch.StatusCode.Should().Be(HttpStatusCode.PreconditionFailed);
        (await Message(response)).Should().Be("The entity was changed by someone else since it was read.").And.Be(await Message(patch));
        (await host.InScopeAsync(db => db.Accounts.SingleAsync(a => a.Id == 1, Ct))).Name.Should().Be("Once");
    }

    [Theory]
    [InlineData(2)]
    [InlineData(99)]
    public async Task If_match_star_on_a_hidden_target_is_412(int id)
    {
        await using var host = await AccountHostAsync();
        var path = $"/odata/Accounts({id})/RenameAccount";

        var star = await PostAsync(host.Client, path, """{"name":"Seen"}""", "*");
        var none = await PostAsync(host.Client, path, """{"name":"Seen"}""");
        var patch = await PatchAsync(host.Client, $"/odata/Accounts({id})", """{"Name":"Seen"}""", "*");

        star.StatusCode.Should().Be(HttpStatusCode.PreconditionFailed);
        patch.StatusCode.Should().Be(HttpStatusCode.PreconditionFailed);
        (await Message(star)).Should().Be($"There is no Accounts with key {id}.").And.Be(await Message(patch));
        none.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await host.InScopeAsync(db => db.Accounts.CountAsync(a => a.Name == "Seen", Ct))).Should().Be(0);
    }

    [Fact]
    public async Task Action_without_a_result_on_an_entity_sends_its_new_etag()
    {
        await using var host = await AccountHostAsync();
        var before = await ETagOfAsync(host, "/odata/Accounts(1)");

        var response = await PostAsync(host.Client, "/odata/Accounts(1)/TouchAccount", null, before);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        response.Headers.ETag!.ToString().Should().Be(await ETagOfAsync(host, "/odata/Accounts(1)")).And.NotBe(before);
    }

    [Theory]
    [InlineData("If-Match", "*")]
    [InlineData("If-None-Match", "*")]
    public async Task Precondition_on_an_action_not_bound_to_an_entity_is_400(string header, string value)
    {
        await using var shop = await ShopFactory.StartAsync();
        using var client = shop.Client();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/odata/RestockAll")
        {
            Content = new StringContent("""{"quantity":2}""", Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation(header, value).Should().BeTrue();

        var response = await client.SendAsync(request, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Message(response)).Should().Be("The action RestockAll is not bound to one entity, so If-Match and If-None-Match do not apply.");
        (await StockAsync(shop))[0].Should().Be((1, "North", 5));
    }

    [Fact]
    public async Task Action_failure_rolls_back()
    {
        await using var host = await ODataTestHost.StartAsync(
            model: m => m.Action<RestockProducts, RestockArgs, NoResult>("RestockProducts"),
            products: p => p.Validate<SawStockRefused>(),
            operations:
            [
                new OperationEntry<RestockArgs>(
                    "RestockProducts",
                    typeof(RestockProducts),
                    null,
                    [new ParameterEntry("Quantity", typeof(int), false, false, null)],
                    [],
                    false,
                    v => new RestockArgs((int)v["Quantity"]!)),
            ],
            services: s => s.AddScoped<RestockProducts>().AddScoped<SawStockRefused>());
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<ShopContext>();
            var tools = new Category { Id = 1, Name = "Tools" };
            context.Products.AddRange(
                new Product { Id = 1, Name = "Hammer", Price = 10, Stock = 5, Category = tools },
                new Product { Id = 2, Name = "Saw", Price = 20, Stock = 3, Category = tools });
            await context.SaveChangesAsync(Ct);
        }

        var response = await PostAsync(host.Client, "/odata/RestockProducts", """{"quantity":2}""");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Message(response)).Should().Be("The saw cannot be restocked.");
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<ShopContext>();
            var stock = await context.Products.OrderBy(p => p.Id).Select(p => p.Stock).ToListAsync(Ct);
            stock.Should().Equal(5, 3);
        }
    }

    [Fact]
    public async Task Anonymous_caller_is_refused_by_the_operation_authorizer()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await PostAsync(shop.Client(user: null), "/odata/Products(1)/Discontinue", """{"reason":"old"}""");

        // The sample has a challenge scheme, so a denial of an anonymous caller asks it to sign in.
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await ProductAsync(shop, 1))!.Discontinued.Should().BeFalse();
    }

    /// <summary>
    /// Starts the ledger with the bound actions RenameAccount and TouchAccount.
    /// </summary>
    /// <param name="seed">Adds rows after the ledger's own.</param>
    /// <returns>The started host.</returns>
    internal static Task<LedgerHost> AccountHostAsync(
        Action<LedgerContext>? seed = null,
        Action<IServiceCollection>? services = null,
        Action<EntityBuilder<Branch>>? branch = null)
        => LedgerHost.StartAsync(
            seed: seed,
            branch: branch,
            model: m => m
                .BoundAction<RenameAccount, Account, RenameArgs, Account>("RenameAccount")
                .BoundAction<TouchAccount, Account, NoArgs, NoResult>("TouchAccount"),
            services: s =>
            {
                s.AddScoped<RenameAccount>()
                    .AddScoped<TouchAccount>()
                    .AddSingleton(new OperationTable<LedgerContext>(
                        () =>
                        [
                            new OperationEntry<RenameArgs>(
                                "RenameAccount",
                                typeof(RenameAccount),
                                typeof(Account),
                                [new ParameterEntry("Name", typeof(string), false, false, null)],
                                [],
                                true,
                                v => new RenameArgs((string)v["Name"]!)),
                            new OperationEntry<NoArgs>("TouchAccount", typeof(TouchAccount), typeof(Account), [], [], false, _ => NoArgs.Value),
                        ]));
                services?.Invoke(s);
            });

    private static async Task<HttpResponseMessage> PatchAsync(HttpClient client, string path, string body, string ifMatch)
    {
        using var request = new HttpRequestMessage(HttpMethod.Patch, path)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation("If-Match", ifMatch).Should().BeTrue();
        return await client.SendAsync(request, Ct);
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

    private static RecordEntry<Span> SpanEntry()
        => new(
            [
                new RecordMember<Span>("From", typeof(double), false, false, null, w => w.From),
                new RecordMember<Span>("To", typeof(double), true, false, null, w => w.To),
            ],
            v => new Span((double)v["From"]!, v.TryGetValue("To", out var to) ? (double?)to : null));

    private static Task<ODataTestHost> TallyHostAsync(Action<ODataOptions>? configure = null)
    {
        var span = SpanEntry();
        return ODataTestHost.StartAsync(
            model: m => m.Action<TallyAction, TallyArgs, string>("TallyAction"),
            operations:
            [
                new OperationEntry<TallyArgs>(
                    "TallyAction",
                    typeof(TallyAction),
                    null,
                    [
                        new ParameterEntry("Status", typeof(ProductStatus), false, false, null),
                        new ParameterEntry("Counts", typeof(int), false, true, null),
                        new ParameterEntry("Window", typeof(Span), false, false, typeof(Span)),
                        new ParameterEntry("Note", typeof(string), true, false, null),
                    ],
                    [span],
                    false,
                    v => new TallyArgs(
                        (ProductStatus)v["Status"]!,
                        [.. ((System.Collections.IEnumerable)v["Counts"]!).Cast<int>()],
                        (Span)v["Window"]!,
                        v.TryGetValue("Note", out var note) ? (string?)note : null)),
            ],
            configure: configure,
            services: s => s.AddScoped<TallyAction>());
    }

    private static async Task<string> ETagOfAsync(LedgerHost host, string path)
    {
        var response = await host.Client.GetAsync(path, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return response.Headers.ETag!.ToString();
    }

    private static async Task<Sample.Product?> ProductAsync(ShopFactory shop, int id)
    {
        await using var scope = shop.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<Sample.ShopContext>();
        return await context.Products.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, Ct);
    }

    private static async Task<List<(int ProductId, string Warehouse, int Quantity)>> StockAsync(ShopFactory shop)
    {
        await using var scope = shop.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<Sample.ShopContext>();
        var levels = await context.StockLevels.AsNoTracking().ToListAsync(Ct);
        return [.. levels.OrderBy(s => s.ProductId).ThenBy(s => s.Warehouse, StringComparer.Ordinal).Select(s => (s.ProductId, s.Warehouse, s.Quantity))];
    }

    private static async Task<string?> Message(HttpResponseMessage response)
    {
        using var json = await Json(response);
        return json.RootElement.GetProperty("error").GetProperty("message").GetString();
    }

    private static async Task<JsonDocument> Json(HttpResponseMessage response)
        => await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);

    /// <summary>
    /// A body whose length the client does not know, so that it is sent chunked, without <c>Content-Length</c>.
    /// </summary>
    private sealed class UnknownLengthStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }
}
