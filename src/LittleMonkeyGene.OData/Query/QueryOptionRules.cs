using System.Collections.Frozen;
using Microsoft.AspNetCore.Http;
using Microsoft.OData.Edm;

namespace LittleMonkeyGene;

/// <summary>
/// Every rule on which system query options a request may carry, as one table keyed by the shape of its path, its
/// method and the operation it ends in. Dispatch checks it once, after the method is answered and before the options
/// are parsed or the caller is built, so that an option the request does not take is refused in its own words, before
/// ODataLib's parse or bind message and before the host's values callback runs. Names are matched case-insensitively,
/// as ODataLib matches them, and given in the message as the client typed them. A system option sent without its
/// <c>$</c> (<c>top=1</c>), which OData 4.01 allows, is refused in every request, not mapped to the option.
/// </summary>
internal static class QueryOptionRules
{
    /// <summary>
    /// The names ODataLib treats as system query options, which a request must write with a <c>$</c>.
    /// </summary>
    private static readonly FrozenSet<string> SystemOptions = FrozenSet.ToFrozenSet(
        ["filter", "apply", "orderby", "select", "expand", "skip", "skiptoken", "deltatoken", "id", "top", "index", "count", "format", "search", "compute"],
        StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Refuses a system query option the request does not take, in four tiers, so that the first refusal wins in this
    /// order: a system option without its <c>$</c> (any request); the options a function's result does not take (a <c>GET</c> of a function); the <c>$expand</c> forms
    /// <c>*</c> and <c>$levels</c> (any <c>GET</c>); then the options of the path's shape and method. Within a tier the
    /// first offending option in query-string order wins.
    /// </summary>
    /// <param name="request">The parsed path, which dispatch answers with neither a <c>405</c> nor
    /// <c>$metadata</c>.</param>
    /// <param name="method">The request's method, as sent.</param>
    /// <param name="query">The request's query options.</param>
    /// <exception cref="ODataRequestException">An option is refused (<c>400</c>).</exception>
    internal static void Check(ParsedRequest request, string method, IQueryCollection query)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(method);
        ArgumentNullException.ThrowIfNull(query);
        foreach (var name in query.Keys)
        {
            if (NoDollar(name) is { } message)
            {
                throw ODataRequestException.BadRequest(message);
            }
        }

        var get = HttpMethods.IsGet(method);
        var rule = Rule(request, method);
        var functionResult = get && request.Operation?.Edm is IEdmFunction;
        if (functionResult)
        {
            Apply(query, rule);
        }

        if (get)
        {
            RefuseExpandForms(query);
        }

        if (!functionResult)
        {
            Apply(query, rule);
        }
    }

    /// <summary>
    /// The refusal of one of the 15 system option names written without its <c>$</c>, in any case; null for any other
    /// name.
    /// </summary>
    private static string? NoDollar(string name)
        => SystemOptions.Contains(name)
            ? $"The query option '{name}' needs a '$': system query options are written '${name.ToLowerInvariant()}'."
            : null;

    /// <summary>
    /// The table: gives the rule of a request's options by the shape of its path, its method and its operation. A
    /// function's result takes what its return type takes; an action and a write take no system option, named with the
    /// method as the write's handler names it (an update's as sent); a read takes what its path addresses.
    /// </summary>
    private static Func<string, string?> Rule(ParsedRequest request, string method)
        => (request.Operation?.Edm, request.Shape) switch
        {
            (IEdmFunction { IsComposable: true }, _) => name => Read(name, single: false, request.CountOnly, allowFormat: true),
            (IEdmFunction function, _) => name => FunctionResult(name, function),
            (IEdmAction, _) => name => NotOn(name, HttpMethods.Post),
            (_, RequestShape.EntitySet) when HttpMethods.IsPost(method) => name => NotOn(name, HttpMethods.Post),
            (_, RequestShape.Entity) when HttpMethods.IsPatch(method) || HttpMethods.IsPut(method) => name => NotOn(name, method),
            (_, RequestShape.Entity) when HttpMethods.IsDelete(method) => name => NotOn(name, HttpMethods.Delete),
            _ when HttpMethods.IsGet(method) => name => Read(name, request.Single, request.CountOnly, allowFormat: false),
            _ => throw new InvalidOperationException($"Dispatch answers {method} on this path with 405 before its options are checked."),
        };

    /// <summary>
    /// Refuses the first option, in query-string order, that a rule refuses.
    /// </summary>
    private static void Apply(IQueryCollection query, Func<string, string?> rule)
    {
        foreach (var name in query.Keys)
        {
            if (rule(name) is { } message)
            {
                throw ODataRequestException.BadRequest(message);
            }
        }
    }

    /// <summary>
    /// The rule of a read and of a composable function's result: what a collection, one entity or a <c>$count</c>
    /// takes, and <c>$format</c> on an operation's result only.
    /// </summary>
    private static string? Read(string name, bool single, bool countOnly, bool allowFormat)
        => name.ToLowerInvariant() switch
        {
            "$filter" when !single => null,
            "$format" when allowFormat => null,
            "$select" or "$expand" or "$orderby" or "$top" or "$skip" or "$count" when countOnly
                => $"The query option '{name}' does not apply to $count.",
            "$select" or "$expand" => null,
            "$filter" or "$orderby" or "$top" or "$skip" or "$count" when single
                => $"The query option '{name}' applies to collections only.",
            "$orderby" or "$top" or "$skip" or "$count" => null,
            _ when name.StartsWith('$') => $"The query option '{name}' is not supported.",
            _ => null,
        };

    /// <summary>
    /// The rule of a function's result that is not composable: an entity or a list of entities takes <c>$select</c>
    /// and <c>$expand</c>; a value takes none. Every result takes <c>$format</c>; the response is JSON whatever it says.
    /// </summary>
    private static string? FunctionResult(string name, IEdmFunction function)
    {
        var returnType = function.ReturnType;
        var entity = returnType.IsEntity() || (returnType.IsCollection() && returnType.AsCollection().ElementType().IsEntity());
        var lower = name.ToLowerInvariant();
        return !name.StartsWith('$') || lower == "$format" || (entity && lower is "$select" or "$expand")
            ? null
            : $"{name} cannot be applied to the result of {function.Name}.";
    }

    /// <summary>
    /// The rule of a write and of an action: no system option, <c>$format</c> included.
    /// </summary>
    private static string? NotOn(string name, string method)
        => name.StartsWith('$') ? $"The query option '{name}' is not supported on {method}." : null;

    /// <summary>
    /// Refuses the <c>$expand</c> forms <c>*</c> and <c>$levels</c> in the text of a <c>GET</c>, before ODataLib parses
    /// what it would turn into something else (<c>*</c> is the expansion of every navigation) or refuse without naming
    /// the option (<c>$levels</c>); the option is matched case-insensitively, like the other system options.
    /// </summary>
    private static void RefuseExpandForms(IQueryCollection query)
    {
        foreach (var (name, values) in query)
        {
            if (string.Equals(name, "$expand", StringComparison.OrdinalIgnoreCase))
            {
                ExpandText.Refuse(values);
            }
        }
    }
}
