using System.Text;
using Microsoft.Extensions.Primitives;

namespace LittleMonkeyGene;

/// <summary>
/// Finds, in the text of a request's <c>$expand</c>, what the parsed clause no longer shows: ODataLib turns
/// <c>*</c> into the expansion of every navigation, and rejects <c>$levels</c> with a message that does not name it
/// where the type has no navigation to itself.
/// </summary>
internal static class ExpandText
{
    /// <summary>
    /// Refuses a request whose <c>$expand</c> uses <c>*</c> or <c>$levels</c>, at any depth.
    /// </summary>
    /// <param name="values">The values of the <c>$expand</c> option, as the request gave them.</param>
    /// <exception cref="ODataRequestException">The text uses a form that is refused.</exception>
    internal static void Refuse(StringValues values)
    {
        foreach (var text in values)
        {
            if (text is not null)
            {
                Scan(text);
            }
        }
    }

    private static void Scan(string text)
    {
        // One entry per parenthesis level: the option the level is in the value of, and whether the next token starts
        // an expand item. The top level is the value of $expand itself.
        var levels = new Stack<Level>();
        var current = new Level("$expand", StartsItem: true);
        var word = new StringBuilder();
        var quoted = false;
        foreach (var c in text)
        {
            if (c == '\'')
            {
                quoted = !quoted;
                continue;
            }

            if (quoted)
            {
                continue;
            }

            switch (c)
            {
                case '(':
                    levels.Push(current);
                    current = new Level(null, StartsItem: false);
                    word.Clear();
                    break;
                case ')':
                    current = levels.Count > 0 ? levels.Pop() with { StartsItem = false } : current;
                    word.Clear();
                    break;
                case ';':
                    current = current with { Option = null, StartsItem = false };
                    word.Clear();
                    break;
                case '=':
                    var option = word.ToString().Trim();
                    word.Clear();
                    if (string.Equals(option, "$levels", StringComparison.OrdinalIgnoreCase))
                    {
                        throw ODataRequestException.BadRequest("$expand: $levels is not supported; name each navigation to expand.");
                    }

                    current = new Level(option, StartsItem: string.Equals(option, "$expand", StringComparison.OrdinalIgnoreCase));
                    break;
                case ',':
                    current = current with { StartsItem = string.Equals(current.Option, "$expand", StringComparison.OrdinalIgnoreCase) };
                    word.Clear();
                    break;
                default:
                    if (!char.IsWhiteSpace(c))
                    {
                        if (c == '*' && current.StartsItem)
                        {
                            throw ODataRequestException.BadRequest("$expand: '$expand=*' is not supported; name each navigation to expand.");
                        }

                        current = current with { StartsItem = false };
                    }

                    word.Append(c);
                    break;
            }
        }
    }

    private sealed record Level(string? Option, bool StartsItem);
}
