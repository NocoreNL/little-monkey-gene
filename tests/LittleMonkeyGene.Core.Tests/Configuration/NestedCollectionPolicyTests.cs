namespace LittleMonkeyGene.Core.Tests.Configuration;

/// <summary>
/// The decision both adapters' options make about limiting nested collections in the database, and the log arguments
/// that say how it was made.
/// </summary>
public sealed class NestedCollectionPolicyTests
{
    private const string SqlServer = "Microsoft.EntityFrameworkCore.SqlServer";

    private const string Pomelo = "Pomelo.EntityFrameworkCore.MySql";

    [Theory]
    [InlineData(null, "Microsoft.EntityFrameworkCore.SqlServer", true)]
    [InlineData(null, "Npgsql.EntityFrameworkCore.PostgreSQL", true)]
    [InlineData(null, "Microsoft.EntityFrameworkCore.Sqlite", false)]
    [InlineData(null, "Pomelo.EntityFrameworkCore.MySql", false)]
    [InlineData(null, "microsoft.entityframeworkcore.sqlserver", false)]
    [InlineData(null, null, false)]
    [InlineData(true, "Pomelo.EntityFrameworkCore.MySql", true)]
    [InlineData(true, "Microsoft.EntityFrameworkCore.Sqlite", true)]
    [InlineData(false, "Microsoft.EntityFrameworkCore.SqlServer", false)]
    public void Limiting_follows_the_option_then_the_lateral_join_providers(bool? option, string? provider, bool expected)
        => NestedCollectionPolicy.LimitsInDatabase(option, NestedCollectionPolicy.DefaultLateralJoinProviders(), provider).Should().Be(expected);

    [Fact]
    public void Added_provider_is_listed()
    {
        var providers = NestedCollectionPolicy.DefaultLateralJoinProviders();
        providers.Add(Pomelo);

        NestedCollectionPolicy.LimitsInDatabase(null, providers, Pomelo).Should().BeTrue();
    }

    [Fact]
    public void Removed_provider_is_not_listed()
    {
        var providers = NestedCollectionPolicy.DefaultLateralJoinProviders();
        providers.Remove(SqlServer);

        NestedCollectionPolicy.LimitsInDatabase(null, providers, SqlServer).Should().BeFalse();
    }

    [Fact]
    public void Defaults_are_sql_server_and_postgresql()
        => NestedCollectionPolicy.DefaultLateralJoinProviders().Should().BeEquivalentTo(SqlServer, "Npgsql.EntityFrameworkCore.PostgreSQL");

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void Blank_entry_is_refused_naming_the_options(string? provider)
    {
        var providers = NestedCollectionPolicy.DefaultLateralJoinProviders();
        providers.Add(provider!);

        var act = () => NestedCollectionPolicy.ThrowIfBlank(providers, "ODataOptions", "LateralJoinProviders");

        act.Should().Throw<ArgumentException>()
            .WithMessage("An entry of ODataOptions.LateralJoinProviders is null or blank; name each provider as DbContext.Database.ProviderName gives it.*")
            .Which.ParamName.Should().Be("LateralJoinProviders");
    }

    [Fact]
    public void Default_entries_are_not_blank()
    {
        var act = () => NestedCollectionPolicy.ThrowIfBlank(NestedCollectionPolicy.DefaultLateralJoinProviders(), "GraphQLOptions");

        act.Should().NotThrow();
    }

    [Fact]
    public void Describe_gives_the_log_arguments()
    {
        var providers = NestedCollectionPolicy.DefaultLateralJoinProviders();

        NestedCollectionPolicy.Describe(null, providers, null).Should().Be(("unknown", "is not in", "default"));
        NestedCollectionPolicy.Describe(false, providers, SqlServer).Should().Be((SqlServer, "is in", "False"));
        NestedCollectionPolicy.Describe(true, providers, Pomelo).Should().Be((Pomelo, "is not in", "True"));
    }
}
