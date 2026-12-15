using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// A caller that functions and actions are invoked through: one that runs each of its calls as an operation of its
/// own. The caller an operation's body uses runs its calls as steps of that operation, and cannot invoke another.
/// </summary>
internal interface IOperationCaller : IApiCaller
{
    /// <summary>
    /// Gets where failures that must not change a result are logged, such as a failing after-commit hook, if anywhere.
    /// </summary>
    ILogger? Logger { get; }

    /// <summary>
    /// Invokes a function or an action as one operation: authorized, bound, run and its result shaped, as
    /// <see cref="FunctionRunner"/> describes for a function and <see cref="ActionRunner"/> for an action. Adapters
    /// invoke every operation here.
    /// </summary>
    /// <param name="call">The operation, its arguments and what it is bound to.</param>
    /// <param name="cancellationToken">Signals cancellation of the operation.</param>
    /// <returns>The materialised result, or the problem that stopped the operation.</returns>
    Task<ApiResult<OperationOutcome>> InvokeAsync(OperationCall call, CancellationToken cancellationToken);

    /// <summary>
    /// Starts a query over the result of a composable function: the function's body runs inside the read that each
    /// terminal call starts, and its query gets the root filters of <typeparamref name="T"/> again, collected without
    /// the invocation. Adapters compose every composable function here.
    /// </summary>
    /// <typeparam name="T">The entity type the function's query yields.</typeparam>
    /// <param name="call">The composable function, its arguments and what it is bound to.</param>
    /// <returns>The query description, which runs on this caller.</returns>
    /// <exception cref="ArgumentException">
    /// The operation does not return <see cref="IQueryable{T}"/> of <typeparamref name="T"/>.
    /// </exception>
    ApiQuery<T> Compose<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(OperationCall call)
        where T : class;
}
