namespace LittleMonkeyGene.Testing;

/// <summary>The pinned container images the database tests run against.</summary>
internal static class TestImages
{
    internal const string SqlServer = "mcr.microsoft.com/mssql/server:2025-CU11-ubuntu-24.04";

    // SQL Server 2025 does not run under Rosetta on an Apple silicon machine; local runs use this one.
    internal const string SqlServerLocalFallback = "mcr.microsoft.com/mssql/server:2022-CU27-ubuntu-22.04";

    internal const string PostgreSql = "postgres:18.7";
}
