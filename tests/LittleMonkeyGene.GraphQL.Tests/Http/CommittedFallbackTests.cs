using System.Text.Json;
using LittleMonkeyGene.Testing.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Account = LittleMonkeyGene.GraphQL.Tests.Models.Account;
using Posting = LittleMonkeyGene.GraphQL.Tests.Models.Posting;

namespace LittleMonkeyGene.GraphQL.Tests.Http;

/// <summary>
/// A collection action of <see cref="LedgerHost"/> that changes nothing and returns the accounts the caller sees, an
/// entity-list result of a type with a concurrency token and a navigation.
/// </summary>
public sealed class KeepAccounts : ICollectionAction<Account, NoArgs, IReadOnlyList<Account>>
{
    public ValueTask<ApiResult<IReadOnlyList<Account>>> InvokeAsync(IQueryable<Account> entities, NoArgs args, ActionContext context, CancellationToken cancellationToken)
        => ValueTask.FromResult<ApiResult<IReadOnlyList<Account>>>(entities.OrderBy(a => a.Id).ToList());
}

/// <summary>
/// Denies every read of postings, so that a selection that reaches one is a problem.
/// </summary>
public sealed class DenyPostingReads : IAuthorize<Posting>
{
    public ValueTask<HookResult> Authorize(AuthorizeContext context)
        => context.Operation == Operation.Read
            ? HookResult.Reject(ProblemKind.Forbidden, "No reading postings.")
            : HookResult.Continue;
}

/// <summary>
/// What a committed action answers when its selection cannot be read: the entities as Core read them, without their
/// navigations, every scalar and the concurrency token included.
/// </summary>
public sealed class CommittedFallbackTests
{
    [Fact]
    public async Task Committed_fallback_keeps_the_concurrency_token()
    {
        await using var host = await StartAsync(readOnlyBalance: false);
        var token = await TokenAsync(host);

        var response = await host.QueryAsync("mutation { keepAccounts { id concurrencyToken postings { amount } } }");

        response.ErrorCodes.Should().Equal("INVALID");
        response.ErrorList[0].GetProperty("message").GetString().Should().Be(
            "The action Keep has committed, but its selection could not be read in full: No reading postings.");
        var account = response.Data.GetProperty("keepAccounts").EnumerateArray().Should().ContainSingle().Subject;
        account.GetProperty("concurrencyToken").GetString().Should().Be(token);
        account.GetProperty("postings").EnumerateArray().Should().BeEmpty();
    }

    [Fact]
    public async Task Committed_fallback_keeps_a_scalar_without_a_public_setter()
    {
        // Balance's descriptor has no setter, as for a property whose setter is not public; account 1's balance is 10.
        await using var host = await StartAsync(readOnlyBalance: true);

        var response = await host.QueryAsync("mutation { keepAccounts { id balance postings { amount } } }");

        response.ErrorCodes.Should().Equal("INVALID");
        var account = response.Data.GetProperty("keepAccounts").EnumerateArray().Should().ContainSingle().Subject;
        account.GetProperty("id").GetInt32().Should().Be(1);
        account.GetProperty("balance").GetInt32().Should().Be(10);
        account.GetProperty("postings").ValueKind.Should().Be(JsonValueKind.Array);
    }

    private static async Task<string?> TokenAsync(LedgerHost host)
    {
        var read = await host.QueryAsync("{ account(id: 1) { concurrencyToken } }");
        read.ErrorList.Should().BeEmpty();
        return read.Data.GetProperty("account").GetProperty("concurrencyToken").GetString();
    }

    private static Task<LedgerHost> StartAsync(bool readOnlyBalance)
        => LedgerHost.StartAsync(
            m => m.CollectionAction<KeepAccounts, Account, NoArgs, IReadOnlyList<Account>>("Keep"),
            [new OperationEntry<NoArgs>("Keep", typeof(KeepAccounts), typeof(Account), [], [], false, _ => NoArgs.Value)],
            s => s.AddScoped<KeepAccounts>().AddScoped<DenyPostingReads>(),
            postings: p => p.Authorize<DenyPostingReads>(),
            readOnlyBalance: readOnlyBalance);
}
