using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// The write contract every write shares: guards, authorization, the hooks around one transactional write, and what
/// happens after it commits. A <see cref="WriteOperation{T}"/> supplies what differs between the writes.
/// </summary>
internal static class WriteRunner
{
    /// <summary>
    /// The problem of a write to an entity whose concurrency tokens are no longer those the caller or the write read
    /// it with.
    /// </summary>
    internal static readonly Problem ChangedSinceRead =
        new(ProblemKind.PreconditionFailed, "The entity was changed by someone else since it was read.");

    /// <summary>
    /// Runs one write through the hooks of its binding.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="operation">The write to run.</param>
    /// <param name="scope">The scope of the operation.</param>
    /// <param name="logger">Where failures after the commit are logged, if anywhere.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>The written item, or why the write was stopped.</returns>
    internal static async Task<WriteResult> RunAsync<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(
        WriteOperation<T> operation,
        OperationScope scope,
        ILogger? logger,
        CancellationToken ct)
        where T : class
    {
        var db = scope.DbContext;
        if (db.ChangeTracker.HasChanges())
        {
            // The write's SaveChanges would save them too, without their hooks; discarding them would lose the
            // host's work. Neither is the write's to decide.
            var (phrase, noun) = Describe(operation.Operation);
            throw new InvalidOperationException(
                $"The database context has pending changes, which {phrase} '{operation.Binding.SetName}' would save without their hooks. "
                + $"Save or discard them before the {noun}.");
        }

        if (operation.Check(db) is { } invalid)
        {
            return new WriteResult(invalid, null);
        }

        var denied = await operation.Binding.AuthorizeAsync(operation.Operation, scope, ct).ConfigureAwait(false);
        if (denied is not null)
        {
            return new WriteResult(denied, null);
        }

        var context = new WriteContext<T>
        {
            User = scope.User,
            DbContext = db,
            EntityType = typeof(T),
            CancellationToken = ct,
            Items = scope.Items,
            Operation = operation.Operation,
        };

        // What the context tracked before the write, all unchanged: a failed attempt restores exactly this.
        var tracked = db.ChangeTracker.Entries().Select(e => (Entry: e, Values: e.CurrentValues.Clone())).ToList();

        // The execution strategy may run this more than once, so everything before the commit must be repeatable.
        (Problem? Problem, T? Target) outcome;
        try
        {
            outcome = await db.Database.CreateExecutionStrategy().ExecuteAsync(
                async Task<(Problem? Problem, T? Target)> (attemptCt) =>
                {
                    var transaction = await db.Database.BeginTransactionAsync(attemptCt).ConfigureAwait(false);
                    await using (transaction.ConfigureAwait(false))
                    {
                        try
                        {
                            var (rejected, target) = await RunUntilCommitAsync(operation, context, scope, attemptCt).ConfigureAwait(false);
                            if (rejected is null)
                            {
                                await transaction.CommitAsync(attemptCt).ConfigureAwait(false);
                                return (null, target);
                            }

                            await transaction.RollbackAsync(attemptCt).ConfigureAwait(false);
                            Restore(db, tracked);
                            return (rejected, default(T));
                        }
                        catch
                        {
                            Restore(db, tracked);
                            throw;
                        }
                    }
                },
                ct).ConfigureAwait(false);
        }
        catch (DbUpdateException e)
        {
            // Only now, once the strategy has given up: a transient fault wrapped in it is retried first. The
            // tracker was restored by the attempt and the transaction rolled back.
            return new WriteResult(SaveFailed(e, operation.Binding.SetName, logger), null);
        }

        var (problem, written) = outcome;
        if (problem is not null)
        {
            return new WriteResult(problem, null);
        }

        // The token as committed, before the after-commit hooks could change the entity. A deleted entity has none:
        // it is no longer tracked.
        var token = operation.Operation == Operation.Delete ? null : TokenOf(db, written!);
        await operation.CommittedAsync(written!, context, scope.Services, logger).ConfigureAwait(false);
        return new WriteResult(null, written, token);
    }

    /// <summary>
    /// Reads the concurrency token of a tracked entity from its entry, shadow tokens included.
    /// </summary>
    /// <param name="db">The database context that tracks the entity.</param>
    /// <param name="entity">The entity.</param>
    /// <returns>The token, or <see langword="null"/> when the entity type has no concurrency tokens.</returns>
    internal static ConcurrencyToken? TokenOf(DbContext db, object entity)
    {
        var entry = db.Entry(entity);
        var tokens = ConcurrencyTokens.Of(entry.Metadata);
        return tokens.Count == 0 ? null : ConcurrencyToken.From([.. tokens.Select(t => entry.Property(t).CurrentValue)]);
    }

    private static Problem SaveFailed(DbUpdateException exception, string setName, ILogger? logger)
    {
        if (logger is not null)
        {
            Log.SaveFailed(logger, exception, setName);
        }

        return exception is DbUpdateConcurrencyException
            ? ChangedSinceRead
            : new Problem(ProblemKind.Conflict, "The change conflicts with data the database holds, such as a duplicate key or a row that still refers to this one.");
    }

    private static (string Phrase, string Noun) Describe(Operation operation) => operation switch
    {
        Operation.Insert => ("an insert into", "insert"),
        Operation.Update => ("an update of", "update"),
        Operation.Delete => ("a delete from", "delete"),
        _ => ("a write to", "write"),
    };

    /// <summary>
    /// Undoes what a failed write attempt did to the change tracker: entities it began tracking are detached, and
    /// those tracked before it get back their values and the unchanged state, even if a hook saved changes to them
    /// in the rolled-back transaction.
    /// </summary>
    /// <param name="db">The database context of the operation.</param>
    /// <param name="tracked">The entries tracked before the write, with their values then.</param>
    private static void Restore(DbContext db, List<(EntityEntry Entry, PropertyValues Values)> tracked)
    {
        var before = tracked.Select(t => t.Entry.Entity).ToHashSet(ReferenceEqualityComparer.Instance);
        foreach (var entry in db.ChangeTracker.Entries().ToList())
        {
            if (!before.Contains(entry.Entity))
            {
                entry.State = EntityState.Detached;
            }
        }

        foreach (var (entry, values) in tracked)
        {
            entry.CurrentValues.SetValues(values);
            entry.OriginalValues.SetValues(values);
            entry.State = EntityState.Unchanged;
        }
    }

    private static async Task<(Problem? Problem, T? Target)> RunUntilCommitAsync<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(
        WriteOperation<T> operation,
        WriteContext<T> context,
        OperationScope scope,
        CancellationToken ct)
        where T : class
    {
        var db = context.DbContext;
        var services = scope.Services;

        var (missing, located) = await operation.LocateAsync(context, scope, ct).ConfigureAwait(false);
        if (located is not { } target)
        {
            return (missing ?? throw new InvalidOperationException($"The write to '{operation.Binding.SetName}' found neither a target nor a problem."), null);
        }

        operation.Apply(target, context);

        var before = await operation.BeforeAsync(target, context, services).ConfigureAwait(false);
        if (before.IsRejected)
        {
            return (before.Problem, null);
        }

        if (operation.Validates)
        {
            var validated = await operation.ValidateAsync(target, context, services).ConfigureAwait(false);
            if (validated.IsRejected)
            {
                return (validated.Problem, null);
            }
        }

        // Wrappers nest around the staging of the change; the first in order is the outermost.
        var reached = false;
        var step = operation.Wrap(
            target,
            context,
            services,
            () =>
            {
                reached = true;
                return operation.StageInnermost(target, db);
            });
        var staged = await step().ConfigureAwait(false);
        if (staged.IsRejected)
        {
            return (staged.Problem, null);
        }

        if (!reached)
        {
            operation.Unstaged(target, db);
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        var after = await operation.AfterAsync(target, context, services).ConfigureAwait(false);
        if (after.IsRejected)
        {
            return (after.Problem, null);
        }

        // After-steps may stage further changes; they are saved in the same transaction and run no hooks.
        if (db.ChangeTracker.HasChanges())
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        return (null, target);
    }
}
