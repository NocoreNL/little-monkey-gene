using System.Text.Json;
using LittleMonkeyGene.Samples.Shop;
using LittleMonkeyGene.Testing.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Account = LittleMonkeyGene.GraphQL.Tests.Models.Account;

namespace LittleMonkeyGene.GraphQL.Tests.Http;

public sealed class UpdateTests
{
    private const string UpdateWithInput = "mutation($input: UpdateAccountInput!) { updateAccount(input: $input) { id } }";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Update_changes_the_given_fields_only()
    {
        await using var host = await LedgerHost.StartAsync();
        var before = await AccountTokenAsync(host, 1);

        var response = await host.QueryAsync("mutation { updateAccount(input: { id: 1, balance: 20 }) { id account { balance name concurrencyToken } } }");

        response.ErrorList.Should().BeEmpty();
        var payload = response.Data.GetProperty("updateAccount");
        payload.GetProperty("id").GetInt32().Should().Be(1);
        var account = payload.GetProperty("account");
        account.GetProperty("balance").GetInt32().Should().Be(20);
        account.GetProperty("name").GetString().Should().Be("First");
        account.GetProperty("concurrencyToken").GetString().Should().NotBe(before, "the stamp hook gave the account a new version");
        var stored = await FindAccountAsync(host, 1);
        stored.Balance.Should().Be(20);
        stored.Note.Should().Be("n");
    }

    [Fact]
    public async Task Token_from_the_payload_is_accepted_by_the_next_update()
    {
        await using var host = await LedgerHost.StartAsync();
        const string Update = "mutation($t: String, $b: Int) { updateAccount(input: { id: 1, balance: $b, concurrencyToken: $t }) { account { concurrencyToken } } }";
        var first = await host.QueryAsync(Update, new { t = await AccountTokenAsync(host, 1), b = 30 });
        first.ErrorList.Should().BeEmpty();
        var token = first.Data.GetProperty("updateAccount").GetProperty("account").GetProperty("concurrencyToken").GetString();

        var second = await host.QueryAsync(Update, new { t = token, b = 31 });

        second.ErrorList.Should().BeEmpty();
        (await FindAccountAsync(host, 1)).Balance.Should().Be(31);
    }

    [Fact]
    public async Task Token_from_a_list_is_accepted()
    {
        await using var host = await LedgerHost.StartAsync();
        var list = await host.QueryAsync("{ accounts { nodes { id concurrencyToken } } }");
        list.ErrorList.Should().BeEmpty();
        var token = list.Data.GetProperty("accounts").GetProperty("nodes").EnumerateArray()
            .Single(n => n.GetProperty("id").GetInt32() == 1).GetProperty("concurrencyToken").GetString();

        var response = await host.QueryAsync(
            "mutation($t: String) { updateAccount(input: { id: 1, balance: 40, concurrencyToken: $t }) { id } }",
            new { t = token });

        response.ErrorList.Should().BeEmpty();
        (await FindAccountAsync(host, 1)).Balance.Should().Be(40);
    }

    [Fact]
    public async Task Stale_token_is_precondition_failed()
    {
        await using var host = await LedgerHost.StartAsync();
        var stale = await StaleAccountTokenAsync(host);

        var response = await host.QueryAsync(
            "mutation($t: String) { updateAccount(input: { id: 1, balance: 50, concurrencyToken: $t }) { id } }",
            new { t = stale });

        response.ErrorCodes.Should().Equal("PRECONDITION_FAILED");
        response.Data.GetProperty("updateAccount").ValueKind.Should().Be(JsonValueKind.Null);
        (await FindAccountAsync(host, 1)).Balance.Should().Be(10);
    }

    [Fact]
    public async Task Shadow_token_update()
    {
        await using var host = await LedgerHost.StartAsync();
        var read = await host.QueryAsync("{ posting(id: 1) { concurrencyToken } }");
        var token = read.Data.GetProperty("posting").GetProperty("concurrencyToken").GetString();
        const string Update = "mutation($t: String) { updatePosting(input: { id: 1, amount: 9, concurrencyToken: $t }) { id } }";

        var first = await host.QueryAsync(Update, new { t = token });
        var second = await host.QueryAsync(Update, new { t = token });

        first.ErrorList.Should().BeEmpty();
        second.ErrorCodes.Should().Equal("PRECONDITION_FAILED");
        (await host.InScopeAsync(c => c.Postings.Where(p => p.Id == 1).Select(p => p.Amount).SingleAsync(Ct))).Should().Be(9);
    }

    [Fact]
    public async Task Absent_and_null_through_variables()
    {
        await using var host = await LedgerHost.StartAsync();

        var absent = await host.QueryAsync(UpdateWithInput, new { input = new { id = 1, balance = 3 } });
        absent.ErrorList.Should().BeEmpty();
        (await FindAccountAsync(host, 1)).Note.Should().Be("n", "a field left out is not changed");

        var cleared = await host.QueryAsync(UpdateWithInput, new { input = new { id = 1, note = (string?)null } });
        cleared.ErrorList.Should().BeEmpty();
        (await FindAccountAsync(host, 1)).Note.Should().BeNull("null clears the field");

        var refused = await host.QueryAsync(UpdateWithInput, new { input = new { id = 1, name = (string?)null } });
        refused.ErrorCodes.Should().Equal("INVALID_ARGUMENT");
        refused.ErrorList[0].GetProperty("message").GetString().Should().Be("The property 'name' of Account cannot be null.");
        (await FindAccountAsync(host, 1)).Name.Should().Be("First");
    }

    [Fact]
    public async Task Absent_and_null_in_literals()
    {
        await using var host = await LedgerHost.StartAsync();

        var absent = await host.QueryAsync("mutation { updateAccount(input: { id: 1, balance: 3 }) { id } }");
        absent.ErrorList.Should().BeEmpty();
        (await FindAccountAsync(host, 1)).Note.Should().Be("n", "a field left out is not changed");

        var cleared = await host.QueryAsync("mutation { updateAccount(input: { id: 1, note: null }) { id } }");
        cleared.ErrorList.Should().BeEmpty();
        (await FindAccountAsync(host, 1)).Note.Should().BeNull("null clears the field");

        var refused = await host.QueryAsync("mutation { updateAccount(input: { id: 1, name: null }) { id } }");
        refused.ErrorCodes.Should().Equal("INVALID_ARGUMENT");
        refused.ErrorList[0].GetProperty("message").GetString().Should().Be("The property 'name' of Account cannot be null.");
        (await FindAccountAsync(host, 1)).Name.Should().Be("First");
    }

    [Fact]
    public async Task Unprovided_variable_in_an_inline_object_is_absent()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await host.QueryAsync("mutation($note: String) { updateAccount(input: { id: 1, note: $note }) { id } }", new { });

        response.ErrorList.Should().BeEmpty();
        (await FindAccountAsync(host, 1)).Note.Should().Be("n");
    }

    [Fact]
    public async Task Key_only_input_touches_the_row()
    {
        await using var host = await LedgerHost.StartAsync();
        var before = await AccountTokenAsync(host, 1);

        var response = await host.QueryAsync("mutation { updateAccount(input: { id: 1 }) { account { concurrencyToken } } }");

        response.ErrorList.Should().BeEmpty();
        response.Data.GetProperty("updateAccount").GetProperty("account").GetProperty("concurrencyToken").GetString().Should().NotBe(before);
        var stored = await FindAccountAsync(host, 1);
        (stored.Name, stored.Note, stored.Balance).Should().Be(("First", "n", 10));
    }

    [Fact]
    public async Task Token_property_is_not_an_input_field()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await host.QueryAsync(
            """mutation { updateAccount(input: { id: 1, version: "22222222-2222-2222-2222-222222222222" }) { id } }""");

        response.ErrorList.Should().NotBeEmpty();
        response.ErrorList[0].GetProperty("message").GetString().Should().Contain("version");
        response.Data.ValueKind.Should().Be(JsonValueKind.Undefined, "a validation error runs nothing");
        (await FindAccountAsync(host, 1)).Version.Should().Be(Models.LedgerSeed.FirstVersion);
    }

    [Fact]
    public async Task Update_of_a_hidden_row_is_not_found()
    {
        await using var host = await LedgerHost.StartAsync();
        var stale = await StaleAccountTokenAsync(host);

        var response = await host.QueryAsync(
            "mutation($t: String) { updateAccount(input: { id: 2, balance: 1, concurrencyToken: $t }) { id } }",
            new { t = stale });

        response.ErrorCodes.Should().Equal("NOT_FOUND");
        response.ErrorList[0].GetProperty("message").GetString().Should().Be("There is no Accounts with key 2.");
        (await FindAccountAsync(host, 2)).Balance.Should().Be(0);
    }

    [Fact]
    public async Task Row_the_caller_no_longer_sees_is_null_in_the_payload()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await host.QueryAsync("""mutation { updateAccount(input: { id: 1, name: "Hidden" }) { id account { id } } }""");

        response.ErrorList.Should().BeEmpty();
        var payload = response.Data.GetProperty("updateAccount");
        payload.GetProperty("id").GetInt32().Should().Be(1);
        payload.GetProperty("account").ValueKind.Should().Be(JsonValueKind.Null);
        (await FindAccountAsync(host, 1)).Name.Should().Be("Hidden");
    }

    [Fact]
    public async Task Second_mutation_with_the_stale_token_fails_alone()
    {
        await using var host = await LedgerHost.StartAsync();
        var token = await AccountTokenAsync(host, 1);

        var response = await host.QueryAsync(
            """
            mutation($t: String) {
              a: updateAccount(input: { id: 1, balance: 1, concurrencyToken: $t }) { id }
              b: updateAccount(input: { id: 1, balance: 2, concurrencyToken: $t }) { id }
            }
            """,
            new { t = token });

        response.Data.GetProperty("a").GetProperty("id").GetInt32().Should().Be(1);
        response.Data.GetProperty("b").ValueKind.Should().Be(JsonValueKind.Null);
        response.ErrorCodes.Should().Equal("PRECONDITION_FAILED");
        response.ErrorList[0].GetProperty("path").EnumerateArray().Select(p => p.GetString()).Should().Equal("b");
        (await FindAccountAsync(host, 1)).Balance.Should().Be(1);
    }

    [Fact]
    public async Task Composite_key_update()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await host.QueryAsync(
            """mutation { updateLineItem(input: { orderNo: 1, lineNo: 2, text: "new" }) { orderNo lineNo lineItem { text } } }""");

        response.ErrorList.Should().BeEmpty();
        var payload = response.Data.GetProperty("updateLineItem");
        payload.GetProperty("orderNo").GetInt32().Should().Be(1);
        payload.GetProperty("lineNo").GetInt32().Should().Be(2);
        payload.GetProperty("lineItem").GetProperty("text").GetString().Should().Be("new");
        (await host.InScopeAsync(c => c.LineItems.OrderBy(l => l.OrderNo).Select(l => l.Text).ToListAsync(Ct))).Should().Equal("new", "2-1");
    }

    [Fact]
    public async Task Generated_on_update_property_is_not_an_input_field()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await host.QueryAsync("""{ input: __type(name: "UpdateMemoInput") { inputFields { name } } memo: __type(name: "Memo") { fields { name } } }""");

        response.ErrorList.Should().BeEmpty();
        response.Data.GetProperty("memo").GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("name").GetString())
            .Should().Contain("touched", "the property is exposed for reading");
        response.Data.GetProperty("input").GetProperty("inputFields").EnumerateArray().Select(f => f.GetProperty("name").GetString())
            .Should().Equal("id", "text");
    }

    [Fact]
    public async Task Alternate_key_is_an_update_input_field_refused_as_part_of_the_key()
    {
        await using var host = await LedgerHost.StartAsync();

        var input = await host.QueryAsync("""{ __type(name: "UpdateMemoInput") { inputFields { name } } }""");
        var response = await host.QueryAsync("""mutation { updateMemo(input: { id: 1, text: "Other" }) { id } }""");

        // Only the primary key leaves the update input; the core refuses to change an alternate key.
        input.ErrorList.Should().BeEmpty();
        input.Data.GetProperty("__type").GetProperty("inputFields").EnumerateArray().Select(f => f.GetProperty("name").GetString())
            .Should().Contain("text");
        response.ErrorCodes.Should().Equal("INVALID");
        response.ErrorList[0].GetProperty("message").GetString().Should().Contain("it is part of the key");
    }

    [Fact]
    public async Task Database_default_and_update_only_generated_properties_are_insert_input_fields_only()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await host.QueryAsync("""{ create: __type(name: "CreateMemoInput") { inputFields { name } } update: __type(name: "UpdateMemoInput") { inputFields { name } } }""");

        response.ErrorList.Should().BeEmpty();
        response.Data.GetProperty("create").GetProperty("inputFields").EnumerateArray().Select(f => f.GetProperty("name").GetString())
            .Should().BeEquivalentTo("text", "touched", "priority");
        response.Data.GetProperty("update").GetProperty("inputFields").EnumerateArray().Select(f => f.GetProperty("name").GetString())
            .Should().Equal("id", "text");
    }

    [Fact]
    public async Task Insert_takes_a_database_default_value_or_leaves_it_to_the_database()
    {
        await using var host = await LedgerHost.StartAsync();

        var given = await host.QueryAsync("""mutation { createMemo(input: { text: "given", priority: 7 }) { memo { priority } } }""");
        var defaulted = await host.QueryAsync("""mutation { createMemo(input: { text: "defaulted" }) { memo { priority } } }""");

        given.ErrorList.Should().BeEmpty();
        defaulted.ErrorList.Should().BeEmpty();
        (await host.InScopeAsync(c => c.Memos.Where(m => m.Text == "given").Select(m => m.Priority).SingleAsync(Ct))).Should().Be(7);
        (await host.InScopeAsync(c => c.Memos.Where(m => m.Text == "defaulted").Select(m => m.Priority).SingleAsync(Ct))).Should().Be(3);
    }

    [Fact]
    public async Task Validation_hook_rejects_the_update()
    {
        await using var host = await GraphQLTestHost.StartAsync();

        var response = await host.Client(tenant: "1").QueryAsync("mutation { updateProduct(input: { id: 1, price: -1 }) { id } }", cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("INVALID");
        response.ErrorList[0].GetProperty("message").GetString().Should().Be("The price cannot be negative.");
        response.Data.GetProperty("updateProduct").ValueKind.Should().Be(JsonValueKind.Null);
        (await FindProductAsync(host, 1)).Price.Should().BeGreaterThanOrEqualTo(0);
    }

    [Fact]
    public async Task Update_cannot_change_the_tenant()
    {
        await using var host = await GraphQLTestHost.StartAsync();

        var product = await host.Client(tenant: "1").QueryAsync("mutation { updateProduct(input: { id: 1, tenantId: 0 }) { id } }", cancellationToken: Ct);
        var supplier = await host.Client(tenant: "1").QueryAsync("""mutation { updateSupplier(input: { code: "A/B", tenantId: 2 }) { code } }""", cancellationToken: Ct);

        product.ErrorCodes.Should().Equal("INVALID");
        product.ErrorList[0].GetProperty("message").GetString().Should().Be("The tenant of a product cannot be changed.");
        supplier.ErrorCodes.Should().Equal("INVALID");
        supplier.ErrorList[0].GetProperty("message").GetString().Should().Be("The tenant of a supplier cannot be changed.");
        (await FindProductAsync(host, 1)).TenantId.Should().Be(1);
        await using var scope = host.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<ShopContext>().Suppliers.AsNoTracking().SingleAsync(s => s.Code == "A/B", Ct)).TenantId.Should().Be(1);
    }

    [Fact]
    public async Task Update_of_another_tenants_product_is_not_found()
    {
        await using var host = await GraphQLTestHost.StartAsync();

        // The drill is tenant 2's.
        var response = await host.Client(tenant: "1").QueryAsync("mutation { updateProduct(input: { id: 3, price: 1 }) { id } }", cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("NOT_FOUND");
        response.ErrorList[0].GetProperty("message").GetString().Should().Be("There is no Products with key 3.");
        response.Data.GetProperty("updateProduct").ValueKind.Should().Be(JsonValueKind.Null);
        (await FindProductAsync(host, 3)).Price.Should().NotBe(1);
    }

    [Fact]
    public async Task Denied_update_is_not_authorized()
    {
        await using var host = await GraphQLTestHost.StartAsync(
            products: p => p.Authorize<DenyUpdate>(),
            services: s => s.AddScoped<DenyUpdate>());

        var response = await host.Client(tenant: "1").QueryAsync("mutation { updateProduct(input: { id: 1, price: 1234 }) { id } }", cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("AUTH_NOT_AUTHORIZED");
        response.Data.GetProperty("updateProduct").ValueKind.Should().Be(JsonValueKind.Null);
        (await FindProductAsync(host, 1)).Price.Should().NotBe(1234);
    }

    [Fact]
    public async Task Audit_entry_is_saved_with_the_update_and_rolled_back_with_it()
    {
        // The sample's ProductAudit stages its entry in an after-step; a later after-step that rejects rolls back the
        // update and the entry together.
        await using var committed = await GraphQLTestHost.StartAsync();
        await using var rejected = await GraphQLTestHost.StartAsync(
            products: p => p.AfterUpdate<RejectAfterUpdate>(order: 1),
            services: s => s.AddScoped<RejectAfterUpdate>());

        var saved = await committed.Client(tenant: "1").QueryAsync("mutation { updateProduct(input: { id: 1, price: 11 }) { id } }", cancellationToken: Ct);
        var refused = await rejected.Client(tenant: "1").QueryAsync("mutation { updateProduct(input: { id: 1, price: 11 }) { id } }", cancellationToken: Ct);

        saved.ErrorList.Should().BeEmpty();
        (await AuditAsync(committed)).Should().Equal("1 Price alice");
        refused.ErrorCodes.Should().Equal("CONFLICT");
        refused.ErrorList[0].GetProperty("message").GetString().Should().Be("Rejected after the audit by the test.");
        (await AuditAsync(rejected)).Should().BeEmpty();
        (await FindProductAsync(rejected, 1)).Price.Should().Be(10.0);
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

    private static Task<Account> FindAccountAsync(LedgerHost host, int id)
        => host.InScopeAsync(c => c.Accounts.AsNoTracking().SingleAsync(a => a.Id == id, Ct));

    private static async Task<Product> FindProductAsync(GraphQLTestHost host, int id)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ShopContext>().Products.IgnoreQueryFilters().AsNoTracking().SingleAsync(p => p.Id == id, Ct);
    }

    private static async Task<List<string>> AuditAsync(GraphQLTestHost host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var entries = await scope.ServiceProvider.GetRequiredService<ShopContext>().AuditEntries.AsNoTracking().OrderBy(a => a.Id).ToListAsync(Ct);
        return [.. entries.Select(a => $"{a.ProductId} {a.Changed} {a.User}")];
    }

    /// <summary>
    /// Denies every update of a product, and nothing else.
    /// </summary>
    public sealed class DenyUpdate : IAuthorize<Product>
    {
        public ValueTask<HookResult> Authorize(AuthorizeContext context)
            => context.Operation == Operation.Update
                ? HookResult.Reject(ProblemKind.Forbidden, "Updates are denied by the test.")
                : HookResult.Continue;
    }

    /// <summary>
    /// Rejects every update of a product after it is saved, so that the transaction rolls back.
    /// </summary>
    public sealed class RejectAfterUpdate : IAfterUpdate<Product>
    {
        public ValueTask<HookResult> AfterUpdate(Product item, WriteContext<Product> context)
            => HookResult.Reject(ProblemKind.Conflict, "Rejected after the audit by the test.");
    }
}
