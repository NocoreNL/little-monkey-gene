namespace LittleMonkeyGene;

/// <summary>
/// Builds the contexts hooks receive, so that what every context carries from the operation's scope is set in one place.
/// </summary>
internal static class HookContexts
{
    /// <summary>
    /// Builds the context of an authorizer.
    /// </summary>
    /// <param name="scope">The services, database context and caller of the operation.</param>
    /// <param name="entityType">The entity type, or the operation class, the context names.</param>
    /// <param name="operation">The operation to authorize.</param>
    /// <param name="cancellationToken">Signals cancellation.</param>
    /// <returns>The context.</returns>
    internal static AuthorizeContext Authorize(
        OperationScope scope,
        Type entityType,
        Operation operation,
        CancellationToken cancellationToken)
        => new()
        {
            User = scope.User,
            DbContext = scope.DbContext,
            EntityType = entityType,
            CancellationToken = cancellationToken,
            Items = scope.Items,
            Invocation = scope.Invocation,
            Operation = operation,
        };

    /// <summary>
    /// Builds the context of a read, or of locating the target of a write.
    /// </summary>
    /// <param name="scope">The services, database context and caller of the operation.</param>
    /// <param name="entityType">The entity type read.</param>
    /// <param name="path">The navigations from the request root to the occurrence; empty at the root.</param>
    /// <param name="operation">The operation the entities are read for.</param>
    /// <param name="cancellationToken">Signals cancellation.</param>
    /// <returns>The context.</returns>
    internal static ReadContext Read(
        OperationScope scope,
        Type entityType,
        IReadOnlyList<NavigationHop> path,
        Operation operation,
        CancellationToken cancellationToken)
        => new()
        {
            User = scope.User,
            DbContext = scope.DbContext,
            EntityType = entityType,
            CancellationToken = cancellationToken,
            Items = scope.Items,
            Invocation = scope.Invocation,
            Path = path,
            Operation = operation,
        };

    /// <summary>
    /// Builds the context of a write to an entity; the changed properties and original values are set per attempt.
    /// </summary>
    /// <typeparam name="T">The entity type being written.</typeparam>
    /// <param name="scope">The services, database context and caller of the operation.</param>
    /// <param name="operation">The write that is being performed.</param>
    /// <param name="cancellationToken">Signals cancellation.</param>
    /// <returns>The context.</returns>
    internal static WriteContext<T> Write<T>(
        OperationScope scope,
        Operation operation,
        CancellationToken cancellationToken)
        where T : class
        => new()
        {
            User = scope.User,
            DbContext = scope.DbContext,
            EntityType = typeof(T),
            CancellationToken = cancellationToken,
            Items = scope.Items,
            Invocation = scope.Invocation,
            Operation = operation,
        };
}
