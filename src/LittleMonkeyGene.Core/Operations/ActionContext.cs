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
    /// <remarks>
    /// The entities its reads give carry the defaults of the properties the API configuration hides; a write hands back
    /// the tracked entity with its real values until the action has committed (see <see cref="IActionApi"/>). Never
    /// pass a read entity to <see cref="Db"/>'s <c>Update</c>: the commit would store the defaults over the values the
    /// database holds. Change it with <c>UpdateAsync</c> or <c>ReplaceAsync</c>, which keep them, or read it through
    /// <see cref="Db"/> when you change it directly.
    /// </remarks>
    public new IActionApi Api => State.Require(State.Api as IActionApi, nameof(Api));

    /// <summary>
    /// Gets the database context of the action.
    /// </summary>
    public DbContext Db => State.Require(State.Db, nameof(Db));

    /// <summary>
    /// Registers a callback that runs after the action's unit of work has committed.
    /// </summary>
    /// <param name="callback">The callback.</param>
    public void AfterCommit(Func<CancellationToken, ValueTask> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        State.Require(State.AfterCommit, nameof(AfterCommit))(callback);
    }
}
