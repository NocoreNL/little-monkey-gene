namespace LittleMonkeyGene.Testing;

/// <summary>Reads the <c>LMG_TEST_PROVIDER</c> environment variable that selects the database provider.</summary>
public static class TestProviders
{
    private const string VariableName = "LMG_TEST_PROVIDER";

    /// <summary>Gets the provider named by the environment variable, read on each access.</summary>
    public static TestProvider Current => Parse(Environment.GetEnvironmentVariable(VariableName));

    /// <summary>Gets a value indicating whether the current provider is SQLite.</summary>
    public static bool IsSqlite => Current == TestProvider.Sqlite;

    /// <summary>Gets a value indicating whether the current provider is SQL Server.</summary>
    public static bool IsSqlServer => Current == TestProvider.SqlServer;

    /// <summary>Gets a value indicating whether the current provider is PostgreSQL.</summary>
    public static bool IsPostgreSql => Current == TestProvider.PostgreSql;

    /// <summary>Gets a value indicating whether the current provider is a database server (SQL Server or PostgreSQL).</summary>
    public static bool IsServer => Current != TestProvider.Sqlite;

    /// <summary>Parses a provider name; null or empty means SQLite.</summary>
    /// <param name="value">One of sqlite, sqlserver or postgres, in any case.</param>
    /// <returns>The provider.</returns>
    /// <exception cref="ArgumentException">The value is not one of the valid names.</exception>
    public static TestProvider Parse(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return TestProvider.Sqlite;
        }

        return value.ToLowerInvariant() switch
        {
            "sqlite" => TestProvider.Sqlite,
            "sqlserver" => TestProvider.SqlServer,
            "postgres" => TestProvider.PostgreSql,
            _ => throw new ArgumentException(
                $"Unknown {VariableName} value '{value}'; valid values are: sqlite, sqlserver, postgres."),
        };
    }
}
