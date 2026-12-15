using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// Where <see cref="EntityWrites"/> runs a write: the caller that decides which entity sets it may write, on which
/// scope, with which logger, and what a failure around the write means.
/// </summary>
internal interface IWriteHost
{
    /// <summary>
    /// Gets the hook table, which checks the items a write is given.
    /// </summary>
    ApiModel Model { get; }

    /// <summary>
    /// Runs one write on the binding of <typeparamref name="T"/>: the host finds the binding, refuses an entity set it
    /// may not write with <see cref="ProblemKind.NotFound"/>, and otherwise calls <paramref name="write"/> on its
    /// scope, with its logger.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="write">Runs the write on the binding, the scope and the logger it is given.</param>
    /// <param name="cancellationToken">Signals cancellation.</param>
    /// <returns>The outcome of the write, or the problem that stopped it before or around it.</returns>
    /// <exception cref="InvalidOperationException">The host cannot write now.</exception>
    Task<WriteResult> RunWriteAsync<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(
        Func<EntityBinding<T>, OperationScope, ILogger?, CancellationToken, Task<WriteResult>> write,
        CancellationToken cancellationToken)
        where T : class;
}
