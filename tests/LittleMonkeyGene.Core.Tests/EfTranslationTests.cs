using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Text.RegularExpressions;
using LittleMonkeyGene.Core.Tests.Ledger;
using LittleMonkeyGene.Testing;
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

    // Npgsql leaves the lower-case table aliases EF generates unquoted.
    private static string Alias { get; }
        = TestProviders.IsPostgreSql ? "a" : Regex.Escape(SqlPatterns.Identifier("a"));

    private static string KeyComparison { get; }
        = "WHERE " + Alias + @"\." + Regex.Escape(SqlPatterns.Identifier("Id")) + " = ";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private LedgerDb Db { get; }

    [Fact]
    public async Task Key_predicate_finds_by_int_key()
    {
        using var context = Db.NewContext();
        _sql.Clear();

        var accounts = await context.Accounts.Where(KeyPredicate.For<Account>(Key<Account>(context), [2])).ToListAsync(Ct);

        accounts.Should().ContainSingle().Which.Name.Should().Be("Second");
        _sql.Should().ContainSingle().Which.Should().MatchRegex(KeyComparison + @"@\w+");
    }

    [Fact]
    public async Task Key_predicate_sends_the_key_as_a_parameter()
    {
        using var context = Db.NewContext();
        var key = Key<Account>(context);
        _sql.Clear();

        var first = await context.Accounts.Where(KeyPredicate.For<Account>(key, [1])).SingleAsync(Ct);
        var second = await context.Accounts.Where(KeyPredicate.For<Account>(key, [2])).SingleAsync(Ct);

        first.Name.Should().Be("First");
        second.Name.Should().Be("Second");
        _sql.Should().HaveCount(2).And.AllSatisfy(sql => sql.Should().MatchRegex(KeyComparison + @"@\w+"));
        var commands = _sql.Select(sql => sql[sql.IndexOf("SELECT", StringComparison.Ordinal)..]).ToList();
        commands[0].Should().Be(commands[1]);
    }

    [Fact]
    public void Key_predicate_refuses_a_value_count_that_does_not_match_the_key()
    {
        using var context = Db.NewContext();

        var tooFew = () => KeyPredicate.For<LineItem>(Key<LineItem>(context), [1]);

        tooFew.Should().Throw<ArgumentException>().WithParameterName("values");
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
        var values = read.Select(r => r!.ToList());

        tokens.Select(t => t.Name).Should().Equal("Version");
        values.Should().BeEquivalentTo(
            [new object?[] { LedgerDb.FirstVersion }, [LedgerDb.SecondVersion], [LedgerDb.SaverVersion], [LedgerDb.PremiumVersion]],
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
        var values = read.Select(r => r!.ToList());

        tokens.Should().ContainSingle().Which.IsShadowProperty().Should().BeTrue();
        values.Should().BeEquivalentTo(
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
        read.Select(r => r.Tokens.ToList().Single()).Should().Equal(100L, 200L, 300L);
    }

    public void Dispose() => Db.Dispose();

    private static IReadOnlyList<IProperty> Key<T>(LedgerContext context)
        => context.Model.FindEntityType(typeof(T))!.FindPrimaryKey()!.Properties;

    private sealed record PostingWithTokens(int Id, TokenValues Tokens);
}
