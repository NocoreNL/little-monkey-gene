namespace LittleMonkeyGene.Testing;

/// <summary>The reasons tests give when they skip on a provider.</summary>
public static class SkipReasons
{
    /// <summary>For tests that need APPLY.</summary>
    public const string SqliteLacksApply = "SQLite lacks APPLY; pinned so a provider change shows up.";

    /// <summary>For tests that assert behaviour of a server provider.</summary>
    public const string ServerApplyBehaviour = "Asserts server behaviour: SQLite lacks APPLY.";

    /// <summary>For tests that assert SQLite behaviour.</summary>
    public const string SqliteOnly = "Asserts SQLite behaviour.";

    /// <summary>For tests that need a database-generated concurrency token.</summary>
    public const string NeedsDatabaseGeneratedToken = "Needs a database-generated concurrency token, which SQLite lacks.";

    /// <summary>For tests that drop a server database.</summary>
    public const string DropsServerDatabase = "Drops a server database, which SQLite does not have.";

    /// <summary>For tests that assert SQLite's text storage of TimeSpan and DateTimeOffset.</summary>
    public const string SqliteStoresTextValues = "SQLite stores TimeSpan and DateTimeOffset as text and EF Core cannot order by them; other providers can.";

    /// <summary>For tests that assert how nested-list limits behave on SQLite.</summary>
    public const string SqliteNestedLimitBehaviour = "Asserts how nested-list limits behave on SQLite, which lacks APPLY.";

    /// <summary>For tests that filter on a DateTimeOffset with a non-UTC offset, until the library decides on it.</summary>
    public const string NonUtcOffsetLiteralBug = "Non-UTC DateTimeOffset filter literals reach the provider unchanged: Npgsql refuses them and SQLite compares them as text; see https://github.com/NocoreNL/little-monkey-gene/issues/16.";
}
