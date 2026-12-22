using System.Security.Claims;
using System.Text.Json;
using LittleMonkeyGene.GraphQL.Tests.Models;
using LittleMonkeyGene.Testing;
using LittleMonkeyGene.Testing.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.GraphQL.Tests.Http;

public sealed class ConcurrencyTokenFieldTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Concurrency_token_is_not_a_create_input_field()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await host.QueryAsync(
            """{ create: __type(name: "CreateAccountInput") { inputFields { name } } update: __type(name: "UpdateAccountInput") { inputFields { name } } }""");

        // The database or a host hook supplies a token, as it does on update.
        response.ErrorList.Should().BeEmpty();
        response.Data.GetProperty("create").GetProperty("inputFields").EnumerateArray().Select(f => f.GetProperty("name").GetString())
            .Should().NotContain("version").And.Contain(["name", "balance"]);
        response.Data.GetProperty("update").GetProperty("inputFields").EnumerateArray().Select(f => f.GetProperty("name").GetString())
            .Should().NotContain("version");
    }

    [Fact]
    public async Task Lookup_gives_the_token()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await host.QueryAsync("{ account(id: 1) { concurrencyToken } }");

        response.ErrorList.Should().BeEmpty();
        var token = response.Data.GetProperty("account").GetProperty("concurrencyToken").GetString();
        token.Should().Be(await AccountTokenAsync(host, 1));
    }

    [Fact]
    public async Task Shadow_token_is_readable()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await host.QueryAsync("{ one: posting(id: 1) { concurrencyToken } two: posting(id: 2) { concurrencyToken } }");

        response.ErrorList.Should().BeEmpty();
        var one = response.Data.GetProperty("one").GetProperty("concurrencyToken").GetString();
        var two = response.Data.GetProperty("two").GetProperty("concurrencyToken").GetString();
        one.Should().NotBeNullOrEmpty();
        two.Should().NotBeNullOrEmpty().And.NotBe(one);
    }

    [Fact]
    public async Task Token_in_nodes_and_edges()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await host.QueryAsync("{ accounts { nodes { concurrencyToken } edges { node { concurrencyToken } } } }");

        response.ErrorList.Should().BeEmpty();
        var accounts = response.Data.GetProperty("accounts");
        var nodes = accounts.GetProperty("nodes").EnumerateArray().Select(n => n.GetProperty("concurrencyToken").GetString()).ToList();
        var edges = accounts.GetProperty("edges").EnumerateArray()
            .Select(e => e.GetProperty("node").GetProperty("concurrencyToken").GetString()).ToList();
        nodes.Should().Equal(await AccountTokenAsync(host, 1));
        edges.Should().Equal(nodes);
    }

    [Fact]
    public async Task Token_at_depth()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await host.QueryAsync("{ account(id: 1) { postings { id concurrencyToken account { concurrencyToken } } } }");

        response.ErrorList.Should().BeEmpty();
        var postings = response.Data.GetProperty("account").GetProperty("postings").EnumerateArray().ToList();
        postings.Should().HaveCount(2);
        var accountToken = await AccountTokenAsync(host, 1);
        foreach (var posting in postings)
        {
            var id = posting.GetProperty("id").GetInt32();
            var lookup = await host.QueryAsync($"{{ posting(id: {id}) {{ concurrencyToken }} }}");
            posting.GetProperty("concurrencyToken").GetString()
                .Should().Be(lookup.Data.GetProperty("posting").GetProperty("concurrencyToken").GetString());
            posting.GetProperty("account").GetProperty("concurrencyToken").GetString().Should().Be(accountToken);
        }
    }

    [Fact]
    public async Task Aliased_token_fields_answer_the_same()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await host.QueryAsync(
            "{ account(id: 1) { a: concurrencyToken b: concurrencyToken postings { concurrencyToken } } accounts { nodes { concurrencyToken } } }");

        response.ErrorList.Should().BeEmpty();
        var account = response.Data.GetProperty("account");
        var a = account.GetProperty("a").GetString();
        a.Should().NotBeNullOrEmpty();
        account.GetProperty("b").GetString().Should().Be(a);
        account.GetProperty("postings").EnumerateArray().Should().AllSatisfy(p => p.GetProperty("concurrencyToken").GetString().Should().NotBeNullOrEmpty());
        response.Data.GetProperty("accounts").GetProperty("nodes")[0].GetProperty("concurrencyToken").GetString().Should().Be(a);
    }

    [Fact]
    public async Task Token_not_selected_reads_no_tokens()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await host.QueryAsync("{ account(id: 1) { name } }");

        response.ErrorList.Should().BeEmpty();
        host.Commands.Should().ContainSingle().Which.Should().NotContain("Version");
    }

    [Fact]
    public async Task Only_types_with_concurrency_have_the_field()
    {
        await using var host = await LedgerHost.StartAsync();

        var account = await TokenFieldTypeAsync(host, "Account");
        var posting = await TokenFieldTypeAsync(host, "Posting");
        var memo = await TokenFieldTypeAsync(host, "Memo");
        var lineItem = await TokenFieldTypeAsync(host, "LineItem");

        account.Should().Be("String!");
        posting.Should().Be("String!");
        memo.Should().BeNull();
        lineItem.Should().BeNull();
    }

    [Fact]
    public async Task Create_payload_gives_the_token()
    {
        await using var host = await LedgerHost.StartAsync();

        var memo = await host.QueryAsync("""mutation { createMemo(input: { text: "m" }) { memo { concurrencyToken } } }""");
        var account = await host.QueryAsync("""mutation { createAccount(input: { name: "N", balance: 0 }) { account { concurrencyToken } } }""");

        memo.ErrorList.Should().NotBeEmpty("Memo has no concurrency, so no concurrencyToken field");
        memo.Data.ValueKind.Should().NotBe(JsonValueKind.Object, "the document does not validate");
        account.ErrorList.Should().BeEmpty();
        account.Data.GetProperty("createAccount").GetProperty("account").GetProperty("concurrencyToken").GetString()
            .Should().NotBeNullOrEmpty();
    }

    [Fact(Skip = SkipReasons.NeedsDatabaseGeneratedToken, SkipWhen = nameof(TestProviders.IsSqlite), SkipType = typeof(TestProviders))]
    public async Task Database_generated_token_round_trips()
    {
        await using var host = await LedgerHost.StartAsync();
        const string Update = "mutation($t: String) { updateBranch(input: { id: 1, name: \"x\", concurrencyToken: $t }) { branch { concurrencyToken } } }";
        var lookup = await host.QueryAsync("{ branch(id: 1) { concurrencyToken } }");
        lookup.ErrorList.Should().BeEmpty();
        var first = lookup.Data.GetProperty("branch").GetProperty("concurrencyToken").GetString();
        first.Should().NotBeNullOrEmpty();

        var updated = await host.QueryAsync(Update, new { t = first });
        var stale = await host.QueryAsync(Update, new { t = first });

        updated.ErrorList.Should().BeEmpty();
        updated.Data.GetProperty("updateBranch").GetProperty("branch").GetProperty("concurrencyToken").GetString().Should().NotBe(first);
        stale.ErrorCodes.Should().Equal("PRECONDITION_FAILED");
    }

    private static async Task<string?> AccountTokenAsync(LedgerHost host, int id)
    {
        var caller = host.Services.GetRequiredService<IApi<LedgerContext>>().For(new ClaimsPrincipal(new ClaimsIdentity()));
        var result = await caller.Query<Account>().Where(a => a.Id == id).WithConcurrencyTokens().FirstOrDefaultAsync(Ct);
        return result.Value!.Token!.ToString();
    }

    private static async Task<string?> TokenFieldTypeAsync(LedgerHost host, string type)
    {
        var response = await host.QueryAsync(
            $$"""{ __type(name: "{{type}}") { fields { name type { kind name ofType { name } } } } }""");
        response.ErrorList.Should().BeEmpty();
        foreach (var field in response.Data.GetProperty("__type").GetProperty("fields").EnumerateArray())
        {
            if (field.GetProperty("name").GetString() == "concurrencyToken")
            {
                var fieldType = field.GetProperty("type");
                return fieldType.GetProperty("kind").GetString() == "NON_NULL"
                    ? fieldType.GetProperty("ofType").GetProperty("name").GetString() + "!"
                    : fieldType.GetProperty("name").GetString();
            }
        }

        return null;
    }
}
