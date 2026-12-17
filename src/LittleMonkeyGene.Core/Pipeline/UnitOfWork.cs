using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// The state of one attempt of a unit of work: the writes of an action that share one transaction the action runner
/// owns. Writes inside the unit report here instead of committing or rolling back themselves: a write that fails
/// after its hooks started fails the unit, a failed save poisons it, and the after-commit hooks wait in its queue
/// until the runner has committed.
/// </summary>
/// <param name="operationName">The name of the operation the unit runs, for messages.</param>
internal sealed class UnitOfWork(string operationName)
{
    private readonly List<Action> _retryResets = [];

    /// <summary>
    /// Gets a value indicating whether a write of this attempt failed after its hooks started, so that the unit rolls
    /// back whatever the body returns.
    /// </summary>
    internal bool Failed => FailedProblem is not null;

    /// <summary>
    /// Gets the problem of the first write that failed the unit, or <see langword="null"/> while none has.
    /// </summary>
    internal Problem? FailedProblem { get; private set; }

    /// <summary>
    /// Gets what the failed save saved (the entity set of a write, or the pending direct changes a write flushed first),
    /// or <see langword="null"/> while no save has failed.
    /// </summary>
    internal string? PoisonedBy { get; private set; }

    /// <summary>
    /// Gets what the failed save threw, so that the unit's owner can answer it when the body swallowed it, or
    /// <see langword="null"/> while no save has failed.
    /// </summary>
    internal Exception? PoisonedWith { get; private set; }

    /// <summary>
    /// Gets the after-commit hooks and callbacks of this attempt, in the order they are run once the unit commits.
    /// Each is given where failures are logged, if anywhere.
    /// </summary>
    internal List<Func<ILogger?, Task>> AfterCommit { get; } = [];

    /// <summary>
    /// Gets what runs once the unit has committed and all its after-commit work is done: each hooked write's reset of
    /// the hidden properties of the entity it handed back. Until then the entity keeps its real values, which the
    /// body, its later writes, the unit's saves and the after-commit hooks see; afterwards the context no longer tracks
    /// it, so no later save stores the defaults. Nothing here runs when the unit rolls back.
    /// </summary>
    internal List<Action> Leaving { get; } = [];

    /// <summary>
    /// Fails the unit; the first problem is the one kept.
    /// </summary>
    /// <param name="problem">Why a write of the unit failed.</param>
    internal void Fail(Problem problem) => FailedProblem ??= problem;

    /// <summary>
    /// Poisons the unit after a failed save: the database may have aborted or doomed its transaction, so nothing
    /// more may run in this attempt.
    /// </summary>
    /// <param name="saved">What the failed save saved: the entity set of a write, or the pending direct changes.</param>
    /// <param name="exception">What the failed save threw.</param>
    internal void Poison(string saved, Exception exception)
    {
        if (PoisonedBy is null)
        {
            (PoisonedBy, PoisonedWith) = (saved, exception);
        }
    }

    /// <summary>
    /// Throws when a save of this attempt has failed.
    /// </summary>
    /// <exception cref="InvalidOperationException">The unit is poisoned.</exception>
    internal void ThrowIfPoisoned()
    {
        if (PoisonedBy is not null)
        {
            throw new InvalidOperationException(
                $"The unit of work of operation {operationName} cannot be used after a failed save of {PoisonedBy}.");
        }
    }

    /// <summary>
    /// Registers what puts an item of this attempt back as the body gave it, should the attempt be retried: the values
    /// the database generated for an inserted item, which a retry must not insert again.
    /// </summary>
    /// <param name="reset">Puts the item back; it runs on an item the tracker no longer tracks.</param>
    internal void OnRetry(Action reset) => _retryResets.Add(reset);

    /// <summary>
    /// Starts a retry: puts back what the earlier attempt registered with <see cref="OnRetry"/>, drops the queued
    /// after-commit work and the <see cref="Leaving"/> resets, and clears the failed and poisoned flags. Called before
    /// every attempt but the first, once the tracker is restored, so that no item reset here is still tracked.
    /// </summary>
    internal void ResetAttempt()
    {
        foreach (var reset in _retryResets)
        {
            reset();
        }

        _retryResets.Clear();
        AfterCommit.Clear();
        Leaving.Clear();
        FailedProblem = null;
        PoisonedBy = null;
        PoisonedWith = null;
    }
}
