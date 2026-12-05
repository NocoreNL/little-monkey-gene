using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Metadata;

namespace LittleMonkeyGene;

/// <summary>
/// Secures the lambdas of one operation. Lambdas are added first, which checks them and lists the entities they
/// reach; <see cref="PrepareAsync"/> then authorizes every touched entity type and collects the filters of every
/// occurrence once; after that each lambda can be guarded, which places those filters inside it.
/// </summary>
/// <param name="model">The hook table.</param>
/// <param name="scope">The services, database context and caller of the operation.</param>
internal sealed class GuardSession(ApiModel model, OperationScope scope)
{
    private readonly EntityModelIndex _index = EntityModelIndex.For(scope.DbContext.Model);
    private readonly List<EntityBinding> _touched = [];
    private readonly List<Occurrence> _occurrences = [];
    private readonly Dictionary<Occurrence, LambdaExpression?> _filters = [];
    private bool _prepared;
    private bool _denied;

    /// <summary>
    /// Checks a lambda and remembers the entities it reaches through navigations, which counts them as touched.
    /// </summary>
    /// <param name="lambda">The caller's lambda. Its first parameter is the entity at <paramref name="basePath"/>.</param>
    /// <param name="basePath">The place of the lambda's root entity in the request.</param>
    /// <exception cref="NotSupportedException">The lambda contains an expression the guard does not accept.</exception>
    /// <exception cref="InvalidOperationException">The session is already prepared.</exception>
    internal void Add(LambdaExpression lambda, IReadOnlyList<NavigationHop> basePath)
    {
        ThrowIfPrepared();
        foreach (var occurrence in GuardRewriter.Analyse(lambda, basePath, model, _index))
        {
            AddOccurrence(occurrence);
        }
    }

    /// <summary>
    /// Checks an ordering key, including that it orders by a single value, and remembers the entities it reaches
    /// through navigations, which counts them as touched.
    /// </summary>
    /// <param name="key">The caller's key. Its first parameter is the entity at <paramref name="basePath"/>.</param>
    /// <param name="basePath">The place of the key's root entity in the request.</param>
    /// <exception cref="NotSupportedException">
    /// The lambda contains an expression the guard does not accept, or its body is an entity or a sequence rather than a single value.
    /// </exception>
    /// <exception cref="InvalidOperationException">The session is already prepared.</exception>
    internal void AddKey(LambdaExpression key, IReadOnlyList<NavigationHop> basePath)
    {
        ThrowIfPrepared();
        foreach (var occurrence in GuardRewriter.AnalyseKey(key, basePath, model, _index))
        {
            AddOccurrence(occurrence);
        }
    }

    /// <summary>
    /// Remembers an entity type at a place outside any lambda, such as the target of a navigation hop, which counts it
    /// as touched; its filters are collected with those of the lambdas, once per place.
    /// </summary>
    /// <param name="entityType">The entity type.</param>
    /// <param name="path">The place.</param>
    /// <exception cref="InvalidOperationException">The type is not registered in the model, or the session is already prepared.</exception>
    internal void AddOccurrence(Type entityType, IReadOnlyList<NavigationHop> path)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        ArgumentNullException.ThrowIfNull(path);
        ThrowIfPrepared();
        AddOccurrence(new Occurrence(entityType, path));
    }

    /// <summary>
    /// Counts an entity type as touched by the operation outside any lambda, such as the root of a read.
    /// </summary>
    /// <param name="entityType">The entity type.</param>
    /// <exception cref="InvalidOperationException">The type is not registered in the model, or the session is already prepared.</exception>
    internal void Touch(Type entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        ThrowIfPrepared();
        var binding = Binding(entityType);
        if (!_touched.Contains(binding))
        {
            _touched.Add(binding);
        }
    }

    /// <summary>
    /// Authorizes a read of every touched entity type once, then collects the filters of every occurrence once.
    /// </summary>
    /// <param name="cancellationToken">Signals cancellation of the operation.</param>
    /// <returns>The problem of the first denial, which rejects the whole operation; otherwise <see langword="null"/>.</returns>
    /// <exception cref="InvalidOperationException">The session is already prepared.</exception>
    internal async Task<Problem?> PrepareAsync(CancellationToken cancellationToken)
    {
        ThrowIfPrepared();
        _prepared = true;
        foreach (var binding in _touched)
        {
            var denied = await binding.AuthorizeAsync(Operation.Read, scope, cancellationToken).ConfigureAwait(false);
            if (denied is not null)
            {
                _denied = true;
                return denied;
            }
        }

        foreach (var occurrence in _occurrences)
        {
            var binding = Binding(occurrence.EntityType);
            var predicates = await binding.CollectFiltersAsync(occurrence.Path, Operation.Read, scope, cancellationToken)
                .ConfigureAwait(false);
            _filters[occurrence] = binding.CombineFilters(predicates);
        }

        return null;
    }

    /// <summary>
    /// Gets the combined filter of an entity type at a place, as collected by <see cref="PrepareAsync"/>.
    /// </summary>
    /// <param name="entityType">The entity type.</param>
    /// <param name="path">The place.</param>
    /// <returns>A predicate over the entity type, or <see langword="null"/> when no filter applies there.</returns>
    /// <exception cref="InvalidOperationException">The occurrence was not added before the session was prepared.</exception>
    internal LambdaExpression? FiltersAt(Type entityType, IReadOnlyList<NavigationHop> path)
    {
        // Fails closed: an occurrence whose filters were never collected is an error, not an occurrence without filters.
        return _filters.TryGetValue(new Occurrence(entityType, path), out var filter)
            ? filter
            : throw new InvalidOperationException(
                $"The filters of {entityType.Name} at '{string.Join("/", path.Select(h => h.Navigation))}' were not collected; add the lambda and prepare the session first.");
    }

    /// <summary>
    /// Places the filters of every entity a predicate reaches inside it.
    /// </summary>
    /// <typeparam name="TDelegate">The delegate type of the predicate.</typeparam>
    /// <param name="lambda">A predicate that was added before the session was prepared.</param>
    /// <param name="basePath">The place of the predicate's root entity, as it was added.</param>
    /// <returns>The guarded predicate.</returns>
    /// <exception cref="NotSupportedException">The lambda contains an expression the guard does not accept.</exception>
    /// <exception cref="InvalidOperationException">
    /// The session is not prepared, the operation was denied, or the lambda reaches an entity whose filters were not
    /// collected, because the lambda was not added or was added with another base path.
    /// </exception>
    internal Expression<TDelegate> GuardPredicate<TDelegate>(Expression<TDelegate> lambda, IReadOnlyList<NavigationHop> basePath)
    {
        ThrowIfNotReady();
        return GuardRewriter.Guard(lambda, basePath, model, _index, FiltersAt);
    }

    /// <summary>
    /// Filters the collections an ordering key reads and states when the references it reads are visible.
    /// </summary>
    /// <param name="key">An ordering key that was added before the session was prepared.</param>
    /// <param name="basePath">The place of the key's root entity, as it was added.</param>
    /// <returns>The key's guarded body and the visibility of its references.</returns>
    /// <exception cref="NotSupportedException">
    /// The lambda contains an expression the guard does not accept, or its body is an entity or a sequence rather than a single value.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The session is not prepared, the operation was denied, or the lambda reaches an entity whose filters were not
    /// collected, because the lambda was not added or was added with another base path.
    /// </exception>
    internal GuardedKey GuardKey(LambdaExpression key, IReadOnlyList<NavigationHop> basePath)
    {
        ThrowIfNotReady();
        return GuardRewriter.GuardKey(key, basePath, model, _index, FiltersAt);
    }

    /// <summary>
    /// Decides whether an entity type has a primary key, which ends every ordering that picks rows.
    /// </summary>
    /// <param name="entityType">The entity type.</param>
    /// <returns><see langword="true"/> when the model gives the type a primary key.</returns>
    internal bool HasPrimaryKey(Type entityType) => _index.HasPrimaryKey(entityType);

    /// <summary>
    /// Gets the names of the primary key properties of an entity type.
    /// </summary>
    /// <param name="entityType">The entity type.</param>
    /// <returns>The key property names, in key order.</returns>
    /// <exception cref="InvalidOperationException">The type is not an entity, or it has no primary key.</exception>
    internal IReadOnlyList<string> KeyNames(Type entityType) => _index.KeyNames(entityType);

    /// <summary>
    /// Gets the concurrency-token properties of an entity type, from the operation's own model, shadow ones included.
    /// </summary>
    /// <param name="entityType">The entity type.</param>
    /// <returns>The token properties, in model order; empty when the type has none or is not an entity type.</returns>
    internal IReadOnlyList<IProperty> TokensOf(Type entityType)
        => _index.FindEntityType(entityType) is { } type ? ConcurrencyTokens.Of(type) : [];

    /// <summary>
    /// Says how a member of an entity type is mapped in the Entity Framework Core model.
    /// </summary>
    /// <param name="entityType">The entity type the member is read on.</param>
    /// <param name="member">The member.</param>
    /// <returns>The kind of mapping.</returns>
    internal MemberKind Classify(Type entityType, System.Reflection.MemberInfo member) => _index.Classify(entityType, member);

    private void AddOccurrence(Occurrence occurrence)
    {
        if (!_occurrences.Contains(occurrence))
        {
            _occurrences.Add(occurrence);
            Touch(occurrence.EntityType);
        }
    }

    private EntityBinding Binding(Type entityType)
        => model.FindEntity(entityType)
            ?? throw new InvalidOperationException($"{entityType.Name} is not registered in the API model.");

    private void ThrowIfNotReady()
    {
        if (!_prepared)
        {
            throw new InvalidOperationException("The session must be prepared before a lambda is guarded.");
        }

        if (_denied)
        {
            // No filters were collected after the denial, so nothing could be guarded correctly.
            throw new InvalidOperationException("The operation was denied; do not build the query.");
        }
    }

    private void ThrowIfPrepared()
    {
        if (_prepared)
        {
            throw new InvalidOperationException("The session is already prepared.");
        }
    }
}
