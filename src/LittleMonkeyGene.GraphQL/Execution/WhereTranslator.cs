using System.Linq.Expressions;
using System.Reflection;
using HotChocolate.Language;
using HotChocolate.Types;

namespace LittleMonkeyGene;

/// <summary>
/// Translates the value of a <c>where</c> argument into a predicate made only of shapes the guard rewriter accepts:
/// property and navigation reads from the schema model's descriptors, literals as closure reads that become SQL
/// parameters, <see cref="string"/> methods, and <c>Enumerable.Any</c> and <c>Enumerable.All</c> with nested lambdas,
/// each with a parameter of its own. The predicate goes through <see cref="ApiQuery{T}.Where"/>, so the rewriter places
/// the filters and read authorization of every entity type it reaches inside it.
/// </summary>
/// <remarks>
/// <para>
/// The argument is walked twice. The first walk only counts, against <see cref="GraphQLApiOptions.MaxFilterDepth"/>,
/// <see cref="GraphQLApiOptions.MaxFilterNodes"/> and <see cref="GraphQLApiOptions.MaxFilterNavigations"/>, so that an
/// argument over a limit is refused before any expression is built or any hook runs. The second walk builds the
/// predicate and refuses, with a <see cref="GraphQLArgumentException"/> that names it, every value that has no
/// meaning: <c>eq: null</c> on a property that cannot be null, an ordering or string operation with <c>null</c>, and a
/// literal that does not fit its property.
/// </para>
/// <para>
/// Depth is counted in levels: an operation or a navigation in the root object is on level 1, and every element of
/// <c>and</c> or <c>or</c>, the filter of a reference, and the filter of <c>some</c>, <c>all</c> or <c>none</c> put
/// what they contain one level deeper. Nodes are every operation (<c>eq</c>, <c>contains</c>, a reference's
/// <c>eq</c>, ...; an empty operation object counts as one), every <c>and</c> and <c>or</c> and every element of
/// them, and every navigation. Navigations are every reference followed and
/// every <c>some</c>, <c>all</c> or <c>none</c>. An input field whose value is <c>null</c> is no condition and is not
/// counted, except <c>eq</c> and <c>neq</c>, for which <c>null</c> is the value compared with.
/// </para>
/// </remarks>
internal static class WhereTranslator
{
    /// <summary>
    /// The argument of a root list field that filters it.
    /// </summary>
    internal const string Argument = "where";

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

    // Enum ordering compares the underlying values; these are the underlying types an enum can have.
    private static readonly Dictionary<Type, Type> NullableUnderlying = new()
    {
        [typeof(byte)] = typeof(byte?),
        [typeof(sbyte)] = typeof(sbyte?),
        [typeof(short)] = typeof(short?),
        [typeof(ushort)] = typeof(ushort?),
        [typeof(int)] = typeof(int?),
        [typeof(uint)] = typeof(uint?),
        [typeof(long)] = typeof(long?),
        [typeof(ulong)] = typeof(ulong?),
    };

    // Hot Chocolate's scalars, by the names GraphQLNames gives, to read literals the way the schema validated them.
    private static readonly Dictionary<string, ILeafType> Scalars = new(StringComparer.Ordinal)
    {
        ["Int"] = new IntType(),
        ["Long"] = new LongType(),
        ["Short"] = new ShortType(),
        ["Byte"] = new ByteType(),
        ["Decimal"] = new DecimalType(),
        ["Float"] = new FloatType(),
        ["Boolean"] = new BooleanType(),
        ["String"] = new StringType(),
        ["UUID"] = new UuidType(),
        ["DateTime"] = new DateTimeType(),
        ["Date"] = new DateType(),
        ["LocalTime"] = new LocalTimeType(),
        ["TimeSpan"] = new DurationType(),
        ["Base64String"] = new Base64StringType(),
    };

    /// <summary>
    /// Translates a <c>where</c> argument.
    /// </summary>
    /// <typeparam name="T">The entity type of the list the argument filters.</typeparam>
    /// <param name="entity">The entity type in the schema model, of <typeparamref name="T"/>.</param>
    /// <param name="where">The argument's value, an object of the entity type's filter input, with variables substituted.</param>
    /// <param name="options">The adapter's options, whose limits apply.</param>
    /// <returns>The predicate.</returns>
    /// <exception cref="ArgumentException"><paramref name="entity"/> is not of <typeparamref name="T"/>.</exception>
    /// <exception cref="GraphQLArgumentException">
    /// The argument is over a limit, uses a value that has no meaning for its property, or is not an object.
    /// </exception>
    internal static Expression<Func<T, bool>> Translate<T>(GraphQLSchemaModel.Entity entity, IValueNode where, GraphQLApiOptions options)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(where);
        ArgumentNullException.ThrowIfNull(options);
        if (entity.ClrType != typeof(T))
        {
            throw new ArgumentException($"The entity type {entity.TypeName} is not {typeof(T).Name}.", nameof(entity));
        }

        if (where is not ObjectValueNode root)
        {
            throw new GraphQLArgumentException($"The argument '{Argument}' must be an object of {entity.FilterTypeName}.");
        }

        new Limits(options).Filter(entity, root, level: 1, reference: false);
        var parameter = Expression.Parameter(typeof(T), "e");
        return Expression.Lambda<Func<T, bool>>(Filter(entity, root, parameter, reference: false), parameter);
    }

    private static IEnumerable<ObjectValueNode> Elements(IValueNode value)
        => value switch
        {
            // Input coercion lets a single object stand for a list of one.
            ObjectValueNode single => [single],
            ListValueNode list => list.Items.OfType<ObjectValueNode>(),
            _ => [],
        };

    private static GraphQLArgumentException UnknownField(string typeName, string field)
        => new($"The argument '{Argument}' has a field '{field}' that {typeName} does not have.");

    /// <summary>
    /// Builds the condition of a filter object on an instance of its entity type: its fields combined with AND.
    /// </summary>
    private static Expression Filter(GraphQLSchemaModel.Entity entity, ObjectValueNode node, Expression instance, bool reference)
    {
        Expression? body = null;
        foreach (var field in node.Fields)
        {
            var name = field.Name.Value;
            var value = field.Value;
            Expression? condition;
            if (reference && name is Eq or Neq)
            {
                condition = ReferenceComparison(entity, name, value, instance);
            }
            else if (value is NullValueNode)
            {
                continue;
            }
            else if (name is And or Or)
            {
                condition = Logical(entity, name == And, value, instance);
            }
            else if (entity.Scalars.FirstOrDefault(s => s.FieldName == name) is { } scalar)
            {
                condition = Operations(entity, scalar, value, instance);
            }
            else if (entity.Navigations.FirstOrDefault(n => n.FieldName == name) is { } navigation)
            {
                condition = navigation.IsCollection
                    ? Quantifiers(navigation, value, instance)
                    : Filter(navigation.Target, Object(navigation.Target.ReferenceFilterTypeName, value), navigation.Descriptor.Access(instance), reference: true);
            }
            else
            {
                throw UnknownField(reference ? entity.ReferenceFilterTypeName : entity.FilterTypeName, name);
            }

            body = body is null ? condition : Expression.AndAlso(body, condition);
        }

        return body ?? Expression.Constant(true);
    }

    private static ObjectValueNode Object(string typeName, IValueNode value)
        => value as ObjectValueNode ?? throw new GraphQLArgumentException($"The argument '{Argument}' has a value for {typeName} that is not an object.");

    private static Expression Logical(GraphQLSchemaModel.Entity entity, bool and, IValueNode value, Expression instance)
    {
        Expression? body = null;
        foreach (var element in Elements(value))
        {
            var condition = Filter(entity, element, instance, reference: false);
            body = body is null ? condition : and ? Expression.AndAlso(body, condition) : Expression.OrElse(body, condition);
        }

        // AND of nothing is true; OR of nothing is false.
        return body ?? Expression.Constant(and);
    }

    /// <summary>
    /// Builds <c>eq</c> or <c>neq</c> on a reference: with <c>null</c>, a null check, which the rewriter turns into a
    /// check that reads a hidden reference as null; with a filter, that the reference is there and matches it, or not.
    /// </summary>
    private static Expression ReferenceComparison(GraphQLSchemaModel.Entity target, string name, IValueNode value, Expression reference)
    {
        // The guard accepts an entity only in a comparison with the null constant itself.
        var isNull = Expression.Equal(reference, Expression.Constant(null, reference.Type));
        if (value is NullValueNode)
        {
            return name == Eq ? isNull : Expression.Not(isNull);
        }

        var matches = Expression.AndAlso(
            Expression.NotEqual(reference, Expression.Constant(null, reference.Type)),
            Filter(target, Object(target.FilterTypeName, value), reference, reference: false));
        return name == Eq ? matches : Expression.Not(matches);
    }

    private static Expression Quantifiers(GraphQLSchemaModel.Navigation navigation, IValueNode value, Expression instance)
    {
        var target = navigation.Target;
        Expression? body = null;
        foreach (var field in Object(target.ListFilterTypeName, value).Fields)
        {
            if (field.Value is NullValueNode)
            {
                continue;
            }

            var filter = Object(target.FilterTypeName, field.Value);
            var source = navigation.Descriptor.Access(instance);

            // A new parameter for every lambda: the guard rewriter refuses a parameter bound by two lambdas.
            Func<ParameterExpression, Expression>? predicate = filter.Fields.Count == 0
                ? null
                : element => Filter(target, filter, element, reference: false);
            var condition = field.Name.Value switch
            {
                Some => navigation.Descriptor.Any(source, predicate),
                None => Expression.Not(navigation.Descriptor.Any(source, predicate)),
                All when predicate is null => Expression.Constant(true),
                All => navigation.Descriptor.All(source, predicate),
                var other => throw UnknownField(target.ListFilterTypeName, other),
            };
            body = body is null ? condition : Expression.AndAlso(body, condition);
        }

        return body ?? Expression.Constant(true);
    }

    private static Expression Operations(GraphQLSchemaModel.Entity entity, GraphQLSchemaModel.Scalar scalar, IValueNode value, Expression instance)
    {
        var typeName = GraphQLNames.OperationFilter(scalar.TypeName);
        var access = scalar.Descriptor.Access(instance);
        Expression? body = null;
        foreach (var field in Object(typeName, value).Fields)
        {
            var name = field.Name.Value;
            var literal = field.Value;
            Expression condition;
            switch (name)
            {
                case Eq or Neq:
                    if (literal is NullValueNode && !scalar.IsNullable)
                    {
                        throw new GraphQLArgumentException(
                            $"The property '{scalar.FieldName}' of {entity.TypeName} cannot be null, so '{name}: null' has no meaning.");
                    }

                    var operand = Literal(entity, scalar, literal);
                    condition = name == Eq ? Expression.Equal(access, operand) : Expression.NotEqual(access, operand);
                    break;
                case Gt or Gte or Lt or Lte when FilterInputFactory.HasOrder(scalar.TypeName):
                    condition = Order(entity, scalar, name, access, NotNull(entity, scalar, name, literal));
                    break;
                case Contains or StartsWith or EndsWith when access.Type == typeof(string):
                    var method = name switch
                    {
                        Contains => StringMethods.Contains,
                        StartsWith => StringMethods.StartsWith,
                        _ => StringMethods.EndsWith,
                    };
                    condition = Expression.Call(access, method, NotNull(entity, scalar, name, literal));
                    break;
                default:
                    throw UnknownField(typeName, name);
            }

            body = body is null ? condition : Expression.AndAlso(body, condition);
        }

        return body ?? Expression.Constant(true);
    }

    private static Expression NotNull(GraphQLSchemaModel.Entity entity, GraphQLSchemaModel.Scalar scalar, string operation, IValueNode literal)
        => literal is NullValueNode
            ? throw new GraphQLArgumentException(
                $"The operation '{operation}' on property '{scalar.FieldName}' of {entity.TypeName} cannot take null.")
            : Literal(entity, scalar, literal);

    private static Expression Order(GraphQLSchemaModel.Entity entity, GraphQLSchemaModel.Scalar scalar, string operation, Expression left, Expression right)
    {
        var type = operation switch
        {
            Gt => ExpressionType.GreaterThan,
            Gte => ExpressionType.GreaterThanOrEqual,
            Lt => ExpressionType.LessThan,
            _ => ExpressionType.LessThanOrEqual,
        };
        if (left.Type == typeof(string))
        {
            // string has no ordering operators: string.Compare(a, b) > 0, which EF translates to a > b.
            return Expression.MakeBinary(type, Expression.Call(StringMethods.Compare, left, right), StringMethods.Zero);
        }

        var underlying = Nullable.GetUnderlyingType(left.Type) ?? left.Type;
        if (underlying.IsEnum)
        {
            // Enums have no ordering operators either; their underlying values are ordered as the members are declared.
            var number = Enum.GetUnderlyingType(underlying);
            var target = underlying == left.Type ? number : NullableUnderlying[number];
            (left, right) = (Expression.Convert(left, target), Expression.Convert(right, target));
        }

        try
        {
            return Expression.MakeBinary(type, left, right);
        }
        catch (InvalidOperationException)
        {
            throw new GraphQLArgumentException(
                $"The operation '{operation}' is not supported on property '{scalar.FieldName}' of {entity.TypeName}, of type {scalar.TypeName}.");
        }
    }

    /// <summary>
    /// Reads a literal as its scalar or enum, and gives it as a parameter of the property's type through the
    /// property's descriptor.
    /// </summary>
    private static Expression Literal(GraphQLSchemaModel.Entity entity, GraphQLSchemaModel.Scalar scalar, IValueNode literal)
    {
        object? value;
        if (literal is NullValueNode)
        {
            value = null;
        }
        else if (scalar.Enum is { } enumType)
        {
            // By the schema's mapping of GraphQL value names to CLR members. A variable may arrive as a string.
            var name = literal switch
            {
                EnumValueNode e => e.Value,
                StringValueNode s => s.Value,
                _ => null,
            };
            value = enumType.Values.FirstOrDefault(v => v.Name == name).ClrName
                ?? throw new GraphQLArgumentException(
                    $"The value '{Excerpt.Of(literal.ToString())}' is not a value of {enumType.Name} for property '{scalar.FieldName}' of {entity.TypeName}.");
        }
        else if (Scalars.TryGetValue(scalar.TypeName, out var leaf))
        {
            try
            {
                value = leaf.CoerceInputLiteral(literal);
            }
            catch (LeafCoercionException)
            {
                throw new GraphQLArgumentException(
                    $"The value '{Excerpt.Of(literal.ToString())}' is not valid for property '{scalar.FieldName}' of {entity.TypeName}, of type {scalar.TypeName}.");
            }
        }
        else
        {
            throw new GraphQLArgumentException($"The property '{scalar.FieldName}' of {entity.TypeName} cannot be compared.");
        }

        return scalar.Descriptor.Literal(value);
    }

    /// <summary>
    /// The members of <see cref="string"/> the translator calls, closed by the compiler in C# expression templates rather
    /// than looked up by name.
    /// </summary>
    private static class StringMethods
    {
        internal static MethodInfo Contains { get; } = Method(s => s.Contains(string.Empty));

        internal static MethodInfo StartsWith { get; } = Method(s => s.StartsWith(string.Empty));

        internal static MethodInfo EndsWith { get; } = Method(s => s.EndsWith(string.Empty));

        internal static MethodInfo Compare { get; } = ((MethodCallExpression)((BinaryExpression)CompareTemplate.Body).Left).Method;

        // The compiler's 0 from the same template: the shape Entity Framework Core turns into a comparison of the strings.
        internal static Expression Zero { get; } = ((BinaryExpression)CompareTemplate.Body).Right;

        private static Expression<Func<string, string, bool>> CompareTemplate => (a, b) => string.Compare(a, b) > 0;

        private static MethodInfo Method(Expression<Func<string, bool>> template) => ((MethodCallExpression)template.Body).Method;
    }

    /// <summary>
    /// The first walk: counts levels, nodes and navigations, and refuses the argument at the first limit it passes.
    /// </summary>
    private sealed class Limits(GraphQLApiOptions options)
    {
        private int _nodes;
        private int _navigations;

        internal void Filter(GraphQLSchemaModel.Entity entity, ObjectValueNode node, int level, bool reference)
        {
            foreach (var field in node.Fields)
            {
                var name = field.Name.Value;
                var value = field.Value;
                if (reference && name is Eq or Neq)
                {
                    Node(level);
                    if (value is ObjectValueNode filter)
                    {
                        Filter(entity, filter, level + 1, reference: false);
                    }
                }
                else if (value is NullValueNode)
                {
                    continue;
                }
                else if (name is And or Or)
                {
                    Node(level);
                    foreach (var element in Elements(value))
                    {
                        // Every element is a node, so that empty elements cannot grow the predicate uncounted.
                        Node(level + 1);
                        Filter(entity, element, level + 1, reference: false);
                    }
                }
                else if (entity.Scalars.Any(s => s.FieldName == name))
                {
                    if (value is ObjectValueNode operations)
                    {
                        // An empty operation object is a condition too (true), and counts as one node.
                        for (var i = 0; i < Math.Max(operations.Fields.Count, 1); i++)
                        {
                            Node(level);
                        }
                    }
                }
                else if (entity.Navigations.FirstOrDefault(n => n.FieldName == name) is { } navigation)
                {
                    Navigation(navigation, value, level);
                }
                else
                {
                    throw UnknownField(reference ? entity.ReferenceFilterTypeName : entity.FilterTypeName, name);
                }
            }
        }

        private void Navigation(GraphQLSchemaModel.Navigation navigation, IValueNode value, int level)
        {
            if (!navigation.IsCollection)
            {
                Step(level);
                if (value is ObjectValueNode filter)
                {
                    Filter(navigation.Target, filter, level + 1, reference: true);
                }

                return;
            }

            if (value is not ObjectValueNode quantifiers)
            {
                return;
            }

            foreach (var quantifier in quantifiers.Fields)
            {
                if (quantifier.Value is ObjectValueNode filter)
                {
                    Step(level);
                    Filter(navigation.Target, filter, level + 1, reference: false);
                }
            }
        }

        private void Step(int level)
        {
            Node(level);

            // Each navigation is a join or a subquery in SQL; a long chain stays under the node limit but over a
            // provider's join limit.
            if (++_navigations > options.MaxFilterNavigations)
            {
                throw new GraphQLArgumentException(
                    $"The argument '{Argument}' follows more than {options.MaxFilterNavigations} navigations, the most allowed.");
            }
        }

        private void Node(int level)
        {
            if (level > options.MaxFilterDepth)
            {
                throw new GraphQLArgumentException(
                    $"The argument '{Argument}' is nested more than {options.MaxFilterDepth} levels deep, the most allowed.");
            }

            if (++_nodes > options.MaxFilterNodes)
            {
                throw new GraphQLArgumentException(
                    $"The argument '{Argument}' has more than {options.MaxFilterNodes} nodes, the most allowed.");
            }
        }
    }
}
