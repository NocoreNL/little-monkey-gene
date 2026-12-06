using LittleMonkeyGene.Testing;

namespace LittleMonkeyGene.Core.Tests.Testing;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ProviderEnvironmentCollection
{
    public const string Name = "LMG_TEST_PROVIDER environment";
}

[Collection(ProviderEnvironmentCollection.Name)]
public sealed class TestProvidersTests
{
    [Theory]
    [InlineData(null, TestProvider.Sqlite)]
    [InlineData("", TestProvider.Sqlite)]
    [InlineData("sqlite", TestProvider.Sqlite)]
    [InlineData("SqlServer", TestProvider.SqlServer)]
    [InlineData("POSTGRES", TestProvider.PostgreSql)]
    public void Parse_accepts_the_valid_values(string? value, TestProvider expected) =>
        TestProviders.Parse(value).Should().Be(expected);

    [Fact]
    public void Invalid_value_lists_the_valid_ones()
    {
        var act = () => TestProviders.Parse("mysql");

        act.Should().Throw<ArgumentException>().Where(e => e.Message.Contains("mysql") && e.Message.Contains("sqlite, sqlserver, postgres"));
    }

    [Fact]
    public void Current_reads_the_variable_on_each_access()
    {
        const string Name = "LMG_TEST_PROVIDER";
        var saved = Environment.GetEnvironmentVariable(Name);
        try
        {
            Environment.SetEnvironmentVariable(Name, "postgres");
            TestProviders.Current.Should().Be(TestProvider.PostgreSql);
            TestProviders.IsServer.Should().BeTrue();
            TestProviders.IsPostgreSql.Should().BeTrue();
            TestProviders.IsSqlite.Should().BeFalse();

            Environment.SetEnvironmentVariable(Name, "bogus");
            var act = () => TestProviders.Current;
            act.Should().Throw<ArgumentException>();
        }
        finally
        {
            Environment.SetEnvironmentVariable(Name, saved);
        }
    }
}
