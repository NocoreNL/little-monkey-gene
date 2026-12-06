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

    [Theory]
    [InlineData("order")]
    [InlineData("user")]
    public void IdentifierPattern_quotes_a_reserved_word_on_every_provider(string word)
    {
        // A lower-case reserved word needs quoting on PostgreSQL too, so it is never bare there.
        SqlPatterns.IdentifierPattern(TestProvider.Sqlite, word).Should().Be($"\"{word}\"");
        SqlPatterns.IdentifierPattern(TestProvider.SqlServer, word).Should().Be($@"\[{word}]");
        SqlPatterns.IdentifierPattern(TestProvider.PostgreSql, word).Should().Be($"\"{word}\"");
    }

    [Fact]
    public void IdentifierPattern_escapes_what_the_provider_quotes()
    {
        SqlPatterns.IdentifierPattern(TestProvider.Sqlite, "a\"b").Should().Be("\"a\"\"b\"");
        SqlPatterns.IdentifierPattern(TestProvider.SqlServer, "a]b").Should().Be(@"\[a]]b]");
        SqlPatterns.IdentifierPattern(TestProvider.PostgreSql, "Order").Should().Be("\"Order\"");
        SqlPatterns.IdentifierPattern(TestProvider.PostgreSql, "row_1").Should().Be("row_1");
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
