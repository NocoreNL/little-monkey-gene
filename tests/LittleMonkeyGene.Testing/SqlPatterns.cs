namespace LittleMonkeyGene.Testing;

/// <summary>SQL fragments as the current provider writes them, for tests that assert on generated SQL.</summary>
public static class SqlPatterns
{
    /// <summary>Gets a regular expression that matches the clause the current provider limits a result with.</summary>
    public static string LimitClause => TestProviders.IsSqlServer ? "(TOP|FETCH NEXT)" : "LIMIT";

    /// <summary>Quotes an identifier as the current provider does.</summary>
    /// <param name="name">The identifier.</param>
    /// <returns>The quoted identifier.</returns>
    public static string Identifier(string name) => Quote(TestProviders.Current, name);

    /// <summary>Quotes an identifier as the given provider does.</summary>
    /// <param name="provider">The provider.</param>
    /// <param name="name">The identifier.</param>
    /// <returns>The quoted identifier.</returns>
    internal static string Quote(TestProvider provider, string name) => provider == TestProvider.SqlServer
        ? "[" + name.Replace("]", "]]", StringComparison.Ordinal) + "]"
        : "\"" + name.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
}
