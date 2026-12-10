using System.Linq.Expressions;
using System.Reflection;

namespace LittleMonkeyGene;

/// <summary>
/// Turns a selection into one guarded projection, <c>e =&gt; new T { Id = e.Id, ... }</c>, in which the filters of
/// every entity reached through a navigation apply at that navigation: a collection keeps only the elements its
/// filters accept, and a reference that is missing or hidden reads as <see langword="null"/>, so no value of a
/// hidden entity reaches the result.
/// </summary>
internal static class ProjectionBuilder
{
    // TokenTable.Attach, closed by the compiler in a C# expression template, so that it is found without reflection.
    private static readonly MethodInfo AttachMethod = ((MethodCallExpression)AttachTemplate.Body).Method;

    // CountTable.Attach, closed the same way.
    private static readonly MethodInfo AttachCountMethod = ((MethodCallExpression)AttachCountTemplate.Body).Method;

    private static Expression<Func<object, string, int, object>> AttachCountTemplate => (entity, navigation, count) => CountTable.Attach(entity, navigation, count);

    private static Expression<Func<object, TokenValues?, object>> AttachTemplate => (entity, tokens) => TokenTable.Attach(entity, tokens);

    /// <summary>
    /// Checks a selection before any hook runs and adds the entity at every navigation's place to the session,
    /// which counts its type as touched so that its read authorizers run, and collects its filters there.
    /// </summary>
    /// <param name="selection">The selection.</param>
    /// <param name="session">The operation's guard session, not yet prepared.</param>
    /// <param name="basePath">The place of the selection's entity in the request.</param>
    /// <param name="model">The hook table.</param>
    /// <exception cref="InvalidOperationException">
    /// A selection at some level lacks a key property of its entity type, or reads the concurrency tokens of an entity
    /// type that has none.
    /// </exception>
    /// <exception cref="NotSupportedException">
    /// A member is not part of the API (not mapped, or a hidden property) or is not a scalar property, a navigation
    /// is not registered in the API model or does not lead to the entity type of its selection, or a reference
    /// carries options.
    /// </exception>
    /// <exception cref="ArgumentException">A filter or ordering key is not a lambda over the navigation's entity, or a filter does not return a bool.</exception>
    internal static void Analyse(EntitySelection selection, GuardSession session, IReadOnlyList<NavigationHop> basePath, ApiModel model)
    {
        var type = selection.EntityType;
        foreach (var key in session.KeyNames(type))
        {
            if (!selection.Members.Any(m => PropertyOf(m).Name == key))
            {
                throw new InvalidOperationException($"The selection of {type.Name} must include its key property {key}.");
            }
        }

        if (selection.ReadsTokens && session.TokensOf(type).Count == 0)
        {
            throw new InvalidOperationException($"{type.Name} has no concurrency token, so there is none to read.");
        }

        foreach (var member in selection.Members)
        {
            // A hidden property is refused exactly as a member the model does not map, so the refusal reveals nothing.
            var property = PropertyOf(member);
            var kind = session.Classify(type, property);
            if (kind == MemberKind.Unmapped || (kind == MemberKind.Property && model.IsHiddenProperty(type, property.Name)))
            {
                throw new NotSupportedException($"'{member}' is not supported: {MemberRefusals.NotPartOfTheApi(type, property.Name)}.");
            }

            // A navigation or owned type read as a member would bring an entity into the result without its guard.
            if (kind != MemberKind.Property)
            {
                throw new NotSupportedException($"'{member}' is not supported: a selected member must be a mapped scalar property of {type.Name}.");
            }
        }

        foreach (var navigation in selection.Navigations)
        {
            var binding = Navigation(model, type, navigation);
            IReadOnlyList<NavigationHop> path = [.. basePath, new NavigationHop(binding.ParentType, binding.Name)];
            session.AddOccurrence(binding.ChildType, path);
            AnalyseOptions(navigation, binding, session, path);
            Analyse(navigation.Child, session, path, model);
        }
    }

    /// <summary>
    /// Builds the guarded projection of a selection that was analysed with the same session and base path.
    /// </summary>
    /// <typeparam name="T">The entity type of the selection.</typeparam>
    /// <param name="selection">The selection.</param>
    /// <param name="session">The operation's prepared guard session.</param>
    /// <param name="basePath">The place of the selection's entity in the request, as it was analysed.</param>
    /// <param name="model">The hook table.</param>
    /// <param name="collectionLimit">
    /// The most elements to read of every collection the selection reaches whose navigation has no take of its own,
    /// after its ordering and the element's key, or <see langword="null"/> for all of them.
    /// </param>
    /// <returns>A projection from <typeparamref name="T"/> to a new <typeparamref name="T"/> carrying only what was selected.</returns>
    /// <exception cref="ArgumentException">The selection is not of <typeparamref name="T"/>.</exception>
    /// <exception cref="NotSupportedException">
    /// A navigation is not registered as selected, is not a settable property read on its parent, or is a collection
    /// whose property type cannot hold a list of its entity type.
    /// </exception>
    /// <exception cref="InvalidOperationException">The session is not prepared, or a navigation's place was not analysed.</exception>
    internal static Expression<Func<T, T>> Build<T>(
        EntitySelection selection,
        GuardSession session,
        IReadOnlyList<NavigationHop> basePath,
        ApiModel model,
        int? collectionLimit = null)
    {
        if (selection.EntityType != typeof(T))
        {
            throw new ArgumentException($"The selection is of {selection.EntityType.Name}, not of {typeof(T).Name}.", nameof(selection));
        }

        var entity = Expression.Parameter(typeof(T), "e");
        return Expression.Lambda<Func<T, T>>(Shape(selection, entity, session, basePath, model, collectionLimit), entity);
    }

    /// <summary>
    /// Reports whether limiting a navigation in SQL needs <c>APPLY</c> or <c>LATERAL</c>, which SQLite
    /// lacks: the navigation has its own skip or take, and its selection selects a navigation of its own, a
    /// collection (limited or not) or a reference. The provider probes show that a count, an <c>Any</c> filter, an
    /// ordering through a reference and a leaf collection with filter and ordering are limited with a
    /// <c>ROW_NUMBER</c> window on every provider. A counted navigation is always selected too, so counting a
    /// collection below counts as selecting it. It describes the shape, not the provider: SQL Server and
    /// PostgreSQL limit every shape in SQL. A default <c>collectionLimit</c> is not considered; it is not part of the
    /// navigation.
    /// </summary>
    /// <param name="navigation">The navigation with its options.</param>
    /// <returns><see langword="true"/> when a provider without <c>APPLY</c> cannot limit it in SQL.</returns>
    internal static bool NeedsLateralJoin(NavigationSelection navigation)
    {
        ArgumentNullException.ThrowIfNull(navigation);
        return (navigation.Skip is not null || navigation.Take is not null) && navigation.Child.Navigations.Count > 0;
    }

    /// <summary>
    /// Tells why a projection cannot set a navigation on the entities it builds, the one test both the projection and
    /// an adapter that checks a request before it runs use: the navigation must be read as a property of its parent,
    /// that property must have a setter, and a collection's property must be able to hold the list the projection
    /// builds.
    /// </summary>
    /// <param name="access">The navigation read on <paramref name="parent"/>: its template's body with the parameter replaced.</param>
    /// <param name="parent">The expression of the parent entity.</param>
    /// <param name="listType">For a collection, the type of the list the projection builds, <c>List&lt;TChild&gt;</c>; <see langword="null"/> for a reference.</param>
    /// <returns>The reason, to follow "cannot be projected: ", or <see langword="null"/> when the navigation can be projected.</returns>
    internal static string? NavigationProblem(Expression access, Expression parent, Type? listType)
    {
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(parent);
        if (NavigationProperty(access, parent) is not { Member: PropertyInfo property })
        {
            return "it is not registered as a property read on its parent";
        }

        if (property.SetMethod is null)
        {
            return $"its property {property.Name} is not settable";
        }

        return listType is not null && !property.PropertyType.IsAssignableFrom(listType)
            ? $"its property type {property.PropertyType.Name} cannot hold a {listType.Name}"
            : null;
    }

    /// <summary>
    /// Tells why the projection cannot set a navigation of an entity type, as <see cref="Build{T}"/> would find it: the
    /// registration it reads, found by the same walk up the base types, tested with
    /// <see cref="NavigationProblem(Expression, Expression, Type)"/>. An adapter asks this once, at startup, so that a
    /// request that expands the navigation is refused before it runs rather than failing in the projection.
    /// </summary>
    /// <param name="model">The hook table.</param>
    /// <param name="entityType">The entity type the navigation is read on.</param>
    /// <param name="name">The name of the navigation.</param>
    /// <returns>The reason, to follow "cannot be projected: ", or <see langword="null"/> when it can be projected.</returns>
    internal static string? NavigationProblem(ApiModel model, Type entityType, string name)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(entityType);
        ArgumentNullException.ThrowIfNull(name);
        for (var current = entityType; current is not null; current = current.BaseType)
        {
            if (model.FindNavigation(current, name) is { } binding)
            {
                var parent = Expression.Parameter(binding.ParentType, "p");
                return NavigationProblem(binding.Access(parent), parent, binding.IsCollection ? binding.ListType : null);
            }
        }

        return "it is not registered in the API model";
    }

    // A navigation's options are analysed like a root query's: the filter and the ordering keys are registered at
    // the navigation's own place, so that what they reach is authorized and filtered there.
    private static void AnalyseOptions(NavigationSelection navigation, NavigationBinding binding, GuardSession session, IReadOnlyList<NavigationHop> path)
    {
        if (!navigation.HasOptions)
        {
            return;
        }

        var place = $"{binding.ParentType.Name}.{binding.Name}";
        if (!binding.IsCollection)
        {
            throw new NotSupportedException($"The navigation {place} is a reference; it takes no options.");
        }

        if (navigation.Filter is { } filter)
        {
            RequireChildParameter(filter, binding, place, "filter");
            if (filter.ReturnType != typeof(bool))
            {
                throw new ArgumentException($"The filter of {place} must return bool, not {filter.ReturnType.Name}.", nameof(navigation));
            }

            session.Add(filter, path);
        }

        foreach (var ordering in navigation.Ordering)
        {
            RequireChildParameter(ordering.Key, binding, place, "ordering key");
            session.AddKey(ordering.Key, path);
        }
    }

    private static void RequireChildParameter(LambdaExpression lambda, NavigationBinding binding, string place, string what)
    {
        if (lambda.Parameters.Count != 1 || lambda.Parameters[0].Type != binding.ChildType)
        {
            throw new ArgumentException($"The {what} of {place} must be a lambda over one {binding.ChildType.Name}.", nameof(lambda));
        }
    }

    // The entity of one level: new T { ... }, or, when its selection reads tokens,
    // (T)TokenTable.Attach(new T { ... }, new TokenValues(EF.Property<object>(source, "N1"), ...)), which EF Core
    // evaluates on the client with the token values it read in the same query.
    private static Expression Shape(
        EntitySelection selection,
        Expression source,
        GuardSession session,
        IReadOnlyList<NavigationHop> basePath,
        ApiModel model,
        int? collectionLimit)
    {
        var bindings = new List<MemberBinding>();
        var bound = new HashSet<string>(StringComparer.Ordinal);
        foreach (var member in selection.Members)
        {
            var property = PropertyOf(member);
            if (bound.Add(property.Name))
            {
                bindings.Add(Expression.Bind(property, ParameterReplacer.Inline(member, source)));
            }
        }

        var counts = new List<(string Name, Expression Count)>();
        foreach (var navigation in selection.Navigations)
        {
            var binding = Navigation(model, selection.EntityType, navigation);
            IReadOnlyList<NavigationHop> path = [.. basePath, new NavigationHop(binding.ParentType, binding.Name)];
            var read = binding.Access(source);
            if (NavigationProblem(read, source, binding.IsCollection ? binding.ListType : null) is { } problem)
            {
                throw new NotSupportedException($"The navigation {selection.EntityType.Name}.{navigation.Name} cannot be projected: {problem}.");
            }

            var access = NavigationProperty(read, source)!;
            var property = (PropertyInfo)access.Member;
            if (!bound.Add(property.Name))
            {
                throw new NotSupportedException(
                    $"The navigation {selection.EntityType.Name}.{navigation.Name} cannot be projected: its property {property.Name} is selected twice.");
            }

            var filter = session.FiltersAt(binding.ChildType, path);
            Expression value;
            if (binding.IsCollection)
            {
                var child = Expression.Parameter(binding.ChildType, "x" + path.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
                var projection = binding.ChildProjection(child, Shape(navigation.Child, child, session, path, model, collectionLimit));
                var shape = CollectionShapeOf(navigation, binding, session, path, filter, collectionLimit);
                if (navigation.Count)
                {
                    // The count respects the hook and client filters of the shape and ignores its skip and take.
                    counts.Add((navigation.Name, binding.CountCollection(access, shape.Filter)));
                }

                value = binding.ProjectCollection(access, shape, session.KeyNames(binding.ChildType), projection);
            }
            else
            {
                // The strict guard: a missing reference and a hidden one both read as null. The null-tolerant guard
                // of predicates (r == null || filter(r)) would build an entity from the NULL columns of a missing one.
                Expression visible = Expression.NotEqual(access, Expression.Constant(null, access.Type));
                if (filter is not null)
                {
                    visible = Expression.AndAlso(visible, ParameterReplacer.Inline(filter, access));
                }

                value = Expression.Condition(
                    visible,
                    Shape(navigation.Child, access, session, path, model, collectionLimit),
                    Expression.Constant(null, navigation.Child.EntityType));
            }

            bindings.Add(Expression.Bind(property, value));
        }

        Expression created = Expression.MemberInit(selection.Create, bindings);
        foreach (var (name, count) in counts)
        {
            created = Expression.Convert(
                Expression.Call(AttachCountMethod, created, Expression.Constant(name), count),
                selection.EntityType);
        }

        if (!selection.ReadsTokens)
        {
            return created;
        }

        var tokens = ConcurrencyTokens.Body(source, session.TokensOf(selection.EntityType));
        return Expression.Convert(Expression.Call(AttachMethod, created, tokens), selection.EntityType);
    }

    // The options of a collection, guarded at its place: the caller's filter joins the hook filters as hook && client,
    // never replacing them; each ordering key orders by the same guarded terms as a root ordering key; and the
    // collection limit is the take of a navigation without one. A page left to the caller keeps filter and order.
    private static CollectionShape CollectionShapeOf(
        NavigationSelection navigation,
        NavigationBinding binding,
        GuardSession session,
        IReadOnlyList<NavigationHop> path,
        LambdaExpression? hook,
        int? collectionLimit)
    {
        var filter = hook;
        if (navigation.Filter is { } client)
        {
            var guarded = binding.GuardFilter(session, client, path);
            filter = hook is null
                ? guarded
                : binding.ChildPredicate(hook.Parameters[0], Expression.AndAlso(hook.Body, ParameterReplacer.Inline(guarded, hook.Parameters[0])));
        }

        var order = new List<OrderingTerm>();
        foreach (var ordering in navigation.Ordering)
        {
            var parameter = ordering.Key.Parameters[0];
            foreach (var (body, descending) in session.GuardKey(ordering.Key, path).Terms(typeof(object), ordering.Descending))
            {
                order.Add(new OrderingTerm(parameter, body, descending));
            }
        }

        var take = navigation.Take ?? collectionLimit;
        var ordered = order.Count > 0 || navigation.Skip is not null || take is not null;
        return navigation.LimitInDatabase
            ? new CollectionShape(filter, order, ordered, navigation.Skip, take)
            : new CollectionShape(filter, order, ordered, Skip: null, Take: null);
    }

    private static PropertyInfo PropertyOf(LambdaExpression member) => (PropertyInfo)((MemberExpression)member.Body).Member;

    /// <summary>
    /// Reads a navigation on a parent as the property access its template makes, without the widening of a collection
    /// to <see cref="IEnumerable{T}"/>; <see langword="null"/> when the template is not a property read on the parent.
    /// </summary>
    private static MemberExpression? NavigationProperty(Expression access, Expression parent)
    {
        if (access is UnaryExpression { NodeType: ExpressionType.Convert } convert && !convert.Operand.Type.IsValueType)
        {
            access = convert.Operand;
        }

        return access is MemberExpression { Member: PropertyInfo } member && member.Expression == parent ? member : null;
    }

    /// <summary>
    /// Finds the registered navigation of a selection. A navigation declared on a base entity can be registered on
    /// the base or on the derived type; the most derived registration wins, as in predicates.
    /// </summary>
    private static NavigationBinding Navigation(ApiModel model, Type entityType, NavigationSelection navigation)
    {
        for (var current = entityType; current is not null; current = current.BaseType)
        {
            if (model.FindNavigation(current, navigation.Name) is { } binding)
            {
                return binding.ChildType == navigation.Child.EntityType
                    ? binding
                    : throw new NotSupportedException(
                        $"The navigation {entityType.Name}.{navigation.Name} leads to {binding.ChildType.Name}, not to {navigation.Child.EntityType.Name}.");
            }
        }

        throw new NotSupportedException($"The navigation {entityType.Name}.{navigation.Name} is not registered in the API model.");
    }
}
