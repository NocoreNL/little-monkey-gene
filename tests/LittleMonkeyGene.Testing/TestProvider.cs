namespace LittleMonkeyGene.Testing;

/// <summary>The database provider the test suite runs against.</summary>
public enum TestProvider
{
    /// <summary>SQLite, in memory; the default.</summary>
    Sqlite,

    /// <summary>SQL Server, in a container.</summary>
    SqlServer,

    /// <summary>PostgreSQL, in a container.</summary>
    PostgreSql,
}
