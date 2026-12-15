using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// The non-generic face of an entity's hooks. The pipeline calls these members; the generic work happens in
/// <see cref="EntityBinding{T}"/>, whose type argument is fixed where the model is built.
/// </summary>
internal abstract class EntityBinding
{
    private ApiModel? _model;

    internal abstract string SetName { get; }

    internal abstract Type EntityType { get; }

    /// <summary>
    /// Gets or sets a value indicating whether the entity set is reachable only through navigations: the external
    /// surfaces do not address it at the top level. Set from the API configuration when the model is built.
    /// </summary>
    internal bool NestedOnly { get; set; }

    /// <summary>
    /// Gets or sets the model the binding belongs to; the model sets it when it is built.
    /// </summary>
    /// <exception cref="InvalidOperationException">The binding is not part of a model yet.</exception>
    internal ApiModel Model
    {
        get => _model ?? throw new InvalidOperationException($"The binding of '{SetName}' is not part of an API model.");
        set => _model = value;
    }

    /// <summary>
    /// Gets a value indicating whether any update hook is registered for the entity.
    /// </summary>
    internal abstract bool HasUpdateHooks { get; }

    /// <summary>
    /// Gets a value indicating whether any delete hook is registered for the entity.
    /// </summary>
    internal abstract bool HasDeleteHooks { get; }

    /// <summary>
    /// Gets a value indicating whether an insert step is registered for the entity: an <see cref="IBeforeInsert{T}"/>
    /// or an <see cref="IAroundInsert{T}"/>, for the entity or for one of its base types or interfaces.
    /// </summary>
    internal abstract bool HasInsertSteps { get; }

    /// <summary>
    /// Gets the first registered update hook class, or <see langword="null"/> when there is none.
    /// </summary>
    internal abstract Type? FirstUpdateHookType { get; }

    /// <summary>
    /// Gets the first registered delete hook class, or <see langword="null"/> when there is none.
    /// </summary>
    internal abstract Type? FirstDeleteHookType { get; }

    internal abstract IEnumerable<(Type HookType, Type FilteredType, ScopeDefinition Scope)> FilterScopes { get; }

    internal abstract ValueTask<Problem?> AuthorizeAsync(Operation operation, OperationScope scope, CancellationToken cancellationToken);

    /// <summary>
    /// Collects the predicates of the filters that apply at a place, the synchronous ones first, and combines them into
    /// one predicate that ANDs them all.
    /// </summary>
    /// <param name="path">The place; empty at the root.</param>
    /// <param name="operation">The operation the filters see.</param>
    /// <param name="scope">The services, database context and caller of the operation.</param>
    /// <param name="cancellationToken">Signals cancellation; the filters see it on their context.</param>
    /// <returns>A predicate over the entity type, or <see langword="null"/> when no filter applies.</returns>
    internal abstract ValueTask<LambdaExpression?> CombinedFilterAsync(
        IReadOnlyList<NavigationHop> path,
        Operation operation,
        OperationScope scope,
        CancellationToken cancellationToken);

    /// <summary>
    /// Calls the visitor with the entity type closed.
    /// </summary>
    /// <typeparam name="TResult">The visitor's result type.</typeparam>
    /// <param name="visitor">The visitor.</param>
    /// <returns>What the visitor returns.</returns>
    internal abstract TResult Accept<TResult>(IEntityBindingVisitor<TResult> visitor);
}
