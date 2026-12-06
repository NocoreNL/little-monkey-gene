using System.Text.RegularExpressions;

namespace LittleMonkeyGene.Testing;

/// <summary>SQL fragments as the current provider writes them, for tests that assert on generated SQL.</summary>
public static partial class SqlPatterns
{
    /// <summary>Gets a regular expression that matches the clause the current provider limits a result with.</summary>
    public static string LimitClause => TestProviders.IsSqlServer ? "(TOP|FETCH NEXT)" : "LIMIT";

    /// <summary>
    /// Quotes an identifier as the current provider does. This is the always-quoted form: Npgsql quotes only the
    /// identifiers that need it (one with an upper-case letter, for instance), so for SQL text that EF generated use
    /// <see cref="IdentifierPattern(string)"/> instead.
    /// </summary>
    /// <param name="name">The identifier.</param>
    /// <returns>The quoted identifier.</returns>
    public static string Identifier(string name) => Quote(TestProviders.Current, name);

    /// <summary>
    /// Gets a regular expression fragment that matches the identifier as the current provider's EF generates it: quoted,
    /// except on PostgreSQL, where an identifier that needs no quoting (lower case, such as EF's table aliases) is bare.
    /// </summary>
    /// <param name="name">A plain identifier, escaped in the fragment.</param>
    /// <returns>The fragment.</returns>
    public static string IdentifierPattern(string name) => IdentifierPattern(TestProviders.Current, name);

    /// <summary>Gets the fragment <see cref="IdentifierPattern(string)"/> gives, for the given provider.</summary>
    /// <param name="provider">The provider.</param>
    /// <param name="name">A plain identifier, escaped in the fragment.</param>
    /// <returns>The fragment.</returns>
    public static string IdentifierPattern(TestProvider provider, string name) =>
        Regex.Escape(provider == TestProvider.PostgreSql && BareOnPostgreSql().IsMatch(name) ? name : Quote(provider, name));

    /// <summary>Quotes an identifier as the given provider does.</summary>
    /// <param name="provider">The provider.</param>
    /// <param name="name">The identifier.</param>
    /// <returns>The quoted identifier.</returns>
    internal static string Quote(TestProvider provider, string name) => provider == TestProvider.SqlServer
        ? "[" + name.Replace("]", "]]", StringComparison.Ordinal) + "]"
        : "\"" + name.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    [GeneratedRegex("^[a-z_][a-z0-9_$]*$", RegexOptions.None, 1000)]
    private static partial Regex BareOnPostgreSql();
}
