namespace LittleMonkeyGene;

/// <summary>
/// Finds, in a path the URI parser refused, the one start of it worth parsing again to tell whether the path went on
/// past an operation: the segments up to the first that names an operation. Nothing but <c>$count</c> may follow an
/// operation, so a path that parses up to an operation has its first operation there, and a refused path costs at
/// most one more parse, none when no segment names an operation.
/// </summary>
internal static class OperationPrefix
{
    /// <summary>
    /// Gives the number of leading segments that end in the first segment naming an operation, before the last one.
    /// </summary>
    /// <param name="segments">The segments of the relative path, as <see cref="Split"/> gives them.</param>
    /// <param name="isOperationName">Tells whether an unqualified name is an operation's.</param>
    /// <returns>The number of segments to parse again, or <see langword="null"/> when no earlier segment names an operation.</returns>
    internal static int? Length(IReadOnlyList<string> segments, Func<string, bool> isOperationName)
    {
        ArgumentNullException.ThrowIfNull(segments);
        ArgumentNullException.ThrowIfNull(isOperationName);
        for (var i = 0; i < segments.Count - 1; i++)
        {
            if (isOperationName(Name(segments[i])))
            {
                return i + 1;
            }
        }

        return null;
    }

    /// <summary>
    /// Splits a relative path at the slashes outside parentheses and string literals.
    /// </summary>
    /// <param name="path">The relative path, without the query string.</param>
    /// <returns>The segments.</returns>
    internal static List<string> Split(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var segments = new List<string>();
        var (depth, quoted, start) = (0, false, 0);
        for (var i = 0; i < path.Length; i++)
        {
            switch (path[i])
            {
                case '\'':
                    quoted = !quoted;
                    break;
                case '(' when !quoted:
                    depth++;
                    break;
                case ')' when !quoted:
                    depth--;
                    break;
                case '/' when !quoted && depth == 0:
                    segments.Add(path[start..i]);
                    start = i + 1;
                    break;
            }
        }

        segments.Add(path[start..]);
        return segments;
    }

    /// <summary>
    /// Gives the unqualified name of a segment: the text before its parentheses, after the last dot.
    /// </summary>
    private static string Name(string segment)
    {
        var open = segment.IndexOf('(', StringComparison.Ordinal);
        var name = Uri.UnescapeDataString(open < 0 ? segment : segment[..open]);
        return name[(name.LastIndexOf('.') + 1)..];
    }
}
