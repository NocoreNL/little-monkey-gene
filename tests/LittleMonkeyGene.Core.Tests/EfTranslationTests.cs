using System.Collections.Concurrent;
using System.Linq.Expressions;
using LittleMonkeyGene.Core.Tests.Ledger;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace LittleMonkeyGene.Core.Tests;

/// <summary>
/// Key predicates and concurrency-token readers, built from closed <c>EF.Property&lt;object&gt;</c> calls, run in
/// the database.
/// </summary>
public sealed class EfTranslationTests : IDisposable
{
    private readonly ConcurrentQueue<string> _sql = new();

    public EfTranslationTests() => Db = LedgerDb.CreateSeeded(_sql.Enqueue);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private LedgerDb Db { get; }

    [Fact]
    public async Task Key_predicate_finds_by_int_key()
    {
        using var context = Db.NewContext();
        _sql.Clear();

        var accounts = await context.Accounts.Where(KeyPredicate.For<Account>(Key<Account>(context), [2])).ToListAsync(Ct);

        accounts.Should().ContainSingle().Which.Name.Should().Be("Second");
        _sql.Should().ContainSingle().Which.Should().MatchRegex(@"WHERE ""a"".""Id"" = ");
    }

    [Fact]
    public async Task Key_predicate_finds_by_composite_key()
    {
        using var context = Db.NewContext();

        var items = await context.LineItems.Where(KeyPredicate.For<LineItem>(Key<LineItem>(context), [1, 2]))
            .ToListAsync(Ct);

        items.Should().ContainSingle().Which.Text.Should().Be("1-2");
    }

    [Fact]
    public async Task Key_predicate_with_a_filter_on_top()
    {
        using var context = Db.NewContext();

        var accounts = await context.Accounts.Where(KeyPredicate.For<Account>(Key<Account>(context), [2]))
            .Where(a => a.Name != "Second")
            .ToListAsync(Ct);

        accounts.Should().BeEmpty();
    }

    [Fact]
    public async Task Token_reader_reads_a_clr_token()
    {
        using var context = Db.NewContext();
        var tokens = ConcurrencyTokens.Of(context.Model.FindEntityType(typeof(Account))!);

        var read = await context.Accounts.OrderBy(a => a.Id)
            .Select(ConcurrencyTokens.Reader<Account>(tokens))
            .ToListAsync(Ct);

        tokens.Select(t => t.Name).Should().Equal("Version");
        read.Should().BeEquivalentTo(
            [new object?[] { LedgerDb.FirstVersion }, [LedgerDb.SecondVersion], [LedgerDb.SaverVersion]],
            o => o.WithStrictOrdering());
    }

    [Fact]
    public async Task Token_reader_reads_a_shadow_token()
    {
        using var context = Db.NewContext();
        var tokens = ConcurrencyTokens.Of(context.Model.FindEntityType(typeof(Posting))!);

        var read = await context.Postings.OrderBy(p => p.Id)
            .Select(ConcurrencyTokens.Reader<Posting>(tokens))
            .ToListAsync(Ct);

        tokens.Should().ContainSingle().Which.IsShadowProperty().Should().BeTrue();
        read.Should().BeEquivalentTo(
            [new object?[] { 100L }, [200L], [300L]],
            o => o.WithStrictOrdering());
    }

    [Fact]
    public async Task Token_reader_beside_a_projection()
    {
        using var context = Db.NewContext();
        var reader = ConcurrencyTokens.Reader<Posting>(ConcurrencyTokens.Of(context.Model.FindEntityType(typeof(Posting))!));
        Expression<Func<Posting, PostingWithTokens>> template = p => new PostingWithTokens(p.Id, null!);
        var posting = template.Parameters[0];
        var construction = (NewExpression)template.Body;
        var projection = Expression.Lambda<Func<Posting, PostingWithTokens>>(
            construction.Update([construction.Arguments[0], ParameterReplacer.Inline(reader, posting)]),
            posting);

        var read = await context.Postings.OrderBy(p => p.Id).Select(projection).ToListAsync(Ct);

        read.Select(r => r.Id).Should().Equal(1, 2, 3);
        read.Select(r => r.Tokens.Single()).Should().Equal(100L, 200L, 300L);
    }

    public void Dispose() => Db.Dispose();

    private static IReadOnlyList<IProperty> Key<T>(LedgerContext context)
        => context.Model.FindEntityType(typeof(T))!.FindPrimaryKey()!.Properties;

    private sealed record PostingWithTokens(int Id, object?[] Tokens);
}
