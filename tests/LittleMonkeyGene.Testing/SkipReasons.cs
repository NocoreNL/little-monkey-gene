namespace LittleMonkeyGene.Testing;

/// <summary>The reasons tests give when they skip on a provider.</summary>
public static class SkipReasons
{
    /// <summary>For tests that need APPLY.</summary>
    public const string SqliteLacksApply = "SQLite lacks APPLY; pinned so a provider change shows up.";

    /// <summary>For tests that assert behaviour of a server provider.</summary>
    public const string ServersOnly = "Asserts server behaviour: SQLite lacks APPLY.";

    /// <summary>For tests that assert SQLite behaviour.</summary>
    public const string SqliteOnly = "Asserts SQLite behaviour.";

    /// <summary>For tests that need a database-generated concurrency token.</summary>
    public const string ServerOnly = "Needs a database-generated concurrency token, which SQLite lacks.";

    /// <summary>For tests that drop a server database.</summary>
    public const string DropsServerDatabase = "Drops a server database, which SQLite does not have.";
}
