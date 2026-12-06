using Microsoft.OData;
using Microsoft.OData.UriParser;

namespace LittleMonkeyGene;

/// <summary>
/// Facts about a parsed request path that the read handlers and their messages need.
/// </summary>
internal static class ODataPaths
{
    /// <summary>
    /// Counts the navigation segments of a path.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <returns>The number of navigation segments.</returns>
    internal static int Navigations(ODataPath path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return path.Count(segment => segment is NavigationPropertySegment);
    }

    /// <summary>
    /// Writes the first segments of a path as a client writes them, without the service root: segments joined by
    /// <c>/</c>, each key in parentheses after its segment, for example <c>Postings(3)/Account</c>.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <param name="count">The number of segments to write, keys counted as segments.</param>
    /// <returns>The text of the segments.</returns>
    internal static string Text(ODataPath path, int count)
    {
        ArgumentNullException.ThrowIfNull(path);
        return new ODataPath(path.Take(count)).ToResourcePathString(ODataUrlKeyDelimiter.Parentheses);
    }
}
