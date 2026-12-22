using System.Diagnostics;
using System.Linq.Expressions;
using HotChocolate.Language;
using HotChocolate.Types;
using static LittleMonkeyGene.GraphQLArguments;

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
/// The argument is walked twice. The first walk only counts, against <see cref="GraphQLOptions.MaxFilterDepth"/>,
/// <see cref="GraphQLOptions.MaxFilterNodes"/> and <see cref="GraphQLOptions.MaxFilterNavigations"/>, so that an
/// argument over a limit is refused before any expression is built or any hook runs. The second walk builds the
/// predicate and refuses, with a <see cref="GraphQLBadRequestException"/> that names it, every value that has no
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
    /// Translates a <c>where</c> argument.
    /// </summary>
    /// <typeparam name="T">The entity type of the list the argument filters.</typeparam>
    /// <param name="entity">The entity type in the schema model, of <typeparamref name="T"/>.</param>
    /// <param name="where">The argument's value, an object of the entity type's filter input, with variables substituted.</param>
    /// <param name="options">The adapter's options, whose limits apply.</param>
    /// <returns>The predicate.</returns>
    /// <exception cref="ArgumentException"><paramref name="entity"/> is not of <typeparamref name="T"/>.</exception>
    /// <exception cref="GraphQLBadRequestException">
    /// The argument is over a limit, uses a value that has no meaning for its property, or is not an object.
    /// </exception>
    internal static Expression<Func<T, bool>> Translate<T>(GraphQLSchemaModel.Entity entity, IValueNode where, GraphQLOptions options)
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
            throw new GraphQLBadRequestException($"The argument '{Where}' must be an object of {entity.FilterTypeName}.");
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

    /// <summary>
    /// Classifies one field of a filter object, for the walk that counts and the walk that builds alike.
    /// </summary>
    private static FilterStep Classify(GraphQLSchemaModel.Entity entity, string name, IValueNode value, bool reference)
    {
        if (reference && name is Eq or Neq)
        {
            return new FilterStep.ReferenceCompare();
        }

        if (value is NullValueNode)
        {
            return new FilterStep.Skip();
        }

        if (name is And or Or)
        {
            return new FilterStep.Logical(name == And);
        }

        if (entity.ScalarByField(name) is { } scalar)
        {
            return new FilterStep.Scalar(scalar);
        }

        if (entity.NavigationByField(name) is { } navigation)
        {
            return new FilterStep.Navigation(navigation);
        }

        return new FilterStep.Unknown(reference ? entity.ReferenceFilterTypeName : entity.FilterTypeName);
    }

    private static GraphQLBadRequestException UnknownField(string typeName, string field)
        => new($"The argument '{Where}' has a field '{field}' that {typeName} does not have.");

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
            Expression condition;
            switch (Classify(entity, name, value, reference))
            {
                case FilterStep.ReferenceCompare:
                    condition = ReferenceComparison(entity, name, value, instance);
                    break;
                case FilterStep.Skip:
                    continue;
                case FilterStep.Logical logical:
                    condition = Logical(entity, logical.And, value, instance);
                    break;
                case FilterStep.Scalar scalar:
                    condition = Operations(entity, scalar.Property, value, instance);
                    break;
                case FilterStep.Navigation step:
                    var navigation = step.Member;
                    condition = navigation.IsCollection
                        ? Quantifiers(navigation, value, instance)
                        : Filter(navigation.Target, Object(navigation.Target.ReferenceFilterTypeName, value), navigation.Descriptor.Access(instance), reference: true);
                    break;
                case FilterStep.Unknown unknown:
                    throw UnknownField(unknown.TypeName, name);
                default:
                    throw new InvalidOperationException("Unreachable filter step.");
            }

            body = body is null ? condition : Expression.AndAlso(body, condition);
        }

        return body ?? Expression.Constant(true);
    }

    private static ObjectValueNode Object(string typeName, IValueNode value)
        => value as ObjectValueNode ?? throw new GraphQLBadRequestException($"The argument '{Where}' has a value for {typeName} that is not an object.");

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
            if (!FilterOperators.Offers(scalar.TypeName, name))
            {
                throw UnknownField(typeName, name);
            }

            switch (name)
            {
                case Eq or Neq:
                    if (literal is NullValueNode && !scalar.IsNullable)
                    {
                        throw new GraphQLBadRequestException(
                            $"The property '{scalar.FieldName}' of {entity.TypeName} cannot be null, so '{name}: null' has no meaning.");
                    }

                    var operand = Literal(entity, scalar, literal);
                    condition = name == Eq ? Expression.Equal(access, operand) : Expression.NotEqual(access, operand);
                    break;
                case Gt or Gte or Lt or Lte:
                    condition = Order(entity, scalar, name, access, NotNull(entity, scalar, name, literal));
                    break;
                case Contains or StartsWith or EndsWith:
                    var method = name switch
                    {
                        Contains => StringMethods.Contains,
                        StartsWith => StringMethods.StartsWith,
                        _ => StringMethods.EndsWith,
                    };
                    condition = Expression.Call(access, method, NotNull(entity, scalar, name, literal));
                    break;
                default:
                    // Offers has refused every name the cases above do not take.
                    throw new UnreachableException();
            }

            body = body is null ? condition : Expression.AndAlso(body, condition);
        }

        return body ?? Expression.Constant(true);
    }

    private static Expression NotNull(GraphQLSchemaModel.Entity entity, GraphQLSchemaModel.Scalar scalar, string operation, IValueNode literal)
        => literal is NullValueNode
            ? throw new GraphQLBadRequestException(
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
        try
        {
            return ValueComparison.Make(type, left, right);
        }
        catch (InvalidOperationException)
        {
            throw new GraphQLBadRequestException(
                $"The operation '{operation}' is not supported on property '{scalar.FieldName}' of {entity.TypeName}, of type {scalar.TypeName}.");
        }
    }

    /// <summary>
    /// Reads a literal as its scalar or enum, and gives it as a parameter of the property's type through the
    /// property's descriptor.
    /// </summary>
    private static Expression Literal(GraphQLSchemaModel.Entity entity, GraphQLSchemaModel.Scalar scalar, IValueNode literal)
        => scalar.Descriptor.Literal(InputLiterals.Read(entity, scalar, literal));

    /// <summary>
    /// The first walk: counts levels, nodes and navigations, and refuses the argument at the first limit it passes.
    /// </summary>
    private sealed class Limits(GraphQLOptions options)
    {
        private int _nodes;
        private int _navigations;

        internal void Filter(GraphQLSchemaModel.Entity entity, ObjectValueNode node, int level, bool reference)
        {
            foreach (var field in node.Fields)
            {
                var name = field.Name.Value;
                var value = field.Value;
                switch (Classify(entity, name, value, reference))
                {
                    case FilterStep.ReferenceCompare:
                        Node(level);
                        if (value is ObjectValueNode filter)
                        {
                            Filter(entity, filter, level + 1, reference: false);
                        }

                        break;
                    case FilterStep.Skip:
                        continue;
                    case FilterStep.Logical:
                        Node(level);
                        foreach (var element in Elements(value))
                        {
                            // Every element is a node, so that empty elements cannot grow the predicate uncounted.
                            Node(level + 1);
                            Filter(entity, element, level + 1, reference: false);
                        }

                        break;
                    case FilterStep.Scalar:
                        if (value is ObjectValueNode operations)
                        {
                            // An empty operation object is a condition too (true), and counts as one node.
                            for (var i = 0; i < Math.Max(operations.Fields.Count, 1); i++)
                            {
                                Node(level);
                            }
                        }

                        break;
                    case FilterStep.Navigation step:
                        Navigation(step.Member, value, level);
                        break;
                    case FilterStep.Unknown unknown:
                        throw UnknownField(unknown.TypeName, name);
                    default:
                        throw new InvalidOperationException("Unreachable filter step.");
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
                throw new GraphQLBadRequestException(
                    $"The argument '{Where}' follows more than {options.MaxFilterNavigations} navigations, the most allowed.");
            }
        }

        private void Node(int level)
        {
            if (level > options.MaxFilterDepth)
            {
                throw new GraphQLBadRequestException(
                    $"The argument '{Where}' is nested more than {options.MaxFilterDepth} levels deep, the most allowed.");
            }

            if (++_nodes > options.MaxFilterNodes)
            {
                throw new GraphQLBadRequestException(
                    $"The argument '{Where}' has more than {options.MaxFilterNodes} nodes, the most allowed.");
            }
        }
    }
}
