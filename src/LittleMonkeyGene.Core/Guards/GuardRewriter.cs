using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// Secures lambdas written by callers, such as the predicates of <c>Where</c> and the keys of <c>OrderBy</c>.
/// Analysis checks a lambda against <see cref="LambdaGrammar"/> and lists the entity occurrences it reaches; the
/// rewrite (in GuardRewriter.Rewrite.cs) places filters inside it. Both fail closed: every shape they do not recognise
/// throws <see cref="NotSupportedException"/>.
/// </summary>
internal static partial class GuardRewriter
{
    /// <summary>
    /// Checks a lambda against the grammar and lists the entities it reaches through navigations.
    /// </summary>
    /// <param name="lambda">The caller's lambda. Its first parameter is the root entity.</param>
    /// <param name="basePath">The place of the root entity in the request.</param>
    /// <param name="model">The hook table, which says which navigations are registered.</param>
    /// <param name="index">The index of the Entity Framework Core model.</param>
    /// <returns>The distinct occurrences reached through navigations, in the order they appear; the root is not included.</returns>
    /// <exception cref="NotSupportedException">The lambda contains an expression the grammar does not accept.</exception>
    internal static IReadOnlyList<Occurrence> Analyse(
        LambdaExpression lambda,
        IReadOnlyList<NavigationHop> basePath,
        ApiModel model,
        EntityModelIndex index)
    {
        ArgumentNullException.ThrowIfNull(lambda);
        ArgumentNullException.ThrowIfNull(basePath);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(index);
        var analyser = new Analyser(model, index);
        analyser.AnalyseRoot(lambda, basePath);
        return analyser.Occurrences;
    }

    /// <summary>
    /// Checks an ordering key against the grammar, checks that it orders by a single value, and lists the entities it
    /// reaches through navigations.
    /// </summary>
    /// <param name="key">The caller's key. Its first parameter is the root entity.</param>
    /// <param name="basePath">The place of the root entity in the request.</param>
    /// <param name="model">The hook table, which says which navigations are registered.</param>
    /// <param name="index">The index of the Entity Framework Core model.</param>
    /// <returns>The distinct occurrences reached through navigations, in the order they appear; the root is not included.</returns>
    /// <exception cref="NotSupportedException">
    /// The lambda contains an expression the grammar does not accept, or its body is an entity or a sequence rather than a single value.
    /// </exception>
    internal static IReadOnlyList<Occurrence> AnalyseKey(
        LambdaExpression key,
        IReadOnlyList<NavigationHop> basePath,
        ApiModel model,
        EntityModelIndex index)
    {
        var occurrences = Analyse(key, basePath, model, index);
        ThrowIfNotSingleValue(key, KeyBody(key, index), index);
        return occurrences;
    }

    /// <summary>
    /// Takes a top-level conversion (boxing to object, widening to an interface) off a key's body: a conversion inside
    /// the guard's condition does not translate, so <see cref="GuardedKey.KeyBody"/> puts it back around the whole condition.
    /// </summary>
    private static Expression KeyBody(LambdaExpression key, EntityModelIndex index)
        => key.Body is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked, Method: null } conversion
            && !LambdaGrammar.ReachesEntityData(conversion.Operand.Type, index)
                ? conversion.Operand
                : key.Body;

    /// <summary>
    /// Refuses a key whose body is an entity (a parameter or a navigation) or a sequence of values, which the analysis
    /// accepts elsewhere: as a key either would order by something other than a single value, which the guard cannot
    /// rank safely.
    /// </summary>
    private static void ThrowIfNotSingleValue(LambdaExpression key, Expression body, EntityModelIndex index)
    {
        foreach (var type in new[] { key.Body.Type, body.Type })
        {
            if (LambdaGrammar.ReachesEntityData(type, index)
                || (type != typeof(string) && typeof(System.Collections.IEnumerable).IsAssignableFrom(type)))
            {
                throw Unsupported(key.Body, "an ordering key must be a single value, not an entity or a sequence");
            }
        }
    }

    private static NotSupportedException Unsupported(Expression node, string reason)
        => new($"'{node}' is not supported in a lambda passed to the API: {reason}.");

    /// <summary>
    /// Decides whether an expression is the <see langword="null"/> constant, the only value an entity may be compared with.
    /// </summary>
    private static bool IsNull(Expression expression) => expression is ConstantExpression { Value: null };

    /// <summary>
    /// Walks one lambda. Every node is checked before it is dispatched; node types without an accepting override throw.
    /// </summary>
    private sealed class Analyser(ApiModel model, EntityModelIndex index) : ExpressionVisitor
    {
        // The parameters of the lambdas being walked. An entity parameter maps to its place; any other to null.
        private readonly Dictionary<ParameterExpression, IReadOnlyList<NavigationHop>?> _bound = [];

        // Every parameter bound so far, in this lambda or any nested one; a parameter object is bound only once.
        private readonly HashSet<ParameterExpression> _everBound = [];

        // The place of every accepted entity-valued node: bound parameters and registered navigations.
        private readonly Dictionary<Expression, IReadOnlyList<NavigationHop>> _places = new(ReferenceEqualityComparer.Instance);

        // The binding of every accepted navigation node.
        private readonly Dictionary<MemberExpression, NavigationBinding> _navigations = new(ReferenceEqualityComparer.Instance);

        // Every accepted owned reference node: part of its owner, at the owner's place.
        private readonly HashSet<MemberExpression> _ownedReferences = new(ReferenceEqualityComparer.Instance);

        private readonly List<Occurrence> _occurrences = [];
        private readonly HashSet<Occurrence> _seen = [];

        // Whether the innermost lambda is a nested selector, whose body is not a predicate.
        private bool _inSelector;

        internal IReadOnlyList<Occurrence> Occurrences => _occurrences;

        internal EntityModelIndex Index => index;

        public override Expression? Visit(Expression? node)
        {
            if (node is null)
            {
                return null;
            }

            if (!LambdaGrammar.IsAcceptedNodeType(node.NodeType))
            {
                throw Unsupported(node, $"{node.NodeType} nodes are not accepted");
            }

            if (node.NodeType == ExpressionType.Lambda)
            {
                throw Unsupported(node, "a nested lambda is only accepted as an argument of an accepted Enumerable method");
            }

            if (LambdaGrammar.ReachesEntityData(node.Type, index) && node is not (ParameterExpression or MemberExpression))
            {
                throw Unsupported(node, "a value that carries entity data must be a lambda parameter or a registered navigation");
            }

            return base.Visit(node);
        }

        internal void AnalyseRoot(LambdaExpression lambda, IReadOnlyList<NavigationHop> basePath)
        {
            if (lambda.Parameters.Count == 0 || !index.IsEntity(lambda.Parameters[0].Type))
            {
                throw Unsupported(lambda, "its first parameter must be an entity");
            }

            var root = lambda.Parameters[0];
            Bind(lambda, root, basePath, root.Type);
            foreach (var parameter in lambda.Parameters.Skip(1))
            {
                Bind(lambda, parameter, place: null, element: null);
            }

            Visit(lambda.Body);
        }

        /// <summary>
        /// Gets the place of an entity-valued node that the analysis accepted.
        /// </summary>
        internal IReadOnlyList<NavigationHop> PlaceOf(Expression node) => _places[node];

        /// <summary>
        /// Gets the registered navigation a member node reads, or <see langword="null"/> when it is not a navigation.
        /// </summary>
        internal NavigationBinding? NavigationOf(MemberExpression node) => _navigations.GetValueOrDefault(node);

        /// <summary>
        /// Decides whether a member node reads an owned reference, which is part of its owner.
        /// </summary>
        internal bool IsOwnedReference(MemberExpression node) => _ownedReferences.Contains(node);

        protected override Expression VisitParameter(ParameterExpression node)
        {
            if (!_bound.TryGetValue(node, out var place))
            {
                throw Unsupported(node, "the parameter is not bound by an enclosing lambda");
            }

            if (place is not null)
            {
                _places[node] = place;
            }

            return node;
        }

        protected override Expression VisitMember(MemberExpression node)
        {
            var instance = node.Expression;
            if (instance is not null && index.IsEntity(instance.Type))
            {
                return VisitEntityMember(node, instance);
            }

            if (LambdaGrammar.ReachesEntityData(node.Type, index))
            {
                throw Unsupported(node, "a value that carries entity data must be a lambda parameter or a registered navigation");
            }

            if (instance is not null && LambdaGrammar.ReachesEntityData(instance.Type, index))
            {
                throw Unsupported(node, "members of a collection of entities are not accepted; use an Enumerable method");
            }

            if (instance is null
                ? LambdaGrammar.IsEfFunctions(node.Member) || LambdaGrammar.IsAcceptedDeclaringType(node.Member.DeclaringType)
                : IsCapturedValue(instance) || LambdaGrammar.IsAcceptedDeclaringType(node.Member.DeclaringType))
            {
                Visit(instance);
                return node;
            }

            throw Unsupported(node, $"members of {node.Member.DeclaringType?.Name} are not accepted");
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            var method = node.Method;
            var isEnumerable = LambdaGrammar.IsEnumerableMethod(method);
            if (!isEnumerable
                && !LambdaGrammar.IsAcceptedDeclaringType(method.DeclaringType)
                && !LambdaGrammar.IsSpanContains(method)
                && !LambdaGrammar.IsArrayToSpan(method))
            {
                throw Unsupported(node, $"the method {method.DeclaringType?.Name}.{method.Name} is not accepted");
            }

            if (node.Object is not null && LambdaGrammar.ReachesEntityData(node.Object.Type, index))
            {
                throw Unsupported(node, "a method cannot be called on an entity or a collection of entities");
            }

            if (LambdaGrammar.IsArrayToSpan(method))
            {
                throw Unsupported(node, "the conversion of an array to a span is only accepted as the source of MemoryExtensions.Contains");
            }

            for (var i = 0; i < node.Arguments.Count; i++)
            {
                var argument = node.Arguments[i];
                if (argument is not LambdaExpression && typeof(Delegate).IsAssignableFrom(argument.Type))
                {
                    throw Unsupported(node, $"'{argument}' cannot be passed to {method.Name}: a delegate must be written as a lambda");
                }

                var refused = argument is LambdaExpression
                    ? !isEnumerable
                    : index.IsEntity(argument.Type) || (!(isEnumerable && i == 0) && LambdaGrammar.ReachesEntityData(argument.Type, index));
                if (refused)
                {
                    throw Unsupported(node, $"'{argument}' cannot be passed to {method.Name}");
                }
            }

            Visit(node.Object);
            if (LambdaGrammar.IsSpanContains(method))
            {
                // Only the shape C# emits for array.Contains(value): the source is a captured array of non-entity values.
                if (node.Arguments[0] is not MethodCallExpression { Arguments: [var array] } conversion
                    || !LambdaGrammar.IsArrayToSpan(conversion.Method)
                    || LambdaGrammar.ReachesEntityData(array.Type, index))
                {
                    throw Unsupported(node, "the source of MemoryExtensions.Contains must be a captured array of values that are not entities");
                }

                Visit(array);
                Visit(node.Arguments[1]);
                return node;
            }

            if (!isEnumerable)
            {
                Visit(node.Arguments);
                return node;
            }

            var source = node.Arguments[0];
            Visit(source);
            IReadOnlyList<NavigationHop>? place = null;
            if (index.IsEntitySequence(source.Type, out var element) && !_places.TryGetValue(source, out place))
            {
                throw Unsupported(source, "a collection of entities must be a registered navigation");
            }

            foreach (var argument in node.Arguments.Skip(1))
            {
                if (argument is LambdaExpression lambda)
                {
                    VisitNested(lambda, place, element);
                }
                else
                {
                    Visit(argument);
                }
            }

            return node;
        }

        protected override Expression VisitUnary(UnaryExpression node)
        {
            if (node.NodeType is ExpressionType.Convert or ExpressionType.ConvertChecked
                && (LambdaGrammar.ReachesEntityData(node.Operand.Type, index) || LambdaGrammar.ReachesEntityData(node.Type, index)))
            {
                throw Unsupported(node, "conversions of entities are not accepted");
            }

            if (node.Method is not null && !LambdaGrammar.IsAcceptedDeclaringType(node.Method.DeclaringType))
            {
                throw Unsupported(node, $"the operator {node.Method.DeclaringType?.Name}.{node.Method.Name} is not accepted");
            }

            Visit(node.Operand);
            return node;
        }

        protected override Expression VisitBinary(BinaryExpression node)
        {
            if (node.Conversion is not null)
            {
                throw Unsupported(node, "a coalesce with a conversion is not accepted");
            }

            if (node.Method is not null && !LambdaGrammar.IsAcceptedDeclaringType(node.Method.DeclaringType))
            {
                throw Unsupported(node, $"the operator {node.Method.DeclaringType?.Name}.{node.Method.Name} is not accepted");
            }

            var leftIsEntity = LambdaGrammar.ReachesEntityData(node.Left.Type, index);
            var rightIsEntity = LambdaGrammar.ReachesEntityData(node.Right.Type, index);
            if (!leftIsEntity && !rightIsEntity)
            {
                Visit(node.Left);
                Visit(node.Right);
                return node;
            }

            // An entity may only be compared with null; the null constant is not visited, since its type is the entity's.
            // A collection of entities is not compared at all: it is only consumed by an Enumerable method.
            if (node.NodeType is ExpressionType.Equal or ExpressionType.NotEqual)
            {
                if (index.IsEntity(node.Left.Type) && IsNull(node.Right))
                {
                    Visit(node.Left);
                    return node;
                }

                if (index.IsEntity(node.Right.Type) && IsNull(node.Left))
                {
                    Visit(node.Right);
                    return node;
                }
            }

            throw Unsupported(node, "an entity can only be compared with null");
        }

        protected override Expression VisitLambda<T>(Expression<T> node)
            => throw Unsupported(node, "a nested lambda is only accepted as an argument of an accepted Enumerable method");

        protected override Expression VisitExtension(Expression node) => throw Unsupported(node, "extension nodes are not accepted");

        protected override Expression VisitInvocation(InvocationExpression node) => throw Unsupported(node, "invocations are not accepted");

        protected override Expression VisitBlock(BlockExpression node) => throw Unsupported(node, "blocks are not accepted");

        protected override Expression VisitDynamic(DynamicExpression node) => throw Unsupported(node, "dynamic operations are not accepted");

        protected override Expression VisitGoto(GotoExpression node) => throw Unsupported(node, "jumps are not accepted");

        protected override Expression VisitLabel(LabelExpression node) => throw Unsupported(node, "labels are not accepted");

        protected override Expression VisitLoop(LoopExpression node) => throw Unsupported(node, "loops are not accepted");

        protected override Expression VisitSwitch(SwitchExpression node) => throw Unsupported(node, "switches are not accepted");

        protected override Expression VisitTry(TryExpression node) => throw Unsupported(node, "try blocks are not accepted");

        protected override Expression VisitIndex(IndexExpression node) => throw Unsupported(node, "indexers are not accepted");

        protected override Expression VisitNew(NewExpression node) => throw Unsupported(node, "object creation is not accepted");

        protected override Expression VisitNewArray(NewArrayExpression node) => throw Unsupported(node, "array creation is not accepted");

        protected override Expression VisitMemberInit(MemberInitExpression node) => throw Unsupported(node, "object initializers are not accepted");

        protected override Expression VisitListInit(ListInitExpression node) => throw Unsupported(node, "collection initializers are not accepted");

        protected override Expression VisitTypeBinary(TypeBinaryExpression node) => throw Unsupported(node, "type tests are not accepted");

        protected override Expression VisitRuntimeVariables(RuntimeVariablesExpression node) => throw Unsupported(node, "runtime variables are not accepted");

        /// <summary>
        /// Decides whether an expression is a value the caller captured: a constant, or members read from one.
        /// </summary>
        private static bool IsCapturedValue(Expression expression)
            => expression is ConstantExpression
                || (expression is MemberExpression { Expression: { } inner } && IsCapturedValue(inner));

        /// <summary>
        /// Accepts a mapped property of an entity, an owned reference, which is part of its owner, or a registered
        /// navigation, which adds an occurrence one hop further.
        /// </summary>
        private MemberExpression VisitEntityMember(MemberExpression node, Expression instance)
        {
            Visit(instance);
            switch (index.Classify(instance.Type, node.Member))
            {
                case MemberKind.Property when !LambdaGrammar.ReachesEntityData(node.Type, index):
                    // A hidden property is refused exactly as a member the model does not map.
                    return model.IsHiddenProperty(instance.Type, node.Member.Name)
                        ? throw Unsupported(node, MemberRefusals.NotPartOfTheApi(instance.Type, node.Member.Name))
                        : node;
                case MemberKind.OwnedReference:
                    return VisitOwnedReference(node, instance);
                case MemberKind.OwnedCollection:
                    throw Unsupported(node, $"the owned collection {instance.Type.Name}.{node.Member.Name} cannot be used yet");
                case MemberKind.Navigation when index.IsOwned(instance.Type):
                    throw Unsupported(node, $"a navigation from the owned type {instance.Type.Name} to an entity cannot be used yet");
                case MemberKind.Navigation:
                    break;
                default:
                    throw Unsupported(node, MemberRefusals.NotPartOfTheApi(instance.Type, node.Member.Name));
            }

            var binding = FindBinding(instance.Type, node.Member.Name)
                ?? throw Unsupported(node, $"the navigation {instance.Type.Name}.{node.Member.Name} is not registered in the API model");
            var target = binding.IsCollection
                ? (index.IsEntitySequence(node.Type, out var element) ? element : null)
                : node.Type;
            if (target != binding.ChildType)
            {
                throw Unsupported(node, $"the navigation does not lead to {binding.ChildType.Name} as registered");
            }

            if (!binding.IsCollection && _inSelector)
            {
                throw Unsupported(node, "a selector inside a lambda cannot follow a reference navigation");
            }

            if (!_places.TryGetValue(instance, out var parentPlace))
            {
                throw Unsupported(instance, "a navigation must start at a lambda parameter or another navigation");
            }

            IReadOnlyList<NavigationHop> place = [.. parentPlace, new NavigationHop(binding.ParentType, binding.Name)];
            _places[node] = place;
            _navigations[node] = binding;
            var occurrence = new Occurrence(binding.ChildType, place);
            if (_seen.Add(occurrence))
            {
                _occurrences.Add(occurrence);
            }

            return node;
        }

        /// <summary>
        /// Accepts an owned reference. It is part of its owner: it takes the owner's place, adds no occurrence and has
        /// no guard of its own, since owned types have no hooks and the owner's guard covers it.
        /// </summary>
        private MemberExpression VisitOwnedReference(MemberExpression node, Expression instance)
        {
            if (!_places.TryGetValue(instance, out var ownerPlace))
            {
                throw Unsupported(instance, "an owned reference must be read on a lambda parameter, a navigation or another owned reference");
            }

            _places[node] = ownerPlace;
            _ownedReferences.Add(node);
            return node;
        }

        /// <summary>
        /// Finds the registered navigation for a member read on an entity type. A navigation declared on a base
        /// entity can be registered on the base or on the derived type; the most derived registration wins.
        /// </summary>
        private NavigationBinding? FindBinding(Type entityType, string name)
        {
            for (var current = entityType; current is not null; current = current.BaseType)
            {
                if (model.FindNavigation(current, name) is { } binding)
                {
                    return binding;
                }
            }

            return null;
        }

        /// <summary>
        /// Walks a lambda passed to an Enumerable method. Its entity parameter stands for the elements of the source
        /// collection, so it is bound at the collection's place.
        /// </summary>
        private void VisitNested(LambdaExpression lambda, IReadOnlyList<NavigationHop>? place, Type? element)
        {
            // Over a collection of entities, the first parameter is exactly the element type: no covariant view of it.
            if (element is not null && lambda.Parameters is [var first, ..] && first.Type != element)
            {
                throw Unsupported(lambda, $"the parameter {first.Name} must be of the element type {element.Name}");
            }

            foreach (var parameter in lambda.Parameters)
            {
                Bind(lambda, parameter, place, element);
            }

            var outer = _inSelector;
            _inSelector = lambda.ReturnType != typeof(bool);
            Visit(lambda.Body);
            _inSelector = outer;
            foreach (var parameter in lambda.Parameters)
            {
                _bound.Remove(parameter);
            }
        }

        /// <summary>
        /// Binds a parameter of a lambda: an entity parameter at the place of the collection it iterates, any other
        /// parameter without a place. A parameter that was already bound, by an enclosing lambda or by an earlier
        /// one, is refused, so that every parameter has exactly one place.
        /// </summary>
        private void Bind(LambdaExpression lambda, ParameterExpression parameter, IReadOnlyList<NavigationHop>? place, Type? element)
        {
            IReadOnlyList<NavigationHop>? bound = null;
            if (index.IsEntity(parameter.Type))
            {
                if (place is null || parameter.Type != element)
                {
                    throw Unsupported(lambda, $"the parameter {parameter.Name} does not iterate a registered collection navigation");
                }

                bound = place;
            }
            else if (LambdaGrammar.ReachesEntityData(parameter.Type, index))
            {
                throw Unsupported(lambda, $"the parameter {parameter.Name} carries entity data");
            }

            if (!_everBound.Add(parameter) || !_bound.TryAdd(parameter, bound))
            {
                throw Unsupported(lambda, $"the parameter {parameter.Name} is already bound by another lambda");
            }
        }
    }
}
