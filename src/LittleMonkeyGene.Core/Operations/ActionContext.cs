using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene;

/// <summary>
/// What an action can reach while it runs: the reads and writes of the API inside the action's unit of work, the
/// database context, and callbacks to run after the commit. It can be used only until the action returns.
/// </summary>
public sealed class ActionContext : FunctionContext
{
    internal ActionContext(OperationState state)
        : base(state)
    {
    }

    /// <summary>
    /// Gets the reads and writes of the API, run for the caller of the action inside its unit of work.
    /// </summary>
    public new IActionApi Api => OperationState.Require(State.ActionApi, nameof(Api));

    /// <summary>
    /// Gets the database context of the action.
    /// </summary>
    public DbContext Db => OperationState.Require(State.Db, nameof(Db));

    /// <summary>
    /// Registers a callback that runs after the action's unit of work has committed.
    /// </summary>
    /// <param name="callback">The callback.</param>
    public void AfterCommit(Func<CancellationToken, ValueTask> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        OperationState.Require(State.AfterCommit, nameof(AfterCommit))(callback);
    }
}
