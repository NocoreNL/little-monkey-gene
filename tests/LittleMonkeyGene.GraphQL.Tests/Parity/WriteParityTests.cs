using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using LittleMonkeyGene.GraphQL.Tests.Http;
using LittleMonkeyGene.Samples.Shop;
using LittleMonkeyGene.Samples.Tenancy;
using LittleMonkeyGene.Testing.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.GraphQL.Tests.Parity;

/// <summary>
/// The same writes through OData, GraphQL and the in-process API of the sample's <c>Program</c>, each on a fresh
/// supplier of its own: one token encoding, the same rename, the same stale-token failure, the same soft delete, and
/// the same answer for a hidden and a missing key. Suppliers carry the shadow token <c>Version</c>, which
/// <see cref="SupplierVersionStamp"/> renews on every update; <see cref="SupplierArchive"/> deletes them softly and
/// <see cref="ArchivedSupplierFilter"/> hides the archived ones.
/// </summary>
public sealed class WriteParityTests
{
    private const string OData = "parity-odata";
    private const string GraphQL = "parity-graphql";
    private const string InProcess = "parity-inprocess";
    private const string Archived = "parity-archived";
    private const string Unknown = "parity-unknown";
    private const string OriginalName = "Parity Supplies";
    private const string StaleMessage = "The entity was changed by someone else since it was read.";

    private static readonly ClaimsPrincipal Alice = new(new ClaimsIdentity([new Claim(ClaimTypes.Name, "alice")], "test"));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task One_token_encoding_everywhere()
    {
        await using var shop = await StartAsync();

        var inProcess = await InProcessTokenAsync(shop, OData);
        var odata = await ODataTokenAsync(shop, OData);
        var graphQL = await GraphQLTokenAsync(shop, OData);

        inProcess.Should().NotBeNullOrEmpty();
        odata.Should().Be(inProcess);
        graphQL.Should().Be(inProcess);
    }

    [Fact]
    public async Task Rename_through_each_entry_point()
    {
        await using var shop = await StartAsync();
        var odataBefore = await ODataTokenAsync(shop, OData);
        var graphQLBefore = await GraphQLTokenAsync(shop, GraphQL);
        var inProcessBefore = await InProcessTokenAsync(shop, InProcess);

        // Padded, so that the supplier's update hook (it trims the name) has to run through each entry point.
        using var patched = await PatchAsync(shop, OData, """{"Name":"  Renamed Supplies  "}""", odataBefore);
        var updated = await shop.Client().QueryAsync(
            "mutation($t: String) { updateSupplier(input: { code: \"parity-graphql\", name: \"  Renamed Supplies  \", concurrencyToken: $t }) { supplier { concurrencyToken } } }",
            new { t = graphQLBefore },
            Ct);
        var result = await InProcessAsync(shop, api => api.UpdateAsync<Supplier>(
            InProcess, c => c.Set(s => s.Name, "  Renamed Supplies  "), ConcurrencyToken.Parse(inProcessBefore), Ct));

        patched.StatusCode.Should().Be(HttpStatusCode.NoContent, await patched.Content.ReadAsStringAsync(Ct));
        var odataAfter = Unquote(patched.Headers.ETag!.ToString());
        updated.ErrorList.Should().BeEmpty();
        var graphQLAfter = updated.Data.GetProperty("updateSupplier").GetProperty("supplier").GetProperty("concurrencyToken").GetString();
        result.IsSuccess.Should().BeTrue();
        var inProcessAfter = result.Value.Token!.ToString();

        odataAfter.Should().NotBe(odataBefore).And.Be(await InProcessTokenAsync(shop, OData));
        graphQLAfter.Should().NotBe(graphQLBefore).And.Be(await InProcessTokenAsync(shop, GraphQL));
        inProcessAfter.Should().NotBe(inProcessBefore).And.Be(await InProcessTokenAsync(shop, InProcess));

        var rows = await RowsAsync(shop);
        rows.Select(r => (r.Name, r.Archived)).Should().AllBeEquivalentTo(("Renamed Supplies", false));
    }

    [Fact]
    public async Task Stale_token_fails_alike()
    {
        await using var shop = await StartAsync();
        var odata = await StaleTokenAsync(shop, OData);
        var graphQL = await StaleTokenAsync(shop, GraphQL);
        var inProcess = await StaleTokenAsync(shop, InProcess);
        var versions = await VersionsAsync(shop);

        using var patched = await PatchAsync(shop, OData, """{"Name":"Stale Supplies"}""", odata);
        using var deleted = await DeleteAsync(shop, OData, odata);
        var updated = await shop.Client().QueryAsync(
            "mutation($t: String) { updateSupplier(input: { code: \"parity-graphql\", name: \"Stale Supplies\", concurrencyToken: $t }) { code } }",
            new { t = graphQL },
            Ct);
        var deletedGraphQL = await shop.Client().QueryAsync(
            "mutation($t: String) { deleteSupplier(input: { code: \"parity-graphql\", concurrencyToken: $t }) { code } }",
            new { t = graphQL },
            Ct);
        var result = await InProcessAsync(shop, api => api.UpdateAsync<Supplier>(
            InProcess, c => c.Set(s => s.Name, "Stale Supplies"), ConcurrencyToken.Parse(inProcess), Ct));
        var deletedInProcess = await InProcessAsync(shop, api => api.DeleteAsync<Supplier>(InProcess, ConcurrencyToken.Parse(inProcess), Ct));

        foreach (var response in new[] { patched, deleted })
        {
            response.StatusCode.Should().Be(HttpStatusCode.PreconditionFailed);
            (await ErrorMessageAsync(response)).Should().Be(StaleMessage);
        }

        foreach (var (response, field) in new[] { (updated, "updateSupplier"), (deletedGraphQL, "deleteSupplier") })
        {
            response.ErrorCodes.Should().Equal("PRECONDITION_FAILED");
            response.ErrorList[0].GetProperty("message").GetString().Should().Be(StaleMessage);
            response.Data.GetProperty(field).ValueKind.Should().Be(JsonValueKind.Null);
        }

        foreach (var problem in new[] { result.Problem, deletedInProcess.Problem })
        {
            problem.Should().NotBeNull();
            problem!.Kind.Should().Be(ProblemKind.PreconditionFailed);
            problem.Message.Should().Be(StaleMessage);
        }

        (await RowsAsync(shop)).Select(r => (r.Name, r.Archived)).Should().AllBeEquivalentTo((OriginalName, false));
        (await VersionsAsync(shop)).Should().Equal(versions);
    }

    [Fact]
    public async Task Soft_delete_alike()
    {
        await using var shop = await StartAsync();
        var odata = await ODataTokenAsync(shop, OData);
        var graphQL = await GraphQLTokenAsync(shop, GraphQL);
        var inProcess = await InProcessTokenAsync(shop, InProcess);

        using var deleted = await DeleteAsync(shop, OData, odata);
        var deletedGraphQL = await shop.Client().QueryAsync(
            "mutation($t: String) { deleteSupplier(input: { code: \"parity-graphql\", concurrencyToken: $t }) { code } }",
            new { t = graphQL },
            Ct);
        var result = await InProcessAsync(shop, api => api.DeleteAsync<Supplier>(InProcess, ConcurrencyToken.Parse(inProcess), Ct));

        deleted.StatusCode.Should().Be(HttpStatusCode.NoContent, await deleted.Content.ReadAsStringAsync(Ct));
        deletedGraphQL.ErrorList.Should().BeEmpty();
        deletedGraphQL.Data.GetProperty("deleteSupplier").GetProperty("code").GetString().Should().Be(GraphQL);
        result.IsSuccess.Should().BeTrue();

        (await RowsAsync(shop)).Select(r => (r.Name, r.Archived)).Should().AllBeEquivalentTo((OriginalName, true));
        foreach (var code in new[] { OData, GraphQL, InProcess })
        {
            using var read = await shop.Client().GetAsync(ODataUrl(code), Ct);
            read.StatusCode.Should().Be(HttpStatusCode.NotFound, code);

            var lookup = await shop.Client().QueryAsync("query($c: String!) { supplier(code: $c) { code } }", new { c = code }, Ct);
            lookup.ErrorList.Should().BeEmpty();
            lookup.Data.GetProperty("supplier").ValueKind.Should().Be(JsonValueKind.Null, code);

            var list = await InProcessAsync(shop, api => api.Query<Supplier>().Where(s => s.Code == code).ToListAsync(Ct));
            list.IsSuccess.Should().BeTrue();
            list.Value.Should().BeEmpty(code);
        }
    }

    [Fact]
    public async Task Hidden_and_missing_alike()
    {
        await using var shop = await StartAsync();

        foreach (var code in new[] { Archived, Unknown })
        {
            var expected = $"There is no Suppliers with key {code}.";

            using var patched = await PatchAsync(shop, code, """{"Name":"Found Supplies"}""", ifMatch: null);
            using var deleted = await DeleteAsync(shop, code, ifMatch: null);
            foreach (var response in new[] { patched, deleted })
            {
                response.StatusCode.Should().Be(HttpStatusCode.NotFound, code);
                (await ErrorMessageAsync(response)).Should().Be(expected);
            }

            var updated = await shop.Client().QueryAsync(
                "mutation($c: String!) { updateSupplier(input: { code: $c, name: \"Found Supplies\" }) { code } }", new { c = code }, Ct);
            var deletedGraphQL = await shop.Client().QueryAsync(
                "mutation($c: String!) { deleteSupplier(input: { code: $c }) { code } }", new { c = code }, Ct);
            foreach (var response in new[] { updated, deletedGraphQL })
            {
                response.ErrorCodes.Should().Equal(["NOT_FOUND"], code);
                response.ErrorList[0].GetProperty("message").GetString().Should().Be(expected);
            }

            var result = await InProcessAsync(shop, api => api.UpdateAsync<Supplier>(code, c => c.Set(s => s.Name, "Found Supplies"), cancellationToken: Ct));
            var deletedInProcess = await InProcessAsync(shop, api => api.DeleteAsync<Supplier>(code, cancellationToken: Ct));
            foreach (var problem in new[] { result.Problem, deletedInProcess.Problem })
            {
                problem.Should().NotBeNull();
                problem!.Kind.Should().Be(ProblemKind.NotFound);
                problem.Message.Should().Be(expected);
            }
        }

        // The archived supplier stays as it was.
        await using var scope = shop.Services.CreateAsyncScope();
        var archived = await scope.ServiceProvider.GetRequiredService<ShopContext>().Suppliers.AsNoTracking().SingleAsync(s => s.Code == Archived, Ct);
        archived.Name.Should().Be(OriginalName);
        archived.Archived.Should().BeTrue();
    }

    /// <summary>
    /// Starts the sample with one fresh supplier per entry point and an archived one, each with a version of its own.
    /// </summary>
    private static async Task<ShopFactory> StartAsync()
    {
        var shop = await ShopFactory.StartAsync();
        await using var scope = shop.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<ShopContext>();
        foreach (var code in new[] { OData, GraphQL, InProcess, Archived })
        {
            var supplier = new Supplier { Code = code, Name = OriginalName, TenantId = 1 };
            if (code == Archived)
            {
                supplier.Archive();
            }

            context.Suppliers.Add(supplier);
            context.Entry(supplier).Property(SupplierVersionStamp.VersionProperty).CurrentValue = Guid.NewGuid();
        }

        await context.SaveChangesAsync(Ct);
        return shop;
    }

    private static string ODataUrl(string code) => $"/odata/Suppliers('{code}')";

    private static string Unquote(string etag)
    {
        etag.Should().StartWith("W/\"").And.EndWith("\"");
        return etag[3..^1];
    }

    private static async Task<string> ODataTokenAsync(ShopFactory shop, string code)
    {
        using var response = await shop.Client().GetAsync(ODataUrl(code), Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return Unquote(response.Headers.ETag!.ToString());
    }

    private static async Task<string> GraphQLTokenAsync(ShopFactory shop, string code)
    {
        var response = await shop.Client().QueryAsync("query($c: String!) { supplier(code: $c) { concurrencyToken } }", new { c = code }, Ct);
        response.ErrorList.Should().BeEmpty();
        return response.Data.GetProperty("supplier").GetProperty("concurrencyToken").GetString()!;
    }

    private static async Task<string> InProcessTokenAsync(ShopFactory shop, string code)
    {
        var result = await InProcessAsync(shop, api => api.Query<Supplier>().Where(s => s.Code == code).WithConcurrencyTokens().FirstOrDefaultAsync(Ct));
        result.IsSuccess.Should().BeTrue();
        return result.Value!.Token!.ToString();
    }

    /// <summary>
    /// Reads a supplier's token, then gives the supplier a new version past the API, so that the token is stale.
    /// </summary>
    private static async Task<string> StaleTokenAsync(ShopFactory shop, string code)
    {
        var token = await InProcessTokenAsync(shop, code);
        await using var scope = shop.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ShopContext>().Suppliers.Where(s => s.Code == code)
            .ExecuteUpdateAsync(u => u.SetProperty(s => EF.Property<Guid>(s, SupplierVersionStamp.VersionProperty), Guid.NewGuid()), Ct);
        return token;
    }

    private static async Task<IReadOnlyList<Supplier>> RowsAsync(ShopFactory shop)
    {
        await using var scope = shop.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ShopContext>().Suppliers.AsNoTracking()
            .Where(s => s.Code == OData || s.Code == GraphQL || s.Code == InProcess).OrderBy(s => s.Code).ToListAsync(Ct);
    }

    private static async Task<IReadOnlyList<Guid>> VersionsAsync(ShopFactory shop)
    {
        await using var scope = shop.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ShopContext>().Suppliers.AsNoTracking()
            .Where(s => s.Code == OData || s.Code == GraphQL || s.Code == InProcess).OrderBy(s => s.Code)
            .Select(s => EF.Property<Guid>(s, SupplierVersionStamp.VersionProperty)).ToListAsync(Ct);
    }

    private static Task<HttpResponseMessage> PatchAsync(ShopFactory shop, string code, string body, string? ifMatch)
        => SendAsync(shop, HttpMethod.Patch, code, new StringContent(body, Encoding.UTF8, "application/json"), ifMatch);

    private static Task<HttpResponseMessage> DeleteAsync(ShopFactory shop, string code, string? ifMatch)
        => SendAsync(shop, HttpMethod.Delete, code, null, ifMatch);

    private static async Task<HttpResponseMessage> SendAsync(ShopFactory shop, HttpMethod method, string code, HttpContent? content, string? ifMatch)
    {
        using var request = new HttpRequestMessage(method, ODataUrl(code)) { Content = content };
        if (ifMatch is not null)
        {
            request.Headers.IfMatch.Add(new EntityTagHeaderValue($"\"{ifMatch}\"", isWeak: true));
        }

        return await shop.Client().SendAsync(request, Ct);
    }

    private static async Task<string?> ErrorMessageAsync(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return json.RootElement.GetProperty("error").GetProperty("message").GetString();
    }

    private static async Task<TResult> InProcessAsync<TResult>(ShopFactory shop, Func<ApiCaller<ShopContext>, Task<TResult>> call)
    {
        await using var scope = shop.Services.CreateAsyncScope();
        return await call(scope.ServiceProvider.GetRequiredService<IApi<ShopContext>>().For(Alice).For(new Tenant(1)));
    }
}
