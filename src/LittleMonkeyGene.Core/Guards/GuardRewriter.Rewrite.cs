using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <content>
/// The rewrite half: places the filters of every entity a predicate reaches inside the predicate.
/// </content>
internal static partial class GuardRewriter
{
    /// <summary>
    /// Secures a predicate: analyses it, then places the filters of every navigated entity inside it, at the
    /// navigation. A collection navigation is restricted to its visible elements. A reference is null-tolerant: a
    /// missing reference keeps Entity Framework's null semantics; a hidden one reads as null in a null check placed
    /// directly in predicate position, and makes any other condition that reads it false (true under negation).
    /// </summary>
    /// <typeparam name="TDelegate">The delegate type of the predicate.</typeparam>
    /// <param name="lambda">The caller's predicate. Its first parameter is the root entity.</param>
    /// <param name="basePath">The place of the root entity in the request.</param>
    /// <param name="model">The hook table, which says which navigations are registered.</param>
    /// <param name="index">The index of the Entity Framework Core model.</param>
    /// <param name="filtersAt">Gives the combined filter of an entity type at a place, or <see langword="null"/> when it has none.</param>
    /// <returns>The guarded predicate, with the caller's parameters.</returns>
    /// <exception cref="NotSupportedException">The lambda contains an expression the grammar does not accept, or it is not a predicate.</exception>
    internal static Expression<TDelegate> Guard<TDelegate>(
        Expression<TDelegate> lambda,
        IReadOnlyList<NavigationHop> basePath,
        ApiModel model,
        EntityModelIndex index,
        Func<Type, IReadOnlyList<NavigationHop>, LambdaExpression?> filtersAt)
    {
        ArgumentNullException.ThrowIfNull(lambda);
        ArgumentNullException.ThrowIfNull(basePath);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(filtersAt);
        if (lambda.ReturnType != typeof(bool))
        {
            throw Unsupported(lambda, "only a predicate, which returns bool, can be guarded");
        }

        var analyser = new Analyser(model, index);
        analyser.AnalyseRoot(lambda, basePath);
        var body = new Rewriter(analyser, filtersAt).Predicate(lambda.Body);
        return lambda.Update(body, lambda.Parameters);
    }

    /// <summary>
    /// Secures an ordering key: analyses it, restricts every collection navigation in it to its visible elements,
    /// and states when the references it reads are visible. The references themselves are left in the body;
    /// <see cref="GuardedKey.Rank"/> ranks rows with a hidden reference last and <see cref="GuardedKey.KeyBody"/>
    /// replaces their key by the default, so that a hidden value never decides a position;
    /// <see cref="GuardedKey.NullRank"/> places null, which a missing reference also gives.
    /// </summary>
    /// <param name="key">The caller's key. Its first parameter is the root entity.</param>
    /// <param name="basePath">The place of the root entity in the request.</param>
    /// <param name="model">The hook table, which says which navigations are registered.</param>
    /// <param name="index">The index of the Entity Framework Core model.</param>
    /// <param name="filtersAt">Gives the combined filter of an entity type at a place, or <see langword="null"/> when it has none.</param>
    /// <returns>The key's guarded body, without a top-level conversion, and the visibility of its references.</returns>
    /// <exception cref="NotSupportedException">
    /// The lambda contains an expression the grammar does not accept, or its body is an entity or a sequence rather than a single value.
    /// </exception>
    internal static GuardedKey GuardKey(
        LambdaExpression key,
        IReadOnlyList<NavigationHop> basePath,
        ApiModel model,
        EntityModelIndex index,
        Func<Type, IReadOnlyList<NavigationHop>, LambdaExpression?> filtersAt)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(basePath);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(filtersAt);
        var analyser = new Analyser(model, index);
        analyser.AnalyseRoot(key, basePath);

        // Also checked when the key is added to the session; repeated here so that no key is guarded without it.
        var body = KeyBody(key, index);
        ThrowIfNotSingleValue(key, body, index);

        return new Rewriter(analyser, filtersAt).Key(body);
    }

    /// <summary>
    /// Rewrites an analysed lambda. Only the caller's nodes are visited: inserted filter bodies are never rewritten again.
    /// </summary>
    private sealed class Rewriter(Analyser analysis, Func<Type, IReadOnlyList<NavigationHop>, LambdaExpression?> filtersAt)
        : ExpressionVisitor
    {
        // The reference navigations read in the atom being rewritten, outermost first; null inside a selector.
        private List<MemberExpression>? _references;

        /// <summary>
        /// Rewrites a boolean expression in predicate position. <c>&amp;&amp;</c>, <c>||</c> and <c>!</c> compose;
        /// a null check on a reference gets its own rule; every other node is an atom.
        /// </summary>
        internal Expression Predicate(Expression node)
        {
            switch (node)
            {
                case BinaryExpression { NodeType: ExpressionType.AndAlso or ExpressionType.OrElse, Method: null } binary
                    when binary.Type == typeof(bool):
                    return binary.Update(Predicate(binary.Left), binary.Conversion, Predicate(binary.Right));
                case UnaryExpression { NodeType: ExpressionType.Not, Method: null } not when not.Type == typeof(bool):
                    return not.Update(Predicate(not.Operand));
                case BinaryExpression { NodeType: ExpressionType.Equal or ExpressionType.NotEqual } binary
                    when NullCheckedEntity(binary) is { } checkedEntity:
                    return NullCheck(binary, checkedEntity);
                default:
                    return Atom(node);
            }
        }

        /// <summary>
        /// Rewrites the body of an ordering key: collections are filtered, and the guards of the references read
        /// outside nested lambdas are returned instead of being placed in the body.
        /// </summary>
        internal GuardedKey Key(Expression body)
        {
            var (rewritten, references) = Collecting(body);
            return new GuardedKey(rewritten, Guards(references), MayBeNull(body));
        }

        protected override Expression VisitMember(MemberExpression node)
        {
            var binding = analysis.NavigationOf(node);
            if (binding is null)
            {
                return base.VisitMember(node);
            }

            if (binding.IsCollection)
            {
                // Restricted at the navigation itself, before whatever consumes it is rebuilt.
                var collection = base.VisitMember(node);
                var filter = filtersAt(binding.ChildType, analysis.PlaceOf(node));
                return filter is null ? collection : binding.FilterCollection(collection, filter);
            }

            if (_references is null)
            {
                throw Unsupported(node, "a reference navigation can only be read inside a predicate");
            }

            // The instance is visited first, so the hops of a chain are listed outermost first.
            var visited = base.VisitMember(node);
            _references.Add(node);
            return visited;
        }

        protected override Expression VisitLambda<T>(Expression<T> node)
        {
            // A nested predicate is a predicate of its own; a nested selector has no atom to guard.
            var outer = _references;
            _references = null;
            var body = node.ReturnType == typeof(bool) ? Predicate(node.Body) : Visit(node.Body);
            _references = outer;
            return node.Update(body, node.Parameters);
        }

        private static Expression? And(Expression? left, Expression? right)
            => left is null ? right : right is null ? left : Expression.AndAlso(left, right);

        private static Expression? Or(Expression? left, Expression? right)
            => left is null ? right : right is null ? left : Expression.OrElse(left, right);

        private static UnaryExpression? Not(Expression? operand) => operand is null ? null : Expression.Not(operand);

        /// <summary>
        /// Identifies a reference by the node its member chain starts from and the members on the way, so that a
        /// repeated <c>o.Customer</c> is guarded once while <c>a.Order.Customer</c> and <c>b.Order.Customer</c>,
        /// which share a place but can be different rows, are guarded each.
        /// </summary>
        private static (Expression Root, string Path) ReferenceKey(MemberExpression reference)
        {
            var members = new List<string>();
            Expression? node = reference;
            while (node is MemberExpression member)
            {
                members.Add(member.Member.Name);
                node = member.Expression;
            }

            // A static member has no instance; the reference itself is then its own root.
            return (node ?? reference, string.Join('.', members));
        }

        /// <summary>
        /// Decides from the Entity Framework Core model whether the caller's key body can be null in the database for
        /// a row whose references are visible. A value type other than <see cref="Nullable{T}"/> is null only when it
        /// reads, outside nested lambdas, a reference that can be missing or a <c>Min</c>, <c>Max</c> or
        /// <c>Average</c> of a sequence that can be empty. Any other value cannot be null only when it is a property
        /// the model requires, read on the key's entity or through references that are never missing.
        /// </summary>
        private bool MayBeNull(Expression body)
            => body.Type.IsValueType && Nullable.GetUnderlyingType(body.Type) is null
                ? MissableReferenceFinder.Finds(analysis, body)
                : !(body is MemberExpression { Expression: { } instance } member
                    && analysis.Index.IsRequiredProperty(instance.Type, member.Member)
                    && NeverMissing(instance));

        /// <summary>
        /// Decides whether the instance a property is read on is there in every row: the key's own entity, or a
        /// chain of references that are never missing starting from it. An owned reference or a conversion is not.
        /// </summary>
        private bool NeverMissing(Expression instance)
            => instance switch
            {
                ParameterExpression => true,
                MemberExpression { Expression: { } inner } reference
                    when analysis.NavigationOf(reference) is { IsCollection: false }
                        && analysis.Index.IsRequiredReference(inner.Type, reference.Member) => NeverMissing(inner),
                _ => false,
            };

        /// <summary>
        /// Rewrites an atom and puts the guards of the references it reads in front of it.
        /// </summary>
        private Expression Atom(Expression node)
        {
            var (rewritten, references) = Collecting(node);
            return And(Guards(references), rewritten)!;
        }

        /// <summary>
        /// Rewrites a node and lists the reference navigations it reads outside nested lambdas, outermost first.
        /// </summary>
        private (Expression Rewritten, List<MemberExpression> References) Collecting(Expression node)
        {
            var outer = _references;
            _references = [];
            var rewritten = Visit(node);
            var references = _references;
            _references = outer;
            return (rewritten, references);
        }

        /// <summary>
        /// Rewrites <c>chain == null</c> to <c>!guards(prefix) || chain == null || !filters(last)</c>, and
        /// <c>chain != null</c> to <c>guards(prefix) &amp;&amp; chain != null &amp;&amp; filters(last)</c>, where
        /// <c>last</c> is the last navigation of the chain and <c>prefix</c> the ones before it. Owned references at
        /// the end of the chain are part of their owner: a hidden owner makes them read as null too.
        /// </summary>
        private Expression NullCheck(BinaryExpression node, Expression chain)
        {
            var owner = chain;
            while (owner is MemberExpression { Expression: { } instance } owned && analysis.IsOwnedReference(owned))
            {
                owner = instance;
            }

            var hops = new List<MemberExpression>();
            for (var current = owner; current is MemberExpression member && analysis.NavigationOf(member) is not null; current = member.Expression)
            {
                hops.Insert(0, member);
            }

            if (hops.Count == 0)
            {
                // A bound parameter: its own filters are applied where it is bound, not here.
                return node;
            }

            var prefix = Guards(hops.Take(hops.Count - 1));
            var filters = Filters(hops[^1]);
            return node.NodeType == ExpressionType.Equal
                ? Or(Or(Not(prefix), node), Not(filters))!
                : And(And(prefix, node), filters)!;
        }

        /// <summary>
        /// Finds the entity side of a comparison of an entity with <see langword="null"/>.
        /// </summary>
        private Expression? NullCheckedEntity(BinaryExpression node)
        {
            if (IsNull(node.Right) && analysis.Index.IsEntity(node.Left.Type))
            {
                return node.Left;
            }

            return IsNull(node.Left) && analysis.Index.IsEntity(node.Right.Type) ? node.Right : null;
        }

        /// <summary>
        /// ANDs the guards of references, once per reference, in the order given. <see langword="null"/> when none has filters.
        /// </summary>
        private Expression? Guards(IEnumerable<MemberExpression> references)
        {
            Expression? guards = null;
            var seen = new HashSet<(Expression Root, string Path)>();
            foreach (var reference in references)
            {
                if (seen.Add(ReferenceKey(reference)) && Filters(reference) is { } filters)
                {
                    // guard(r) is r == null || filters(r): a missing reference keeps EF's own null semantics in the
                    // atom; only a hidden one makes the atom false.
                    guards = And(guards, Expression.OrElse(Expression.Equal(reference, Expression.Constant(null, reference.Type)), filters));
                }
            }

            return guards;
        }

        /// <summary>
        /// Inlines the filters of a reference: the filter body with its parameter replaced by the reference.
        /// </summary>
        private Expression? Filters(MemberExpression reference)
        {
            var binding = analysis.NavigationOf(reference)!;
            var filter = filtersAt(binding.ChildType, analysis.PlaceOf(reference));
            return filter is null ? null : ParameterReplacer.Inline(filter, reference);
        }
    }

    /// <summary>
    /// Looks for what makes a value-type key NULL in SQL although its CLR type cannot be null, outside nested lambdas:
    /// a reference that can be missing (a registered navigation other than a dependent's required principal, or an
    /// owned reference), and <c>Min</c>, <c>Max</c> or <c>Average</c> over a sequence, which is NULL when the
    /// sequence is empty. A cast to a derived entity type, whose columns are NULL in rows of other types, would be
    /// one too, but the grammar refuses casts of entities.
    /// </summary>
    private sealed class MissableReferenceFinder(Analyser analysis) : ExpressionVisitor
    {
        private bool _found;

        /// <summary>
        /// Decides whether an analysed key body can be NULL in SQL for a row whose references are visible.
        /// </summary>
        internal static bool Finds(Analyser analysis, Expression body)
        {
            var finder = new MissableReferenceFinder(analysis);
            finder.Visit(body);
            return finder._found;
        }

        protected override Expression VisitLambda<T>(Expression<T> node) => node;

        protected override Expression VisitMember(MemberExpression node)
        {
            if (node.Expression is { } instance
                && (analysis.IsOwnedReference(node)
                    || (analysis.NavigationOf(node) is { IsCollection: false }
                        && !analysis.Index.IsRequiredReference(instance.Type, node.Member))))
            {
                _found = true;
            }

            return base.VisitMember(node);
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            // Sum is translated with COALESCE to zero and Count cannot be null; these give NULL for an empty sequence.
            if ((node.Method.DeclaringType == typeof(Enumerable) || node.Method.DeclaringType == typeof(Queryable))
                && node.Method.Name is nameof(Enumerable.Min) or nameof(Enumerable.Max) or nameof(Enumerable.Average))
            {
                _found = true;
            }

            return base.VisitMethodCall(node);
        }
    }
}
