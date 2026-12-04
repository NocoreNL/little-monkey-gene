using System.Text;

namespace LittleMonkeyGene;

/// <summary>
/// Names things in the GraphQL schema the way Hot Chocolate names them by default, so that clients feel at home:
/// fields in camelCase, enum values in UPPER_SNAKE_CASE, and Hot Chocolate's built-in scalars for CLR types.
/// </summary>
internal static class GraphQLNames
{
    /// <summary>
    /// The name of the page information type every connection shares.
    /// </summary>
    internal const string PageInfo = "PageInfo";

    private static readonly Dictionary<Type, string> Scalars = new()
    {
        [typeof(int)] = "Int",
        [typeof(long)] = "Long",
        [typeof(short)] = "Short",
        [typeof(byte)] = "Byte",
        [typeof(decimal)] = "Decimal",
        [typeof(double)] = "Float",
        [typeof(float)] = "Float",
        [typeof(bool)] = "Boolean",
        [typeof(string)] = "String",
        [typeof(Guid)] = "UUID",
        [typeof(DateTimeOffset)] = "DateTime",
        [typeof(DateOnly)] = "Date",
        [typeof(TimeOnly)] = "LocalTime",
        [typeof(TimeSpan)] = "TimeSpan",
        [typeof(byte[])] = "Base64String",
    };

    /// <summary>
    /// Gets the type names an entity or enum type cannot take: the scalars the schema uses, the specification's
    /// scalars, the root operation types and the types the adapter adds whatever the model (<see cref="PageInfo"/>).
    /// </summary>
    internal static IReadOnlySet<string> Reserved { get; } = new HashSet<string>(
        [.. Scalars.Values, "ID", "Query", "Mutation", "Subscription", PageInfo],
        StringComparer.Ordinal);

    /// <summary>
    /// Gives the Hot Chocolate scalar of a CLR type.
    /// </summary>
    /// <param name="clrType">The CLR type, not <see cref="Nullable{T}"/>.</param>
    /// <returns>The scalar's name, or <see langword="null"/> if the type has none.</returns>
    internal static string? ScalarOf(Type clrType) => Scalars.GetValueOrDefault(clrType);

    /// <summary>
    /// Gives the name of the input type of the operations (<c>eq</c>, <c>gt</c>, ...) on a scalar or enum.
    /// </summary>
    /// <param name="typeName">The scalar's or enum's GraphQL name, such as <c>Int</c>.</param>
    /// <returns>The input type's name, such as <c>IntOperationFilterInput</c>.</returns>
    internal static string OperationFilter(string typeName) => typeName + "OperationFilterInput";

    /// <summary>
    /// Tells whether a name is a GraphQL name that is not reserved for introspection: letters, digits and underscores,
    /// not starting with a digit or with two underscores.
    /// </summary>
    /// <param name="name">The name.</param>
    /// <returns>Whether the name can be used.</returns>
    internal static bool IsValid(string name)
    {
        if (string.IsNullOrEmpty(name) || char.IsAsciiDigit(name[0]) || name.StartsWith("__", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (var c in name)
        {
            if (!char.IsAsciiLetterOrDigit(c) && c != '_')
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Gives the field name of a member: its leading capitals in lower case, keeping the last one if a lower-case
    /// letter follows them (<c>Id</c> to <c>id</c>, <c>URLPath</c> to <c>urlPath</c>, <c>ID</c> to <c>id</c>).
    /// </summary>
    /// <param name="name">The CLR or set name.</param>
    /// <returns>The name in camelCase.</returns>
    internal static string ToCamelCase(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        var capitals = 0;
        while (capitals < name.Length && char.IsAsciiLetterUpper(name[capitals]))
        {
            capitals++;
        }

        if (capitals > 1 && capitals < name.Length && char.IsAsciiLetterLower(name[capitals]))
        {
            capitals--;
        }

        return string.Concat(name[..capitals].ToLowerInvariant(), name.AsSpan(capitals));
    }

    /// <summary>
    /// Gives the GraphQL value name of an enum member: words split at changes of case, joined by underscores, in
    /// upper case (<c>OutOfStock</c> to <c>OUT_OF_STOCK</c>, <c>HTTPServer</c> to <c>HTTP_SERVER</c>).
    /// </summary>
    /// <param name="name">The CLR member name.</param>
    /// <returns>The name in UPPER_SNAKE_CASE.</returns>
    internal static string ToEnumValue(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        var result = new StringBuilder(name.Length + 4);
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (i > 0 && char.IsAsciiLetterUpper(c) && name[i - 1] != '_')
            {
                var previous = name[i - 1];
                var startsWord = char.IsAsciiLetterLower(previous)
                    || char.IsAsciiDigit(previous)
                    || (char.IsAsciiLetterUpper(previous) && i + 1 < name.Length && char.IsAsciiLetterLower(name[i + 1]));
                if (startsWord)
                {
                    result.Append('_');
                }
            }

            result.Append(char.ToUpperInvariant(c));
        }

        return result.ToString();
    }
}
