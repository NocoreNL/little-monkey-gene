using System.Text.Json;
using LittleMonkeyGene.Samples.Shop;
using LittleMonkeyGene.Testing.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SavingsAccount = LittleMonkeyGene.GraphQL.Tests.Models.SavingsAccount;

namespace LittleMonkeyGene.GraphQL.Tests.Http;

public sealed class DeleteTests
{
    private const string Conflict =
        "The change conflicts with data the database holds, such as a duplicate key or a row that still refers to this one.";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Delete_returns_the_key_and_removes_the_row()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await host.QueryAsync("mutation { deleteMemo(input: { id: 1 }) { id } }");

        response.ErrorList.Should().BeEmpty();
        response.Data.GetProperty("deleteMemo").GetProperty("id").GetInt32().Should().Be(1);
        (await host.InScopeAsync(c => c.Memos.AnyAsync(m => m.Id == 1, Ct))).Should().BeFalse();
    }

    [Fact]
    public async Task Delete_with_current_token()
    {
        await using var host = await LedgerHost.StartAsync();
        var token = await AccountTokenAsync(host, 1);

        var response = await host.QueryAsync(
            "mutation($t: String) { deleteAccount(input: { id: 1, concurrencyToken: $t }) { id } }",
            new { t = token });

        response.ErrorList.Should().BeEmpty();
        response.Data.GetProperty("deleteAccount").GetProperty("id").GetInt32().Should().Be(1);
        (await AccountExistsAsync(host, 1)).Should().BeFalse();
    }

    [Fact]
    public async Task Delete_with_stale_token_is_precondition_failed()
    {
        await using var host = await LedgerHost.StartAsync();
        var stale = await StaleAccountTokenAsync(host);

        var response = await host.QueryAsync(
            "mutation($t: String) { deleteAccount(input: { id: 1, concurrencyToken: $t }) { id } }",
            new { t = stale });

        response.ErrorCodes.Should().Equal("PRECONDITION_FAILED");
        response.Data.GetProperty("deleteAccount").ValueKind.Should().Be(JsonValueKind.Null);
        (await AccountExistsAsync(host, 1)).Should().BeTrue();
    }

    [Fact]
    public async Task Missing_key_is_not_found()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await host.QueryAsync("mutation { deleteMemo(input: { id: 99 }) { id } }");

        response.ErrorCodes.Should().Equal("NOT_FOUND");
        response.ErrorList[0].GetProperty("message").GetString().Should().Be("There is no Memos with key 99.");
        response.Data.GetProperty("deleteMemo").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Hidden_row_with_a_token_is_not_found_like_a_missing_key()
    {
        await using var host = await LedgerHost.StartAsync();
        var stale = await StaleAccountTokenAsync(host);
        const string Delete = "mutation($id: Int!, $t: String) { deleteAccount(input: { id: $id, concurrencyToken: $t }) { id } }";

        var hidden = await host.QueryAsync(Delete, new { id = 2, t = stale });
        var missing = await host.QueryAsync(Delete, new { id = 99, t = stale });

        hidden.ErrorCodes.Should().Equal("NOT_FOUND");
        missing.ErrorCodes.Should().Equal("NOT_FOUND");
        var hiddenMessage = hidden.ErrorList[0].GetProperty("message").GetString()!;
        var missingMessage = missing.ErrorList[0].GetProperty("message").GetString()!;
        hiddenMessage.Should().Be("There is no Accounts with key 2.");
        hiddenMessage.Replace("key 2", "key 99", StringComparison.Ordinal).Should().Be(missingMessage);
        (await host.InScopeAsync(c => c.Accounts.AnyAsync(a => a.Id == 2, Ct))).Should().BeTrue();
    }

    [Fact]
    public async Task Composite_key_deletes_the_right_row()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await host.QueryAsync("mutation { deleteLineItem(input: { orderNo: 1, lineNo: 2 }) { orderNo lineNo } }");

        response.ErrorList.Should().BeEmpty();
        var payload = response.Data.GetProperty("deleteLineItem");
        payload.GetProperty("orderNo").GetInt32().Should().Be(1);
        payload.GetProperty("lineNo").GetInt32().Should().Be(2);
        (await host.InScopeAsync(c => c.LineItems.Select(l => l.Text).ToListAsync(Ct))).Should().Equal("2-1");
    }

    [Fact]
    public async Task Malformed_token_is_invalid_argument()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await host.QueryAsync("""mutation { deleteAccount(input: { id: 1, concurrencyToken: "not a token" }) { id } }""");

        response.ErrorCodes.Should().Equal("INVALID_ARGUMENT");
        response.ErrorList[0].GetProperty("message").GetString().Should().Be("The concurrencyToken is not a token this service issued.");
        host.Commands.Should().BeEmpty("nothing reached the database");
        (await AccountExistsAsync(host, 1)).Should().BeTrue();
    }

    [Fact]
    public async Task Types_without_concurrency_take_no_token()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await host.QueryAsync("""mutation { deleteMemo(input: { id: 1, concurrencyToken: "x" }) { id } }""");

        response.ErrorList.Should().NotBeEmpty();
        response.ErrorList[0].GetProperty("message").GetString().Should().Contain("concurrencyToken");
        response.Data.ValueKind.Should().Be(JsonValueKind.Undefined, "a validation error runs nothing");
        (await host.InScopeAsync(c => c.Memos.AnyAsync(m => m.Id == 1, Ct))).Should().BeTrue();
    }

    [Fact]
    public async Task Delete_refused_by_a_foreign_key_is_conflict()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await host.QueryAsync("mutation { deleteBranch(input: { id: 1 }) { id } }");

        response.ErrorCodes.Should().Equal("CONFLICT");
        response.ErrorList[0].GetProperty("message").GetString().Should().Be(Conflict);
        response.Data.GetProperty("deleteBranch").ValueKind.Should().Be(JsonValueKind.Null);
        (await host.InScopeAsync(c => c.Branches.AnyAsync(b => b.Id == 1, Ct))).Should().BeTrue();
    }

    [Fact]
    public async Task Derived_row_is_refused()
    {
        await using var host = await LedgerHost.StartAsync();

        // Seeded here rather than with the ledger, so that it does not show in the other tests' account lists.
        await host.InScopeAsync(async c =>
        {
            c.SavingsAccounts.Add(new SavingsAccount { Id = 3, Name = "Savings", Version = Guid.NewGuid(), Rate = 2 });
            return await c.SaveChangesAsync(Ct);
        });

        var response = await host.QueryAsync("mutation { deleteAccount(input: { id: 3 }) { id } }");

        response.ErrorCodes.Should().Equal("INVALID");
        response.ErrorList[0].GetProperty("message").GetString()
            .Should().Be("The entity with key 3 is a SavingsAccount; change it through the set of SavingsAccounts.");
        (await AccountExistsAsync(host, 3)).Should().BeTrue();
    }

    [Fact]
    public async Task Delete_of_another_tenants_product_is_not_found()
    {
        await using var host = await GraphQLTestHost.StartAsync();

        // The drill is tenant 2's.
        var response = await host.Client(tenant: "1").QueryAsync("mutation { deleteProduct(input: { id: 3 }) { id } }", cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("NOT_FOUND");
        response.ErrorList[0].GetProperty("message").GetString().Should().Be("There is no Products with key 3.");
        response.Data.GetProperty("deleteProduct").ValueKind.Should().Be(JsonValueKind.Null);
        (await ProductExistsAsync(host, 3)).Should().BeTrue();
    }

    [Fact]
    public async Task Denied_delete_is_not_authorized()
    {
        await using var host = await GraphQLTestHost.StartAsync(
            products: p => p.Authorize<DenyDelete>(),
            services: s => s.AddScoped<DenyDelete>());

        var response = await host.Client(tenant: "1").QueryAsync("mutation { deleteProduct(input: { id: 1 }) { id } }", cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("AUTH_NOT_AUTHORIZED");
        response.Data.GetProperty("deleteProduct").ValueKind.Should().Be(JsonValueKind.Null);
        (await ProductExistsAsync(host, 1)).Should().BeTrue();
    }

    [Fact]
    public async Task Soft_delete_keeps_the_supplier()
    {
        await using var shop = await ShopFactory.StartAsync();
        var client = shop.Client();

        var response = await client.QueryAsync("""mutation { deleteSupplier(input: { code: "A/B" }) { code } }""", cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        response.Data.GetProperty("deleteSupplier").GetProperty("code").GetString().Should().Be("A/B");
        await using (var scope = shop.Services.CreateAsyncScope())
        {
            var supplier = await scope.ServiceProvider.GetRequiredService<ShopContext>().Suppliers.AsNoTracking()
                .SingleAsync(s => s.Code == "A/B", Ct);
            supplier.Archived.Should().BeTrue();
        }

        var read = await client.QueryAsync("""{ supplier(code: "A/B") { code } }""", cancellationToken: Ct);
        read.ErrorList.Should().BeEmpty();
        read.Data.GetProperty("supplier").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Soft_delete_flag_is_no_input()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().QueryAsync(
            """
            {
              update: __type(name: "UpdateSupplierInput") { inputFields { name } }
              create: __type(name: "CreateSupplierInput") { inputFields { name } }
            }
            """,
            cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        foreach (var input in new[] { "update", "create" })
        {
            var fields = response.Data.GetProperty(input).GetProperty("inputFields").EnumerateArray()
                .Select(f => f.GetProperty("name").GetString()).ToList();
            fields.Should().Contain("code").And.Contain("name").And.NotContain("archived");
        }
    }

    private static async Task<string> AccountTokenAsync(LedgerHost host, int id)
    {
        var response = await host.QueryAsync($"{{ account(id: {id}) {{ concurrencyToken }} }}");
        response.ErrorList.Should().BeEmpty();
        return response.Data.GetProperty("account").GetProperty("concurrencyToken").GetString()!;
    }

    /// <summary>
    /// Reads account 1's token, then gives the account a new version past the API, so that the token is stale.
    /// </summary>
    private static async Task<string> StaleAccountTokenAsync(LedgerHost host)
    {
        var token = await AccountTokenAsync(host, 1);
        await host.InScopeAsync(c => c.Accounts.Where(a => a.Id == 1)
            .ExecuteUpdateAsync(u => u.SetProperty(a => a.Version, Guid.NewGuid()), Ct));
        return token;
    }

    private static Task<bool> AccountExistsAsync(LedgerHost host, int id)
        => host.InScopeAsync(c => c.Accounts.AnyAsync(a => a.Id == id, Ct));

    private static async Task<bool> ProductExistsAsync(GraphQLTestHost host, int id)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ShopContext>().Products.IgnoreQueryFilters().AnyAsync(p => p.Id == id, Ct);
    }

    /// <summary>
    /// Denies every delete of a product, and nothing else.
    /// </summary>
    public sealed class DenyDelete : IAuthorize<Product>
    {
        public ValueTask<HookResult> Authorize(AuthorizeContext context)
            => context.Operation == Operation.Delete
                ? HookResult.Reject(ProblemKind.Forbidden, "Deletes are denied by the test.")
                : HookResult.Continue;
    }
}
