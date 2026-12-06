using System.Text.RegularExpressions;

namespace LittleMonkeyGene.Testing;

/// <summary>Recognises, in generated SQL, a nested collection that the database limits.</summary>
public static class SqlLimits
{
    private static readonly Regex RowNumberWindow = new(
        @"ROW_NUMBER\(\) OVER\(PARTITION BY",
        RegexOptions.None,
        TimeSpan.FromSeconds(5));

    private static readonly Regex Apply = new(
        @"\b(CROSS APPLY|OUTER APPLY|LATERAL)\b",
        RegexOptions.IgnoreCase,
        TimeSpan.FromSeconds(5));

    private static readonly Regex Limit = new(
        $@"\b{SqlPatterns.LimitClause}\b",
        RegexOptions.None,
        TimeSpan.FromSeconds(5));

    /// <summary>
    /// Gets a value indicating whether the command limits a nested collection in the database: it ranks the rows with a
    /// <c>ROW_NUMBER() OVER(PARTITION BY</c> window (a leaf collection on every provider), or it joins with
    /// <c>APPLY</c> or <c>LATERAL</c> and cuts with the current provider's limit clause (<c>TOP</c>, <c>FETCH NEXT</c>
    /// or <c>LIMIT</c>).
    /// </summary>
    /// <param name="commandText">The SQL text of the command.</param>
    /// <returns><see langword="true"/> when the command limits in SQL.</returns>
    public static bool IsLimitedInSql(string commandText)
    {
        ArgumentNullException.ThrowIfNull(commandText);
        return RowNumberWindow.IsMatch(commandText) || (Apply.IsMatch(commandText) && Limit.IsMatch(commandText));
    }
}
