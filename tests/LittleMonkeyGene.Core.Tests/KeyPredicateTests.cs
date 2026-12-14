using System.Linq.Expressions;
using LittleMonkeyGene.Core.Tests.Ledger;
using LittleMonkeyGene.Core.Tests.Shop;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene.Core.Tests;

/// <summary>
/// <see cref="KeyPredicate.AnyOf{T}"/>: many alternatives joined into one predicate.
/// </summary>
public sealed class KeyPredicateTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void AnyOf_matches_any_of_the_keys()
    {
        var any = KeyPredicate.AnyOf(Alternatives(5)).Compile();

        Enumerable.Range(1, 5).Should().OnlyContain(id => any(new Category { Id = id }));
        any(new Category { Id = 6 }).Should().BeFalse();
    }

    [Theory]
    [InlineData(5, 3)]
    [InlineData(8, 3)]
    [InlineData(9, 4)]
    public void AnyOf_joins_alternatives_as_a_balanced_tree(int count, int depth)
        => OrElseDepth(KeyPredicate.AnyOf(Alternatives(count)).Body).Should().Be(depth);

    [Fact]
    public void AnyOf_of_one_alternative_has_no_OrElse()
        => OrElseDepth(KeyPredicate.AnyOf(Alternatives(1)).Body).Should().Be(0);

    [Fact]
    public void AnyOf_refuses_no_alternatives()
    {
        var none = () => KeyPredicate.AnyOf<Category>([]);

        none.Should().Throw<ArgumentException>();
    }

    [Fact]
    public async Task AnyOf_matches_composite_keys()
    {
        using var db = LedgerDb.CreateSeeded();
        using var context = db.NewContext();
        var key = context.Model.FindEntityType(typeof(LineItem))!.FindPrimaryKey()!.Properties;
        var any = KeyPredicate.AnyOf<LineItem>(
            [KeyPredicate.For<LineItem>(key, [1, 2]), KeyPredicate.For<LineItem>(key, [2, 1])]);

        var items = await context.LineItems.Where(any).OrderBy(l => l.OrderNo).ToListAsync(Ct);

        items.Select(l => l.Text).Should().Equal("1-2", "2-1");
    }

    private static List<Expression<Func<Category, bool>>> Alternatives(int count)
        => [.. Enumerable.Range(1, count).Select(i => (Expression<Func<Category, bool>>)(e => e.Id == i))];

    private static int OrElseDepth(Expression expression)
        => expression is BinaryExpression { NodeType: ExpressionType.OrElse } or
            ? 1 + Math.Max(OrElseDepth(or.Left), OrElseDepth(or.Right))
            : 0;
}
