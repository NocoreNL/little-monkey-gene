using System.Security.Cryptography;
using Testcontainers.MsSql;
using Testcontainers.PostgreSql;

namespace LittleMonkeyGene.Testing;

/// <summary>
/// The database servers the tests create their databases on: the one named by <c>LMG_TEST_SQLSERVER</c> or <c>LMG_TEST_POSTGRES</c>, else
/// a container started once per test process and removed by the Testcontainers resource reaper when the process ends.
/// </summary>
internal static class TestServers
{
    private static readonly SharedStart SqlServer = new(StartSqlServerAsync);

    private static readonly SharedStart PostgreSql = new(StartPostgreSqlAsync);

    /// <summary>
    /// Returns a connection string to the server of a provider, starting its container on first use, and again on the next use after
    /// a start failed.
    /// </summary>
    /// <param name="provider">SQL Server or PostgreSQL.</param>
    /// <param name="ct">Cancels the wait, not the container start, which other tests may share.</param>
    /// <returns>A connection string to the server's administrative database.</returns>
    internal static Task<string> ServerConnectionStringAsync(TestProvider provider, CancellationToken ct) => provider switch
    {
        TestProvider.SqlServer => FromVariableOr("LMG_TEST_SQLSERVER", SqlServer, ct),
        TestProvider.PostgreSql => FromVariableOr("LMG_TEST_POSTGRES", PostgreSql, ct),
        _ => throw new ArgumentOutOfRangeException(nameof(provider), provider, "SQLite has no server."),
    };

    private static Task<string> FromVariableOr(string variable, SharedStart container, CancellationToken ct)
    {
        var configured = Environment.GetEnvironmentVariable(variable);
        return string.IsNullOrEmpty(configured) ? container.GetAsync().WaitAsync(ct) : Task.FromResult(configured);
    }

    private static async Task<string> StartSqlServerAsync()
    {
        // SQL Server 2025 does not run under Rosetta, so local runs on Apple silicon use 2022; CI (which sets CI) runs 2025.
        var image = string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI")) ? TestImages.SqlServerLocalFallback : TestImages.SqlServer;
        var container = new MsSqlBuilder(image)
            .WithEnvironment("ACCEPT_EULA", "Y")
            .WithPassword(GeneratePassword())
            .Build();
        await container.StartAsync().ConfigureAwait(false);
        return container.GetConnectionString();
    }

    private static async Task<string> StartPostgreSqlAsync()
    {
        var container = new PostgreSqlBuilder(TestImages.PostgreSql)
            .WithCommand("-c", "max_connections=500")
            .Build();
        await container.StartAsync().ConfigureAwait(false);
        return container.GetConnectionString();
    }

    // Upper case, lower case, digits and a symbol, as the SQL Server password policy asks.
    private static string GeneratePassword() => "Lmg-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant() + "-X9";
}
