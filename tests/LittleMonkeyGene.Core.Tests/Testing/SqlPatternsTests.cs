using System.Text.RegularExpressions;
using LittleMonkeyGene.Testing;

namespace LittleMonkeyGene.Core.Tests.Testing;

public sealed class SqlPatternsTests
{
    [Fact]
    public void SqlPatterns_follow_the_provider()
    {
        var expected = TestProviders.IsSqlServer ? "[Id]" : "\"Id\"";

        SqlPatterns.Identifier("Id").Should().Be(expected);
        var act = () => new Regex(SqlPatterns.LimitClause);
        act.Should().NotThrow();
    }
}
