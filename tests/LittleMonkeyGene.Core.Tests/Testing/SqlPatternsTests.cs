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

    [Fact]
    public void IdentifierPattern_follows_the_provider()
    {
        var alias = TestProviders.IsSqlServer ? @"\[a]" : TestProviders.IsPostgreSql ? "a" : "\"a\"";
        var column = TestProviders.IsSqlServer ? @"\[Id]" : "\"Id\"";

        SqlPatterns.IdentifierPattern("a").Should().Be(alias);
        SqlPatterns.IdentifierPattern("Id").Should().Be(column);
    }

    [Fact]
    public void IdentifierPattern_matches_what_each_provider_emits()
    {
        Matches(TestProvider.Sqlite, "SELECT \"a\".\"Id\" FROM \"T\" AS \"a\"");
        Matches(TestProvider.SqlServer, "SELECT [a].[Id] FROM [T] AS [a]");
        Matches(TestProvider.PostgreSql, "SELECT a.\"Id\" FROM \"T\" AS a");

        static void Matches(TestProvider provider, string sql)
        {
            var pattern = SqlPatterns.IdentifierPattern(provider, "a") + @"\." + SqlPatterns.IdentifierPattern(provider, "Id");
            Regex.IsMatch(sql, pattern).Should().BeTrue(sql);
        }
    }
}
