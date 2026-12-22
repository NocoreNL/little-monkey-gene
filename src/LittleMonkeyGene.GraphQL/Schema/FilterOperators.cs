using System.Collections.Concurrent;

namespace LittleMonkeyGene;

/// <summary>
/// The operations a filter offers on a scalar type, which the schema lists and the translator accepts.
/// </summary>
internal static class FilterOperators
{
    private const string StringType = "String";

    /// <summary>
    /// The operations of each scalar type asked for so far, so that a filter's every field does not list them anew.
    /// </summary>
    private static readonly ConcurrentDictionary<string, IReadOnlyList<(string Name, string Description)>> ByType = new(StringComparer.Ordinal);

    /// <summary>
    /// Lists the operations of a scalar type's filter, in the order of the filter input's fields.
    /// </summary>
    /// <param name="scalarTypeName">The scalar's or enum's GraphQL name.</param>
    /// <returns>Each operation's field name and description.</returns>
    internal static IReadOnlyList<(string Name, string Description)> For(string scalarTypeName)
        => ByType.GetOrAdd(scalarTypeName, List);

    /// <summary>
    /// Tells whether a scalar type's filter offers an operation.
    /// </summary>
    /// <param name="scalarTypeName">The scalar's or enum's GraphQL name.</param>
    /// <param name="op">The operation's field name.</param>
    /// <returns>Whether the operation is offered.</returns>
    internal static bool Offers(string scalarTypeName, string op)
    {
        foreach (var (name, _) in For(scalarTypeName))
        {
            if (name == op)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Builds the list <see cref="For"/> gives for a scalar type.
    /// </summary>
    private static IReadOnlyList<(string Name, string Description)> List(string scalarTypeName)
    {
        List<(string, string)> operators =
        [
            (GraphQLArguments.Eq, "Equal to the value; null only on a property that can be null."),
            (GraphQLArguments.Neq, "Not equal to the value; null only on a property that can be null."),
        ];
        if (GraphQLScalars.HasOrder(scalarTypeName))
        {
            operators.Add((GraphQLArguments.Gt, "Greater than the value."));
            operators.Add((GraphQLArguments.Gte, "Greater than or equal to the value."));
            operators.Add((GraphQLArguments.Lt, "Less than the value."));
            operators.Add((GraphQLArguments.Lte, "Less than or equal to the value."));
        }

        if (scalarTypeName == StringType)
        {
            operators.Add((GraphQLArguments.Contains, "Contains the value."));
            operators.Add((GraphQLArguments.StartsWith, "Starts with the value."));
            operators.Add((GraphQLArguments.EndsWith, "Ends with the value."));
        }

        return operators.AsReadOnly();
    }
}
