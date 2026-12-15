using System.Linq.Expressions;
using Microsoft.Extensions.Logging;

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

    internal abstract Task<WriteResult> InsertAsync(object item, OperationScope scope, ILogger? logger, CancellationToken cancellationToken);

    /// <summary>
    /// Updates the entity with the given key through the update hooks: the properties in the change list are set, the
    /// others keep the values the database holds.
    /// </summary>
    /// <param name="key">The key value; for a composite key an <see cref="object"/> array in key order.</param>
    /// <param name="changes">The properties to set, each with its new value.</param>
    /// <param name="expected">
    /// The concurrency token the caller read the entity with, if any: the write is refused with
    /// <see cref="ProblemKind.PreconditionFailed"/>, before any hook runs, when the entity no longer has it.
    /// </param>
    /// <param name="scope">The scope of the operation.</param>
    /// <param name="logger">Where failures are logged, if anywhere.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>The updated entity and its concurrency token, or why the update was stopped.</returns>
    /// <exception cref="ArgumentException">
    /// The key does not match the entity's key in arity or type, or a token is expected of an entity type without
    /// concurrency tokens.
    /// </exception>
    internal abstract Task<WriteResult> UpdateAsync(
        object key,
        IReadOnlyList<PropertyChange> changes,
        ConcurrencyToken? expected,
        OperationScope scope,
        ILogger? logger,
        CancellationToken ct);

    /// <summary>
    /// Replaces the entity with the item's key through the update hooks: every property a caller may set gets the
    /// item's value; keys, generated values, concurrency tokens, shadow properties, owned collections and complex
    /// properties keep the values the database holds. The item itself is only read, never tracked.
    /// </summary>
    /// <param name="item">The item that holds the key and the new values.</param>
    /// <param name="expected">
    /// The concurrency token the caller read the entity with, if any: the write is refused with
    /// <see cref="ProblemKind.PreconditionFailed"/>, before any hook runs, when the entity no longer has it.
    /// </param>
    /// <param name="scope">The scope of the operation.</param>
    /// <param name="logger">Where failures are logged, if anywhere.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>The replaced entity and its concurrency token, or why the replace was stopped.</returns>
    /// <exception cref="ArgumentException">A token is expected of an entity type without concurrency tokens.</exception>
    internal abstract Task<WriteResult> ReplaceAsync(
        object item,
        ConcurrencyToken? expected,
        OperationScope scope,
        ILogger? logger,
        CancellationToken ct);

    /// <summary>
    /// Deletes the entity with the key through the delete hooks. A wrapper may take over, as a soft delete does; the
    /// result's item is the entity as it was found, and its token is always <see langword="null"/>.
    /// </summary>
    /// <param name="key">The key value; for a composite key an <see cref="object"/> array in key order.</param>
    /// <param name="expected">
    /// The concurrency token the caller read the entity with, if any: the write is refused with
    /// <see cref="ProblemKind.PreconditionFailed"/>, before any hook runs, when the entity no longer has it.
    /// </param>
    /// <param name="scope">The scope of the operation.</param>
    /// <param name="logger">Where failures are logged, if anywhere.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>The deleted entity, or why the delete was stopped.</returns>
    /// <exception cref="ArgumentException">
    /// The key does not match the entity's key in arity or type, or a token is expected of an entity type without
    /// concurrency tokens.
    /// </exception>
    internal abstract Task<WriteResult> DeleteAsync(
        object key,
        ConcurrencyToken? expected,
        OperationScope scope,
        ILogger? logger,
        CancellationToken ct);

    /// <summary>
    /// Calls the visitor with the entity type closed.
    /// </summary>
    /// <typeparam name="TResult">The visitor's result type.</typeparam>
    /// <param name="visitor">The visitor.</param>
    /// <returns>What the visitor returns.</returns>
    internal abstract TResult Accept<TResult>(IEntityBindingVisitor<TResult> visitor);

    /// <summary>
    /// Reads entities again by their keys, untracked, through the root filters (<see cref="Operation.Read"/>), so that
    /// what an operation returns is what the database holds and the caller may see. Entities the filters hide, and
    /// <see langword="null"/> items, are dropped; the others keep their order. Each entity read carries its
    /// concurrency token in the <see cref="TokenTable"/>, as a read with <see cref="ApiQuery{T}.WithConcurrencyTokens"/>
    /// gives it, and has its hidden properties reset in place (<see cref="HiddenValues"/>), since it leaves the
    /// operation for its caller. With a <paramref name="projection"/> each entity is instead read as a new entity that
    /// carries only what the selection names, its navigations guarded by the filters the session collected
    /// (<see cref="ProjectionBuilder"/>); it carries its tokens only when the selection reads them, and holds no hidden
    /// property, since a selection cannot name one.
    /// </summary>
    /// <param name="model">The hook table, whose configuration says which properties are hidden.</param>
    /// <param name="items">The entities the operation returned; only their keys are read.</param>
    /// <param name="scope">The scope to read in; its filters see its <see cref="OperationScope.Invocation"/>.</param>
    /// <param name="cap">The largest number of items that may be read again.</param>
    /// <param name="operationName">The name of the operation, for the message.</param>
    /// <param name="asArray">Whether to give the entities as an array of the entity type, for a result declared as one.</param>
    /// <param name="projection">
    /// The selection of the entity type to read, the guard session it was analysed with at the root and prepared, and
    /// the most elements of every collection it reaches; <see langword="null"/> to read whole entities.
    /// </param>
    /// <param name="cancellationToken">Signals cancellation.</param>
    /// <returns>
    /// The entities read, as a <see cref="List{T}"/> of the entity type, or an array of it when
    /// <paramref name="asArray"/> is set; both are an <see cref="IReadOnlyList{T}"/> of the entity type.
    /// </returns>
    /// <exception cref="InvalidOperationException">There are more items than <paramref name="cap"/>.</exception>
    internal abstract Task<IReadOnlyList<object>> RereadAsync(
        ApiModel model,
        IReadOnlyList<object?> items,
        OperationScope scope,
        int cap,
        string operationName,
        bool asArray,
        (EntitySelection Selection, GuardSession Session, int? CollectionLimit)? projection,
        CancellationToken cancellationToken);
}
