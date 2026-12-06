using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace LittleMonkeyGene.Testing;

/// <summary>SQL fragments as the current provider writes them, for tests that assert on generated SQL.</summary>
public static class SqlPatterns
{
    private static readonly Lazy<ISqlGenerationHelper> SqliteHelper = new(() => GenerationHelper(TestProvider.Sqlite));
    private static readonly Lazy<ISqlGenerationHelper> SqlServerHelper = new(() => GenerationHelper(TestProvider.SqlServer));
    private static readonly Lazy<ISqlGenerationHelper> PostgreSqlHelper = new(() => GenerationHelper(TestProvider.PostgreSql));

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
    /// except on PostgreSQL, where an identifier that needs no quoting (lower case and not a reserved word, such as EF's
    /// table aliases) is bare. The quoting is the provider's own, from its <see cref="ISqlGenerationHelper"/>.
    /// </summary>
    /// <param name="name">A plain identifier, escaped in the fragment.</param>
    /// <returns>The fragment.</returns>
    public static string IdentifierPattern(string name) => IdentifierPattern(TestProviders.Current, name);

    /// <summary>Gets the fragment <see cref="IdentifierPattern(string)"/> gives, for the given provider.</summary>
    /// <param name="provider">The provider.</param>
    /// <param name="name">A plain identifier, escaped in the fragment.</param>
    /// <returns>The fragment.</returns>
    public static string IdentifierPattern(TestProvider provider, string name)
        => Regex.Escape(HelperOf(provider).DelimitIdentifier(name));

    /// <summary>Quotes an identifier as the given provider does.</summary>
    /// <param name="provider">The provider.</param>
    /// <param name="name">The identifier.</param>
    /// <returns>The quoted identifier.</returns>
    internal static string Quote(TestProvider provider, string name) => provider == TestProvider.SqlServer
        ? "[" + name.Replace("]", "]]", StringComparison.Ordinal) + "]"
        : "\"" + name.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    /// <summary>Gets the cached SQL generation helper of a provider.</summary>
    private static ISqlGenerationHelper HelperOf(TestProvider provider) => provider switch
    {
        TestProvider.Sqlite => SqliteHelper.Value,
        TestProvider.SqlServer => SqlServerHelper.Value,
        TestProvider.PostgreSql => PostgreSqlHelper.Value,
        _ => throw new ArgumentOutOfRangeException(nameof(provider), provider, "Unknown test provider."),
    };

    /// <summary>
    /// Gets the SQL generation helper of a provider, from a context that has the provider and no model: the helper
    /// needs neither a model nor a connection.
    /// </summary>
    private static ISqlGenerationHelper GenerationHelper(TestProvider provider)
    {
        var options = new DbContextOptionsBuilder();
        _ = provider switch
        {
            TestProvider.SqlServer => options.UseSqlServer(),
            TestProvider.PostgreSql => options.UseNpgsql(),
            TestProvider.Sqlite => options.UseSqlite(),
            _ => throw new ArgumentOutOfRangeException(nameof(provider), provider, "Unknown test provider."),
        };
        using var context = new DbContext(options.Options);
        return context.GetService<ISqlGenerationHelper>();
    }
}
