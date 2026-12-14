namespace LittleMonkeyGene;

/// <summary>
/// The names of the arguments that filter, order and page a root list field, and of the operations of the filter
/// inputs, which the schema declares and the resolvers read.
/// </summary>
internal static class GraphQLArguments
{
    /// <summary>
    /// The argument of a root list field that filters it.
    /// </summary>
    internal const string Where = "where";

    /// <summary>
    /// The argument of a root list field that orders it.
    /// </summary>
    internal const string Order = "order";

    /// <summary>
    /// The argument of a root list field that sets the page size.
    /// </summary>
    internal const string First = "first";

    /// <summary>
    /// The argument of a root list field that takes the cursor after which the page starts.
    /// </summary>
    internal const string After = "after";

    /// <summary>
    /// The field of a filter input that combines its elements with AND.
    /// </summary>
    internal const string And = "and";

    /// <summary>
    /// The field of a filter input that combines its elements with OR.
    /// </summary>
    internal const string Or = "or";

    /// <summary>
    /// The operation that tests equality; on a reference, that it is null or matches a filter.
    /// </summary>
    internal const string Eq = "eq";

    /// <summary>
    /// The operation that tests inequality; on a reference, that it is not null or does not match a filter.
    /// </summary>
    internal const string Neq = "neq";

    /// <summary>
    /// The operation that tests that a value is greater than a literal.
    /// </summary>
    internal const string Gt = "gt";

    /// <summary>
    /// The operation that tests that a value is greater than or equal to a literal.
    /// </summary>
    internal const string Gte = "gte";

    /// <summary>
    /// The operation that tests that a value is less than a literal.
    /// </summary>
    internal const string Lt = "lt";

    /// <summary>
    /// The operation that tests that a value is less than or equal to a literal.
    /// </summary>
    internal const string Lte = "lte";

    /// <summary>
    /// The operation that tests that a string contains a literal.
    /// </summary>
    internal const string Contains = "contains";

    /// <summary>
    /// The operation that tests that a string starts with a literal.
    /// </summary>
    internal const string StartsWith = "startsWith";

    /// <summary>
    /// The operation that tests that a string ends with a literal.
    /// </summary>
    internal const string EndsWith = "endsWith";

    /// <summary>
    /// The quantifier over a collection that tests that an element matches.
    /// </summary>
    internal const string Some = "some";

    /// <summary>
    /// The quantifier over a collection that tests that every element matches.
    /// </summary>
    internal const string All = "all";

    /// <summary>
    /// The quantifier over a collection that tests that no element matches.
    /// </summary>
    internal const string None = "none";
}
