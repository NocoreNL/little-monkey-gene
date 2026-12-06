using System.Globalization;
using System.Linq.Expressions;
using Microsoft.OData.Edm;
using Microsoft.OData.UriParser;

namespace LittleMonkeyGene;

/// <summary>
/// Translates a parsed <c>$filter</c> into a predicate made only of shapes the guard rewriter accepts: property and
/// navigation reads from the descriptors' templates, literals as closure reads that become SQL parameters,
/// <see cref="string"/> methods, <c>Enumerable.Any</c> and <c>Enumerable.All</c> with nested lambdas, and conversions
/// without methods. Every construct it does not support is refused with an <see cref="ODataRequestException"/>
/// that names it.
/// </summary>
internal static class FilterTranslator
{
    /// <summary>
    /// Translates a filter, with the default limit on its number of nodes.
    /// </summary>
    /// <typeparam name="T">The entity type of the set the filter applies to.</typeparam>
    /// <param name="filter">The parsed filter.</param>
    /// <param name="set">The entity set the filter applies to.</param>
    /// <param name="schema">The schema the filter was parsed against.</param>
    /// <returns>The predicate.</returns>
    /// <exception cref="ODataRequestException">The filter uses a construct that is not supported, or is too large.</exception>
    internal static Expression<Func<T, bool>> Translate<T>(FilterClause filter, ODataEntitySet<T> set, ODataSchema schema)
        where T : class
        => Translate(filter, set, schema, new ODataOptions().MaxFilterNodeCount);

    /// <summary>
    /// Translates a filter, with the default limit on its navigations.
    /// </summary>
    /// <typeparam name="T">The entity type of the set the filter applies to.</typeparam>
    /// <param name="filter">The parsed filter.</param>
    /// <param name="set">The entity set the filter applies to.</param>
    /// <param name="schema">The schema the filter was parsed against.</param>
    /// <param name="maxNodeCount">The most semantic nodes the filter may have.</param>
    /// <returns>The predicate.</returns>
    /// <exception cref="ODataRequestException">The filter uses a construct that is not supported, or is too large.</exception>
    internal static Expression<Func<T, bool>> Translate<T>(FilterClause filter, ODataEntitySet<T> set, ODataSchema schema, int maxNodeCount)
        where T : class
        => Translate(filter, set, schema, maxNodeCount, new ODataOptions().MaxFilterNavigationCount);

    /// <summary>
    /// Translates a filter with its own budget of navigations.
    /// </summary>
    /// <typeparam name="T">The entity type of the set the filter applies to.</typeparam>
    /// <param name="filter">The parsed filter.</param>
    /// <param name="set">The entity set the filter applies to.</param>
    /// <param name="schema">The schema the filter was parsed against.</param>
    /// <param name="maxNodeCount">The most semantic nodes the filter may have.</param>
    /// <param name="maxNavigationCount">The most navigations (single-valued, and <c>any</c> or <c>all</c> over a collection) the filter may have.</param>
    /// <returns>The predicate.</returns>
    /// <exception cref="ODataRequestException">The filter uses a construct that is not supported, or is too large.</exception>
    internal static Expression<Func<T, bool>> Translate<T>(
        FilterClause filter,
        ODataEntitySet<T> set,
        ODataSchema schema,
        int maxNodeCount,
        int maxNavigationCount)
        where T : class
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxNavigationCount);
        return Translate(filter, set, schema, maxNodeCount, new FilterBudget(maxNavigationCount), nested: false);
    }

    /// <summary>
    /// Translates a filter, spending the navigations it uses from a budget that the request's other filters draw from too.
    /// </summary>
    /// <typeparam name="T">The entity type of the set the filter applies to.</typeparam>
    /// <param name="filter">The parsed filter.</param>
    /// <param name="set">The entity set the filter applies to.</param>
    /// <param name="schema">The schema the filter was parsed against.</param>
    /// <param name="maxNodeCount">The most semantic nodes the filter may have.</param>
    /// <param name="budget">The navigations (single-valued, and <c>any</c> or <c>all</c> over a collection) the request's filters may still use.</param>
    /// <param name="nested">
    /// Whether the filter is the nested <c>$filter</c> of an expansion. Its <c>$it</c> is then the entity the request
    /// started from, which is refused; the expanded entity is its <c>$this</c>, or a property named without a prefix.
    /// </param>
    /// <returns>The predicate.</returns>
    /// <exception cref="ODataRequestException">The filter uses a construct that is not supported, or is too large.</exception>
    internal static Expression<Func<T, bool>> Translate<T>(
        FilterClause filter,
        ODataEntitySet<T> set,
        ODataSchema schema,
        int maxNodeCount,
        FilterBudget budget,
        bool nested)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(budget);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxNodeCount);
        if (schema.FindSet(typeof(T)) != set)
        {
            throw new ArgumentException($"The entity set '{set.Name}' is not part of the schema.", nameof(set));
        }

        var parameter = Expression.Parameter(typeof(T), filter.RangeVariable.Name);
        var translation = new Translation(schema, maxNodeCount, budget, nested ? filter.RangeVariable : null);
        var body = translation.Bound(filter.RangeVariable.Name, parameter, filter.Expression);
        return Expression.Lambda<Func<T, bool>>(body, parameter);
    }

    private static ODataRequestException Unsupported(string what) => ODataRequestException.BadRequest($"$filter: {what} is not supported.");

    private static bool CannotBeNull(Type type) => type.IsValueType && Nullable.GetUnderlyingType(type) is null;

    private static double AsDouble(ConstantNode constant)
    {
        // A literal may carry a type suffix (1.5f, 1.5d, 1.5m); without one it is the number as written.
        var text = constant.LiteralText?.TrimEnd('f', 'F', 'd', 'D', 'm', 'M');
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : System.Convert.ToDouble(constant.Value, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// One translation: the range variables in scope and the numbers of nodes and navigations visited so far.
    /// </summary>
    private sealed class Translation(ODataSchema schema, int maxNodeCount, FilterBudget budget, RangeVariable? nestedVariable)
    {
        private readonly Dictionary<string, ParameterExpression> _variables = new(StringComparer.Ordinal);
        private int _nodes;

        /// <summary>
        /// Translates a condition with a range variable bound to a parameter.
        /// </summary>
        internal Expression Bound(string variable, ParameterExpression parameter, SingleValueNode condition)
        {
            if (!_variables.TryAdd(variable, parameter))
            {
                throw Unsupported($"reusing the range variable name '{variable}'");
            }

            try
            {
                return Condition(condition);
            }
            finally
            {
                _variables.Remove(variable);
            }
        }

        private static SingleValueNode Peel(SingleValueNode node)
        {
            while (node is ConvertNode conversion)
            {
                node = conversion.Source;
            }

            return node;
        }

        private static Expression Compare(BinaryOperatorKind kind, Expression left, Expression right)
        {
            if (left.Type != right.Type)
            {
                if (Nullable.GetUnderlyingType(left.Type) == right.Type)
                {
                    right = Expression.Convert(right, left.Type);
                }
                else if (Nullable.GetUnderlyingType(right.Type) == left.Type)
                {
                    left = Expression.Convert(left, right.Type);
                }
                else
                {
                    throw Unsupported($"a comparison of {TypeNames.Of(left.Type)} with {TypeNames.Of(right.Type)}");
                }
            }

            var expressionType = kind switch
            {
                BinaryOperatorKind.Equal => ExpressionType.Equal,
                BinaryOperatorKind.NotEqual => ExpressionType.NotEqual,
                BinaryOperatorKind.GreaterThan => ExpressionType.GreaterThan,
                BinaryOperatorKind.GreaterThanOrEqual => ExpressionType.GreaterThanOrEqual,
                BinaryOperatorKind.LessThan => ExpressionType.LessThan,
                _ => ExpressionType.LessThanOrEqual,
            };
            if (expressionType is ExpressionType.Equal or ExpressionType.NotEqual)
            {
                return Expression.MakeBinary(expressionType, left, right);
            }

            // Booleans and GUIDs have no ordering in OData; refused here although ValueComparison could order them.
            var underlying = Nullable.GetUnderlyingType(left.Type) ?? left.Type;
            if (underlying == typeof(bool) || underlying == typeof(Guid))
            {
                throw Unsupported($"the operator {kind} on {TypeNames.Of(left.Type)}");
            }

            try
            {
                return ValueComparison.Make(expressionType, left, right);
            }
            catch (InvalidOperationException)
            {
                throw Unsupported($"the operator {kind} on {TypeNames.Of(left.Type)}");
            }
        }

        private static Expression Constant(ConstantNode node)
            => node.TypeReference is IEdmPrimitiveTypeReference type && node.Value is not null
                ? ODataLiterals.ForPrimitive(node.Value, type)
                : throw Unsupported($"the literal '{node.LiteralText}' outside a comparison with a property");

        private Expression Condition(SingleValueNode node)
        {
            var condition = Value(node);
            return condition.Type == typeof(bool)
                ? condition
                : throw Unsupported($"a condition of type {TypeNames.Of(condition.Type)}");
        }

        private Expression Value(SingleValueNode node)
        {
            Count();
            return node switch
            {
                BinaryOperatorNode binary => Binary(binary),
                UnaryOperatorNode { OperatorKind: UnaryOperatorKind.Not } not => Expression.Not(Condition(not.Operand)),
                UnaryOperatorNode unary => throw Unsupported($"the operator {unary.OperatorKind}"),
                ConvertNode conversion => Convert(conversion),
                ConstantNode constant => Constant(constant),
                SingleValuePropertyAccessNode property => Property(property).Access,
                SingleNavigationNode navigation => Navigate(navigation),
                ResourceRangeVariableReferenceNode variable => Variable(variable.RangeVariable),
                NonResourceRangeVariableReferenceNode variable => Variable(variable.RangeVariable),
                SingleValueFunctionCallNode function => Function(function),
                AnyNode any => Quantifier(any, all: false),
                AllNode all => Quantifier(all, all: true),
                _ => throw Unsupported(node.Kind.ToString()),
            };
        }

        private void Count()
        {
            if (++_nodes > maxNodeCount)
            {
                throw ODataRequestException.BadRequest($"$filter: the expression has more than {maxNodeCount} nodes.");
            }
        }

        private void CountNavigation()
        {
            // Each navigation is a join in SQL; a long chain stays under the node limit but over a provider's join limit.
            budget.Spend(1);
        }

        private Expression Navigate(SingleNavigationNode navigation)
        {
            CountNavigation();
            return Member(Value(navigation.Source), navigation.NavigationProperty.Name);
        }

        private SingleValueNode Strip(SingleValueNode node)
        {
            while (node is ConvertNode conversion)
            {
                Count();
                node = conversion.Source;
            }

            return node;
        }

        private Expression Binary(BinaryOperatorNode node)
        {
            switch (node.OperatorKind)
            {
                case BinaryOperatorKind.And:
                    return Expression.AndAlso(Condition(node.Left), Condition(node.Right));
                case BinaryOperatorKind.Or:
                    return Expression.OrElse(Condition(node.Left), Condition(node.Right));
                case BinaryOperatorKind.Equal:
                case BinaryOperatorKind.NotEqual:
                case BinaryOperatorKind.GreaterThan:
                case BinaryOperatorKind.GreaterThanOrEqual:
                case BinaryOperatorKind.LessThan:
                case BinaryOperatorKind.LessThanOrEqual:
                    return Comparison(node);
                default:
                    throw Unsupported($"the operator {node.OperatorKind}");
            }
        }

        private Expression Comparison(BinaryOperatorNode node)
        {
            var leftIsLiteral = Peel(node.Left) is ConstantNode;
            var rightIsLiteral = Peel(node.Right) is ConstantNode;
            if (leftIsLiteral && rightIsLiteral)
            {
                throw Unsupported("a comparison of two literals");
            }

            if (!leftIsLiteral && !rightIsLiteral)
            {
                return Compare(node.OperatorKind, Value(node.Left), Value(node.Right));
            }

            var literal = leftIsLiteral
                ? Literal(node.OperatorKind, node.Left, node.Right, out var value)
                : Literal(node.OperatorKind, node.Right, node.Left, out value);
            if (literal is null)
            {
                // null compared with a value that cannot be null: never equal, and never ordered.
                return Literals.Of(node.OperatorKind == BinaryOperatorKind.NotEqual);
            }

            return leftIsLiteral ? Compare(node.OperatorKind, literal, value) : Compare(node.OperatorKind, value, literal);
        }

        /// <summary>
        /// Translates the two sides of a comparison with a literal. A literal compared with a property takes the
        /// property's type, so that enums and nullable types match; any other literal takes its EDM type.
        /// </summary>
        /// <param name="kind">The comparison operator.</param>
        /// <param name="literalNode">The literal side, possibly wrapped in conversions.</param>
        /// <param name="valueNode">The other side.</param>
        /// <param name="value">The translation of the other side.</param>
        /// <returns>The literal, or <see langword="null"/> when it is <c>null</c> and the other side cannot be null.</returns>
        private Expression? Literal(BinaryOperatorKind kind, SingleValueNode literalNode, SingleValueNode valueNode, out Expression value)
        {
            var constant = (ConstantNode)Strip(literalNode);
            Count();
            if (Peel(valueNode) is SingleValuePropertyAccessNode propertyNode)
            {
                Strip(valueNode);
                Count();
                var property = Property(propertyNode);
                value = property.Access;
                if (constant.Value is float or double or decimal && (value.Type == typeof(float) || value.Type == typeof(float?)))
                {
                    // OData promotes Edm.Single to Edm.Double; narrowing the literal to float instead would make
                    // 0.1 equal to a stored 0.1f and not less than it. ODataLib may already have narrowed the
                    // value, so the literal's own text is read as a double.
                    var nullable = value.Type == typeof(float?);
                    value = Expression.Convert(value, nullable ? typeof(double?) : typeof(double));
                    return ODataLiterals.ForPrimitive(AsDouble(constant), EdmCoreModel.Instance.GetPrimitive(EdmPrimitiveTypeKind.Double, nullable));
                }

                if (constant.Value is not null || !CannotBeNull(value.Type))
                {
                    return property.Descriptor.Literal(constant.Value);
                }

                if (propertyNode.Source is SingleNavigationNode && kind is BinaryOperatorKind.Equal or BinaryOperatorKind.NotEqual)
                {
                    // A member that cannot be null is null exactly when the reference that holds it is missing (or
                    // hidden), so Category/Id eq null is Category eq null.
                    value = property.Instance;
                    return Expression.Constant(null, value.Type);
                }

                return null;
            }

            value = Value(valueNode);
            if (constant.Value is not null)
            {
                return literalNode.TypeReference is IEdmPrimitiveTypeReference primitive
                    ? ODataLiterals.ForPrimitive(constant.Value, primitive)
                    : throw Unsupported($"a literal of type {literalNode.TypeReference?.FullName()} here");
            }

            if (CannotBeNull(value.Type))
            {
                return null;
            }

            // The guard accepts an entity only in a comparison with the null constant itself.
            return schema.FindSet(value.Type) is not null
                ? Expression.Constant(null, value.Type)
                : valueNode.TypeReference is IEdmPrimitiveTypeReference type
                    ? ODataLiterals.ForPrimitive(null, EdmCoreModel.Instance.GetPrimitive(type.PrimitiveKind(), isNullable: true))
                    : throw Unsupported($"a comparison of {TypeNames.Of(value.Type)} with null");
        }

        private Expression Convert(ConvertNode node)
        {
            var source = Value(node.Source);
            switch (node.TypeReference)
            {
                case IEdmPrimitiveTypeReference primitive:
                    // Only a change of kind becomes a conversion, keeping the source's nullability. A promotion to
                    // nullable, which the parser makes for the operands of and, or and comparisons, is left out: a
                    // comparison matches nullability itself, and a condition stays a bool.
                    var target = ODataLiterals.ClrType(
                        EdmCoreModel.Instance.GetPrimitive(primitive.PrimitiveKind(), isNullable: !CannotBeNull(source.Type)));
                    try
                    {
                        return source.Type == target ? source : Expression.Convert(source, target);
                    }
                    catch (InvalidOperationException)
                    {
                        throw Unsupported($"a conversion of {TypeNames.Of(source.Type)} to {primitive.FullName()}");
                    }

                case IEdmEnumTypeReference when (Nullable.GetUnderlyingType(source.Type) ?? source.Type).IsEnum:
                    // A promotion to nullable, as above.
                    return source;
                default:
                    throw Unsupported($"a conversion to {node.TypeReference?.FullName()}");
            }
        }

        private (Expression Access, Expression Instance, IPropertyDescriptor Descriptor) Property(SingleValuePropertyAccessNode node)
        {
            var instance = Value(node.Source);
            var name = node.Property.Name;
            var set = SetOf(instance);
            var descriptor = schema.Property(set, name) ?? throw Unsupported($"the member '{name}' of {set.Name}");
            return (descriptor.Access(instance), instance, descriptor);
        }

        private Expression Member(Expression instance, string name)
        {
            var set = SetOf(instance);
            return schema.Property(set, name)?.Access(instance)
                ?? schema.Navigation(set, name)?.Access(instance)
                ?? throw Unsupported($"the member '{name}' of {set.Name}");
        }

        private ODataEntitySet SetOf(Expression instance)
            => schema.FindSet(instance.Type) ?? throw Unsupported($"a member of {instance.Type.Name}, which has no entity set,");

        private ParameterExpression Variable(RangeVariable variable)
        {
            var name = variable.Name;
            if (nestedVariable is not null)
            {
                // A nested filter's implicit variable is named $it, as is the request's outer entity ($it/Number), which
                // ODataLib binds to a variable of its own: told apart by identity, never by name.
                if (ReferenceEquals(variable, nestedVariable) || string.Equals(name, "$this", StringComparison.Ordinal))
                {
                    return _variables[nestedVariable.Name];
                }

                if (string.Equals(name, nestedVariable.Name, StringComparison.Ordinal))
                {
                    throw ODataRequestException.BadRequest(
                        "$expand: $it in a nested $filter is the entity the request started from, which is not supported; use $this, or a property name without a prefix, for the expanded entity.");
                }
            }

            return _variables.TryGetValue(name, out var parameter) ? parameter : throw Unsupported($"the range variable '{name}'");
        }

        private Expression Function(SingleValueFunctionCallNode node)
        {
            var arguments = node.Parameters.ToList();
            return (node.Name, arguments.Count) switch
            {
                ("contains", 2) => Expression.Call(Text(arguments[0]), StringMethods.Contains, Text(arguments[1])),
                ("startswith", 2) => Expression.Call(Text(arguments[0]), StringMethods.StartsWith, Text(arguments[1])),
                ("endswith", 2) => Expression.Call(Text(arguments[0]), StringMethods.EndsWith, Text(arguments[1])),
                ("tolower", 1) => Expression.Call(Text(arguments[0]), StringMethods.ToLower),
                ("toupper", 1) => Expression.Call(Text(arguments[0]), StringMethods.ToUpper),
                ("length", 1) => Expression.MakeMemberAccess(Text(arguments[0]), StringMethods.Length),
                _ => throw Unsupported($"the function '{node.Name}' with {arguments.Count} arguments"),
            };
        }

        private Expression Text(QueryNode argument)
        {
            var value = argument is SingleValueNode single ? Value(single) : throw Unsupported($"the argument {argument.Kind}");
            return value.Type == typeof(string) ? value : throw Unsupported($"an argument of type {TypeNames.Of(value.Type)}");
        }

        private Expression Quantifier(LambdaNode node, bool all)
        {
            if (node.Source is not CollectionNavigationNode source)
            {
                throw Unsupported($"{(all ? "all" : "any")} over {node.Source.Kind}");
            }

            Count();
            CountNavigation();
            var instance = Value(source.Source);
            var name = source.NavigationProperty.Name;
            var set = SetOf(instance);
            var navigation = schema.Navigation(set, name) ?? throw Unsupported($"the member '{name}' of {set.Name}");
            var collection = navigation.Access(instance);
            if (node.CurrentRangeVariable is not { } variable)
            {
                return all ? throw Unsupported("all without a lambda") : navigation.Any(collection, body: null);
            }

            Expression Body(ParameterExpression element) => Bound(variable.Name, element, node.Body);
            return all ? navigation.All(collection, Body) : navigation.Any(collection, Body);
        }
    }
}
