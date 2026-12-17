using System.Runtime.ExceptionServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// Runs one unit of work in a transaction of its own, under the context's execution strategy: an action, or a
/// standalone write as a unit of one write. Every retry starts from the change tracker as it was before the unit, with
/// the unit's state reset; the first attempt starts from the tracker as it is. Each attempt opens the transaction and
/// runs the unit's work. Work that stopped with a problem, a write of the unit
/// that failed after its hooks started, a save the work swallowed, or a result the caller may not read rolls the
/// attempt back; otherwise the changes left are saved and the unit commits. A save the database refused is answered
/// as a problem only once the strategy has given up. After the commit the queued after-commit hooks of the unit's
/// writes run in the order of the writes, then <see cref="CommittedAsync"/>, then the queued leaves.
/// </summary>
/// <typeparam name="TResult">What the unit's work gives.</typeparam>
internal abstract class UnitTransaction<TResult>
    where TResult : class
{
    private readonly DbContext _db;
    private readonly UnitOfWork _unit;

    /// <summary>
    /// Initializes a new instance of the <see cref="UnitTransaction{TResult}"/> class.
    /// </summary>
    /// <param name="db">The database context the unit writes through.</param>
    /// <param name="unit">The unit of work its writes report to.</param>
    /// <param name="logger">Where a refused save and failures after the commit are logged, if anywhere.</param>
    protected UnitTransaction(DbContext db, UnitOfWork unit, ILogger? logger)
    {
        _db = db;
        _unit = unit;
        Logger = logger;
    }

    /// <summary>
    /// Gets what a refused save that poisoned no write of the unit is logged as: the save of what the work changed
    /// directly, left after its writes.
    /// </summary>
    protected abstract string DirectChanges { get; }

    /// <summary>
    /// Gets where a refused save and failures after the commit are logged, if anywhere.
    /// </summary>
    protected ILogger? Logger { get; }

    /// <summary>
    /// Runs the unit: every attempt in a transaction of its own, then, once one has committed, what waits for the commit.
    /// </summary>
    /// <param name="cancellationToken">Signals cancellation.</param>
    /// <returns>What the committed attempt gave, or the problem the unit was stopped by.</returns>
    internal async Task<(Problem? Problem, TResult? Result)> RunAsync(CancellationToken cancellationToken)
    {
        // What the context tracked before the unit, all unchanged: every retry starts from exactly this.
        var snapshot = TrackerSnapshot.Take(_db);
        var retry = false;

        (Problem? Problem, TResult? Result) outcome;
        try
        {
            outcome = await _db.Database.CreateExecutionStrategy().ExecuteAsync(
                attemptToken =>
                {
                    var isRetry = retry;
                    retry = true;
                    return AttemptInTransactionAsync(snapshot, isRetry, attemptToken);
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException exception)
        {
            // Only now, once the strategy has given up: a transient fault is retried first. The attempt rolled back
            // and restored the tracker. Without a poisoned write, what failed was the save of the direct changes left.
            return (WriteRunner.SaveFailed(exception, _unit.PoisonedBy ?? DirectChanges, Logger), null);
        }

        var (problem, result) = outcome;
        if (problem is not null)
        {
            return (problem, null);
        }

        // The hooks of the unit's writes first, in the order of the writes; their failures change nothing.
        foreach (var committed in _unit.AfterCommit)
        {
            await committed(Logger).ConfigureAwait(false);
        }

        await CommittedAsync(result!, cancellationToken).ConfigureAwait(false);

        // Only once everything after the commit has seen the real values do the entities the unit's writes handed back
        // get the defaults of their hidden properties, and leave the context: no later save stores them. The entities
        // are the context's tracked instances: when this unit runs from a committed hook of an outer write to the
        // same entity, the outer write's later hooks see the defaults (nothing is stored).
        foreach (var leave in _unit.Leaving)
        {
            leave();
        }

        return (null, result);
    }

    /// <summary>
    /// Runs one attempt's work inside the transaction, before the final save: everything here runs again on a retry.
    /// </summary>
    /// <param name="attemptToken">Signals cancellation of the attempt.</param>
    /// <returns>The problem that stopped the work, or what it gave.</returns>
    protected abstract Task<(Problem? Problem, TResult? Result)> AttemptAsync(CancellationToken attemptToken);

    /// <summary>
    /// Authorizes what the unit gives, before anything is committed; it runs only when neither the work nor the unit
    /// has a problem.
    /// </summary>
    /// <param name="attemptToken">Signals cancellation of the attempt.</param>
    /// <returns>The denial, or <see langword="null"/>; <see langword="null"/> unless overridden.</returns>
    protected virtual ValueTask<Problem?> AuthorizeResultAsync(CancellationToken attemptToken) => ValueTask.FromResult<Problem?>(null);

    /// <summary>
    /// Completes what the attempt gave, in the transaction after the final save and before the commit.
    /// </summary>
    /// <param name="result">What the attempt's work gave.</param>
    /// <param name="attemptToken">Signals cancellation of the attempt.</param>
    /// <returns>What the unit gives; <paramref name="result"/> unless overridden.</returns>
    protected virtual Task<TResult> CompleteAsync(TResult result, CancellationToken attemptToken) => Task.FromResult(result);

    /// <summary>
    /// Runs what the unit itself does after the commit, after the queued after-commit hooks of its writes and before
    /// they leave the context.
    /// </summary>
    /// <param name="result">What the committed attempt gave.</param>
    /// <param name="cancellationToken">Signals cancellation of the unit.</param>
    /// <returns>A task that completes when it has run; nothing unless overridden.</returns>
    protected virtual Task CommittedAsync(TResult result, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// Runs one attempt of the unit, inside the execution strategy.
    /// </summary>
    /// <param name="snapshot">What the context tracked before the unit.</param>
    /// <param name="retry">Whether an earlier attempt ran: only then are the tracker and the unit's state put back.</param>
    /// <param name="attemptToken">Signals cancellation of the attempt.</param>
    /// <returns>What the committed attempt gave, or the problem it rolled back for.</returns>
    private async Task<(Problem? Problem, TResult? Result)> AttemptInTransactionAsync(TrackerSnapshot snapshot, bool retry, CancellationToken attemptToken)
    {
        // A retry starts from what the host had, never from what a failed attempt left: the tracker restored first,
        // so that the items an earlier attempt inserted are no longer tracked when their generated values are reset.
        // The first attempt starts from the tracker as it is: nothing ran since the snapshot, and restoring it would
        // make the original values of an entry the current ones, losing a change the host made while automatic
        // change detection was off.
        if (retry)
        {
            snapshot.Restore();
            _unit.ResetAttempt();
        }

        var transaction = await _db.Database.BeginTransactionAsync(attemptToken).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            try
            {
                var (problem, result) = await AttemptAsync(attemptToken).ConfigureAwait(false);

                // Work that caught the exception of a failed save and returned success must not commit: the exception
                // leaves as if the work had not caught it, so the strategy retries a transient one and the unit maps
                // the rest as a write's failed save.
                if (problem is null && _unit.PoisonedWith is { } swallowed)
                {
                    ExceptionDispatchInfo.Throw(swallowed);
                }

                // A write that failed after its hooks started fails the unit whatever the work returned; work that
                // returned a problem of its own keeps it, work that returned success answers the write's problem. A
                // result the caller may not read is refused before anything is committed.
                problem ??= _unit.FailedProblem ?? await AuthorizeResultAsync(attemptToken).ConfigureAwait(false);
                if (problem is not null)
                {
                    await transaction.RollbackAsync(attemptToken).ConfigureAwait(false);
                    snapshot.Restore();
                    return (problem, null);
                }

                if (_db.ChangeTracker.HasChanges())
                {
                    await _db.SaveChangesAsync(attemptToken).ConfigureAwait(false);
                }

                result = await CompleteAsync(result!, attemptToken).ConfigureAwait(false);
                await transaction.CommitAsync(attemptToken).ConfigureAwait(false);
                return (null, result);
            }
            catch
            {
                snapshot.Restore();
                throw;
            }
        }
    }
}
