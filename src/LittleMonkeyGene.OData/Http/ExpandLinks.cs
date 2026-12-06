using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using Microsoft.OData;
using Microsoft.OData.Edm;
using Microsoft.OData.UriParser;

namespace LittleMonkeyGene;

/// <summary>
/// Builds the next links of expanded collections. Each link addresses its collection by its full path, from the
/// request's own path through the key of every entity in a collection on the way, and carries the expansion's options
/// as top-level options, so that following it as given returns the next page of the same collection, filtered,
/// ordered, selected and expanded as it was.
/// </summary>
/// <param name="schema">The schema, whose descriptors read the keys of the entities on the way.</param>
/// <param name="options">The limits of the endpoint, of which <see cref="ODataOptions.MaxUrlLength"/> bounds every link.</param>
/// <param name="serviceRoot">The service root, ending in a slash.</param>
/// <param name="requestPath">The request's resource path as the client wrote it, encoded, without the service root: <c>Customers(1)/Orders</c>.</param>
/// <param name="requestIsCollection">Whether the request addresses a collection, so that each top-level entity adds its key to the path.</param>
internal sealed class ExpandLinks(ODataSchema schema, ODataOptions options, Uri serviceRoot, string requestPath, bool requestIsCollection)
{
    // A path segment keeps these as they are (RFC 3986 pchar: unreserved, sub-delims, ':' and '@'); anything else is
    // percent-encoded.
    private const string SegmentSafe = "-._~!$&'()*+,;=:@";

    /// <summary>
    /// Gets a value indicating whether the request addresses a collection, whose top-level entities each add their key to the path.
    /// </summary>
    internal bool RequestIsCollection => requestIsCollection;

    /// <summary>
    /// Writes the key of an entity as the suffix of a path segment, each value an OData literal: <c>(1)</c>,
    /// <c>('O''Brien')</c>, or <c>(OrderNo=1,LineNo=2)</c> for a composite key.
    /// </summary>
    /// <param name="type">The entity's EDM type, whose key it is.</param>
    /// <param name="entity">The entity, an instance of a type of the schema.</param>
    /// <returns>The parenthesised key, percent-encoded where a path segment needs it.</returns>
    /// <exception cref="InvalidOperationException">The entity's type has no entity set, or a key property no descriptor.</exception>
    internal string KeySegment(IEdmEntityType type, object entity)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(entity);
        var set = schema.FindSet(entity.GetType())
            ?? throw new InvalidOperationException($"{entity.GetType().Name} has no entity set.");
        var keys = type.Key().ToList();
        var parts = keys.Select(key => (key.Name, Literal: Literal(key, set.Accept(new KeyValue(entity, key.Name))))).ToList();
        var text = parts.Count == 1
            ? parts[0].Literal
            : string.Join(',', parts.Select(part => $"{part.Name}={part.Literal}"));
        return $"({Escape(text)})";
    }

    /// <summary>
    /// Makes the next link of an expanded collection: <c>{root}{requestPath}{segments}/{name}</c> with the expansion's
    /// <c>$filter</c>, <c>$orderby</c>, <c>$select</c>, <c>$expand</c> and <c>$count</c> as top-level options, the
    /// entities already served skipped, and what remains of its <c>$top</c>.
    /// </summary>
    /// <param name="segments">The path from the request's path to the collection's parent, each part ready to append: a key, or a navigation with its key for a collection hop.</param>
    /// <param name="branch">The expanded collection.</param>
    /// <param name="skip">The expansion's own <c>$skip</c>, or zero.</param>
    /// <param name="written">The number of entities written.</param>
    /// <returns>The link.</returns>
    /// <exception cref="ODataRequestException">The link would be longer than <see cref="ODataOptions.MaxUrlLength"/>.</exception>
    internal Uri Next(IReadOnlyList<string> segments, ExpandBranch branch, int skip, int written)
    {
        ArgumentNullException.ThrowIfNull(segments);
        ArgumentNullException.ThrowIfNull(branch);
        var path = $"{requestPath}{string.Concat(segments)}/{branch.Name}";
        var item = branch.Item;
        var uri = new ODataUri
        {
            ServiceRoot = serviceRoot,
            Path = branch.Child.EdmSet is IEdmEntitySet set ? new ODataPath(new EntitySetSegment(set)) : null,
            SelectAndExpand = item.SelectAndExpand,
            Filter = ThisToIt.Filter(item.FilterOption),
            OrderBy = ThisToIt.OrderBy(item.OrderByOption),
            QueryCount = item.CountOption,
        };

        // $skip and $top follow the other options, as in the top-level next link (ODataWindow.NextLink).
        var query = new StringBuilder(uri.BuildUri(ODataUrlKeyDelimiter.Parentheses).Query);
        query.Append(query.Length == 0 ? '?' : '&').Append(CultureInfo.InvariantCulture, $"$skip={(long)skip + written}");
        if (item.TopOption is { } top)
        {
            query.Append(CultureInfo.InvariantCulture, $"&$top={top - written}");
        }

        var link = new Uri(serviceRoot.AbsoluteUri + path + query);
        if (link.PathAndQuery.Length > options.MaxUrlLength)
        {
            throw ODataRequestException.BadRequest(
                $"$expand: a next link for '{path}' would be longer than {options.MaxUrlLength} characters; narrow the $expand.");
        }

        return link;
    }

    private static string Literal(IEdmStructuralProperty key, object? value)
    {
        var literal = ResourceWriter.Value(value) is ODataEnumValue member
            ? new ODataEnumValue(member.Value, key.Type.FullName())
            : value;
        return ODataUriUtils.ConvertToUriLiteral(literal, ODataVersion.V4);
    }

    private static string Escape(string text)
    {
        var escaped = new StringBuilder(text.Length);
        foreach (var b in Encoding.UTF8.GetBytes(text))
        {
            var c = (char)b;
            if (b < 0x80 && (char.IsAsciiLetterOrDigit(c) || SegmentSafe.Contains(c, StringComparison.Ordinal)))
            {
                escaped.Append(c);
            }
            else
            {
                escaped.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
            }
        }

        return escaped.ToString();
    }

    /// <summary>
    /// Rewrites a nested <c>$filter</c> or <c>$orderby</c> for a top-level option: <c>$this</c>, the expanded entity
    /// in a nested option, is not in scope at the top level, where the same entity is the clause's own implicit
    /// variable, which ODataLib writes without a prefix (<c>startswith($this/Number,'A')</c> becomes
    /// <c>startswith(Number,'A')</c>). A clause without <c>$this</c> is given back as it is. Only the nodes a nested
    /// option can hold once translated are rebuilt (<see cref="FilterTranslator"/>, <see cref="OrderByTranslator"/>);
    /// any other node is given back as it is.
    /// </summary>
    private static class ThisToIt
    {
        private const string This = "$this";

        /// <summary>
        /// Rewrites a nested <c>$filter</c>.
        /// </summary>
        /// <param name="filter">The filter, or <see langword="null"/>.</param>
        /// <returns>The filter with <c>$this</c> replaced by its implicit variable, or <see langword="null"/>.</returns>
        internal static FilterClause? Filter(FilterClause? filter)
        {
            if (filter is null || filter.RangeVariable is not ResourceRangeVariable it)
            {
                return filter;
            }

            var expression = (SingleValueNode)Rewrite(filter.Expression, it);
            return ReferenceEquals(expression, filter.Expression) ? filter : new FilterClause(expression, it);
        }

        /// <summary>
        /// Rewrites a nested <c>$orderby</c>, each of its clauses.
        /// </summary>
        /// <param name="clause">The first clause, or <see langword="null"/>.</param>
        /// <returns>The clauses with <c>$this</c> replaced by their implicit variable, or <see langword="null"/>.</returns>
        internal static OrderByClause? OrderBy(OrderByClause? clause)
        {
            if (clause is null || clause.RangeVariable is not ResourceRangeVariable it)
            {
                return clause;
            }

            var thenBy = OrderBy(clause.ThenBy);
            var expression = (SingleValueNode)Rewrite(clause.Expression, it);
            return ReferenceEquals(thenBy, clause.ThenBy) && ReferenceEquals(expression, clause.Expression)
                ? clause
                : new OrderByClause(thenBy, expression, clause.Direction, it);
        }

        private static QueryNode Rewrite(QueryNode node, ResourceRangeVariable it)
        {
            switch (node)
            {
                case ResourceRangeVariableReferenceNode variable when string.Equals(variable.Name, This, StringComparison.Ordinal):
                    return new ResourceRangeVariableReferenceNode(it.Name, it);
                case BinaryOperatorNode binary:
                {
                    var left = Single(binary.Left, it);
                    var right = Single(binary.Right, it);
                    return ReferenceEquals(left, binary.Left) && ReferenceEquals(right, binary.Right)
                        ? node
                        : new BinaryOperatorNode(binary.OperatorKind, left, right);
                }

                case UnaryOperatorNode unary:
                {
                    var operand = Single(unary.Operand, it);
                    return ReferenceEquals(operand, unary.Operand) ? node : new UnaryOperatorNode(unary.OperatorKind, operand);
                }

                case ConvertNode conversion:
                {
                    var source = Single(conversion.Source, it);
                    return ReferenceEquals(source, conversion.Source) ? node : new ConvertNode(source, conversion.TypeReference);
                }

                case SingleValuePropertyAccessNode property:
                {
                    var source = Single(property.Source, it);
                    return ReferenceEquals(source, property.Source) ? node : new SingleValuePropertyAccessNode(source, property.Property);
                }

                case SingleNavigationNode navigation when Rewrite(navigation.Source, it) is SingleResourceNode source && !ReferenceEquals(source, navigation.Source):
                    return new SingleNavigationNode(source, navigation.NavigationProperty, navigation.BindingPath);
                case CollectionNavigationNode navigation when Rewrite(navigation.Source, it) is SingleResourceNode source && !ReferenceEquals(source, navigation.Source):
                    return new CollectionNavigationNode(source, navigation.NavigationProperty, navigation.BindingPath);
                case SingleValueFunctionCallNode function:
                {
                    var parameters = function.Parameters.ToList();
                    var rewritten = parameters.Select(parameter => Rewrite(parameter, it)).ToList();
                    return parameters.SequenceEqual(rewritten, ReferenceEqualityComparer.Instance)
                        ? node
                        : new SingleValueFunctionCallNode(function.Name, rewritten, function.TypeReference);
                }

                case AnyNode any:
                    return Lambda(any, it, () => new AnyNode(any.RangeVariables, any.CurrentRangeVariable));
                case AllNode all:
                    return Lambda(all, it, () => new AllNode(all.RangeVariables, all.CurrentRangeVariable));
                default:
                    return node;
            }
        }

        private static SingleValueNode Single(SingleValueNode node, ResourceRangeVariable it)
            => (SingleValueNode)Rewrite(node, it);

        private static QueryNode Lambda(LambdaNode lambda, ResourceRangeVariable it, Func<LambdaNode> create)
        {
            var source = (CollectionNode)Rewrite(lambda.Source, it);
            var body = Single(lambda.Body, it);
            if (ReferenceEquals(source, lambda.Source) && ReferenceEquals(body, lambda.Body))
            {
                return lambda;
            }

            var rewritten = create();
            rewritten.Source = source;
            rewritten.Body = body;
            return rewritten;
        }
    }

    /// <summary>
    /// Reads one key property of an entity through its set's typed descriptor.
    /// </summary>
    private sealed class KeyValue(object entity, string property) : IODataSetVisitor<object?>
    {
        public object? Visit<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(ODataEntitySet<T> set)
            where T : class
            => (set.FindProperty(property)
                ?? throw new InvalidOperationException($"The key property '{property}' of '{set.Name}' has no descriptor.")).GetBoxed(entity);
    }
}
