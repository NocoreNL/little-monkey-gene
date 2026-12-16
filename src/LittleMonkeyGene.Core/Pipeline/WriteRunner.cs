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
    /// What a poisoned unit names when the failed save was the flush of the unit's own direct changes, before a write.
    /// </summary>
    private const string PendingDirectChanges = "the pending direct changes";

    /// <summary>
    /// Runs one write through the hooks of its binding. Outside a unit of work the write refuses pending changes and
    /// owns its transaction, retries and after-commit hooks. Inside one (<see cref="OperationScope.Unit"/>) it flushes
    /// pending changes, runs in the unit's transaction, fails the unit when it is rejected after its hooks started,
    /// poisons it when a save throws (the exception leaves unconverted), and queues its after-commit hooks.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="operation">The write to run.</param>
    /// <param name="scope">The scope of the operation.</param>
    /// <param name="logger">Where failures after the commit are logged, if anywhere.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>The written item, or why the write was stopped.</returns>
    /// <exception cref="InvalidOperationException">
    /// Outside a unit, the context has pending changes; inside one, the unit is poisoned by an earlier failed save.
    /// </exception>
    /// <remarks>
    /// The entity a write hands back leaves the pipeline for its caller: after the last committed hook its hidden
    /// properties are reset in place and the context stops tracking it (<see cref="HiddenValues.Release"/>), so that
    /// no later save stores the defaults. Inside a unit that happens once the unit has committed and run its
    /// after-commit work (<see cref="UnitOfWork.Leaving"/>). The caller's own object of an insert that is stopped, or
    /// throws, once located gets the defaults too; an insert refused before (pending changes) leaves it untouched.
    /// Detaching does not clear navigations: a graph the host loaded in the same context still holds the reset entity,
    /// and re-attaching that graph (<c>Update</c>, <c>Attach</c>) would track it as modified and store the defaults.
    /// A host reloads such a graph instead. And since the entity is the context's tracked instance, a committed hook
    /// that invokes an action which writes the same entity on the same context has it reset by that action's write: the
    /// hooks after it see the defaults. Nothing is stored either way.
    /// </remarks>
    internal static async Task<WriteResult> RunAsync<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(
        WriteOperation<T> operation,
        OperationScope scope,
        ILogger? logger,
        CancellationToken ct)
        where T : class
    {
        WriteResult result;
        try
        {
            result = await RunWriteAsync(operation, scope, logger, ct).ConfigureAwait(false);
        }
        catch
        {
            LeaveCallerItem(operation, scope.DbContext);
            throw;
        }

        if (result.Problem is not null)
        {
            LeaveCallerItem(operation, scope.DbContext);
        }

        return result;
    }

    /// <summary>
    /// Maps a save that failed in the database, once no retry is left, to the problem a write answers, and logs it.
    /// </summary>
    /// <param name="exception">The failure.</param>
    /// <param name="setName">What the save saved, for the log.</param>
    /// <param name="logger">Where the failure is logged, if anywhere.</param>
    /// <returns><see cref="ChangedSinceRead"/> for a concurrency failure; otherwise a conflict.</returns>
    internal static Problem SaveFailed(DbUpdateException exception, string setName, ILogger? logger)
    {
        if (logger is not null)
        {
            Log.SaveFailed(logger, exception, setName);
        }

        return exception is DbUpdateConcurrencyException
            ? ChangedSinceRead
            : new Problem(ProblemKind.Conflict, "The change conflicts with data the database holds, such as a duplicate key or a row that still refers to this one.");
    }

    /// <summary>
    /// Takes what the context tracks, with the current values of each entry, for <see cref="Restore"/>.
    /// </summary>
    /// <param name="db">The database context of the operation.</param>
    /// <returns>The tracked entries with their values now.</returns>
    internal static List<(EntityEntry Entry, PropertyValues Values)> Snapshot(DbContext db)
        => db.ChangeTracker.Entries().Select(e => (Entry: e, Values: e.CurrentValues.Clone())).ToList();

    /// <summary>
    /// Undoes what a failed write attempt did to the change tracker: entities it began tracking are detached, and
    /// those tracked before it get back their values and the unchanged state, even if a hook saved changes to them
    /// in the rolled-back transaction.
    /// </summary>
    /// <param name="db">The database context of the operation.</param>
    /// <param name="tracked">The entries tracked before the write, with their values then.</param>
    internal static void Restore(DbContext db, List<(EntityEntry Entry, PropertyValues Values)> tracked)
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

    /// <summary>
    /// Reads the concurrency token of a written entity in the database, inside the write's transaction, so that it is
    /// the token a read gives: the store may keep a value otherwise than the entity holds it (a <see cref="DateTime"/>
    /// without its kind, a decimal with less precision), and a row version is generated there. The tokens are those
    /// of <typeparamref name="T"/>, the set's type, whatever the entity's own type.
    /// </summary>
    /// <typeparam name="T">The entity type of the set the write goes through.</typeparam>
    /// <param name="db">The database context that tracks the entity.</param>
    /// <param name="entity">The written entity.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>
    /// The token, or <see langword="null"/> when <typeparamref name="T"/> has no concurrency tokens or no key, or the
    /// row is gone.
    /// </returns>
    internal static async Task<ConcurrencyToken?> ReadTokenAsync<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(
        DbContext db,
        T entity,
        CancellationToken ct)
        where T : class
    {
        var type = db.Model.FindEntityType(typeof(T))
            ?? throw new InvalidOperationException($"{typeof(T).Name} is not an entity type of {db.GetType().Name}.");
        var tokens = ConcurrencyTokens.Of(type);
        if (tokens.Count == 0 || type.FindPrimaryKey() is not { } key)
        {
            return null;
        }

        // The query filters of the model do not apply: the row was just written, whatever a filter would show.
        var entry = db.Entry(entity);
        var values = key.Properties.Select(p => entry.Property(p).CurrentValue!).ToList();
        var row = QueryOperators.Where(QueryOperators.IgnoreAutoIncludes(db.Set<T>()).IgnoreQueryFilters(), KeyPredicate.For<T>(key.Properties, values));
        var read = await QueryOperators.FirstOrDefaultAsync(QueryOperators.Select(row, ConcurrencyTokens.Reader<T>(tokens)), ct)
            .ConfigureAwait(false);
        return read is null ? null : ConcurrencyToken.From(read.ToList());
    }

    /// <summary>
    /// Saves the changes of the context. Inside a unit, a save that throws poisons the unit, whatever the exception:
    /// the database may have aborted or doomed the unit's transaction. The exception leaves unconverted; the unit's
    /// owner decides what it becomes.
    /// </summary>
    /// <param name="db">The database context of the operation.</param>
    /// <param name="unit">The unit the write runs inside, or <see langword="null"/>.</param>
    /// <param name="saved">What the save saves, which the poisoned unit names: the write's entity set, or the pending direct changes.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A task that completes when the changes are saved.</returns>
    private static async Task SaveAsync(DbContext db, UnitOfWork? unit, string saved, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (unit is not null)
        {
            unit.Poison(saved, exception);
            throw;
        }
    }

    private static (string Phrase, string Noun) Describe(Operation operation) => operation switch
    {
        Operation.Insert => ("an insert into", "insert"),
        Operation.Update => ("an update of", "update"),
        Operation.Delete => ("a delete from", "delete"),
        _ => ("a write to", "write"),
    };

    /// <summary>
    /// Runs one attempt of the write up to its commit: locate, apply, before-steps, validators, wrappers around the
    /// staging, save, after-steps and their save, and the committed token. The caller owns the transaction: the
    /// <see cref="WriteRunner"/> for a write of its own, or the unit of work the write runs inside.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="operation">The write to run.</param>
    /// <param name="context">The context of the write.</param>
    /// <param name="scope">The scope of the operation; inside a unit, rejections after the locate fail it and a failed save poisons it.</param>
    /// <param name="ct">The cancellation token of the attempt.</param>
    /// <returns>Why the write was stopped, or the written entity and its token.</returns>
    private static async Task<(Problem? Problem, T? Target, ConcurrencyToken? Token)> RunUntilCommitAsync<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(
        WriteOperation<T> operation,
        WriteContext<T> context,
        OperationScope scope,
        CancellationToken ct)
        where T : class
    {
        var db = context.DbContext;
        var services = scope.Services;
        var unit = scope.Unit;

        var (missing, located) = await operation.LocateAsync(context, scope, ct).ConfigureAwait(false);
        if (located is not { } target)
        {
            return (missing ?? throw new InvalidOperationException($"The write to '{operation.Binding.SetName}' found neither a target nor a problem."), null, null);
        }

        // From here on the write's hooks run: inside a unit, a rejection fails the unit.
        operation.Apply(target, context);

        var before = await operation.Hooks.BeforeAsync(target, context, services).ConfigureAwait(false);
        if (before.IsRejected)
        {
            return Rejected(before);
        }

        if (operation.Validates)
        {
            var validated = await operation.ValidateAsync(target, context, services).ConfigureAwait(false);
            if (validated.IsRejected)
            {
                return Rejected(validated);
            }
        }

        // Wrappers nest around the staging of the change; the first in order is the outermost.
        var reached = false;
        var step = operation.Hooks.Wrap(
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
            return Rejected(staged);
        }

        if (!reached)
        {
            operation.Unstaged(target, db);
        }

        await SaveAsync(db, unit, operation.Binding.SetName, ct).ConfigureAwait(false);

        var after = await operation.Hooks.AfterAsync(target, context, services).ConfigureAwait(false);
        if (after.IsRejected)
        {
            return Rejected(after);
        }

        // After-steps may stage further changes; they are saved in the same transaction and run no hooks.
        if (db.ChangeTracker.HasChanges())
        {
            await SaveAsync(db, unit, operation.Binding.SetName, ct).ConfigureAwait(false);
        }

        // The token as committed, before the after-commit hooks could change the entity. A deleted entity has none.
        var token = operation.Operation == Operation.Delete ? null : await ReadTokenAsync(db, target, ct).ConfigureAwait(false);
        return (null, target, token);

        (Problem? Problem, T? Target, ConcurrencyToken? Token) Rejected(HookResult result)
        {
            var problem = result.Problem
                ?? throw new InvalidOperationException($"A rejection of the write to '{operation.Binding.SetName}' carries no problem.");
            unit?.Fail(problem);
            return (problem, null, null);
        }
    }

    /// <summary>
    /// Runs the write: <see cref="RunAsync"/> without what it does for the caller's own object of a write that was
    /// stopped or threw.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="operation">The write to run.</param>
    /// <param name="scope">The scope of the operation.</param>
    /// <param name="logger">Where failures after the commit are logged, if anywhere.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>The written item, or why the write was stopped.</returns>
    private static async Task<WriteResult> RunWriteAsync<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(
        WriteOperation<T> operation,
        OperationScope scope,
        ILogger? logger,
        CancellationToken ct)
        where T : class
    {
        var db = scope.DbContext;
        var unit = scope.Unit;
        if (unit is not null)
        {
            // The pending changes are the unit's own direct writes: they are saved first, so that the write's save
            // holds only what its own hooks staged and saw.
            unit.ThrowIfPoisoned();
            if (db.ChangeTracker.HasChanges())
            {
                await SaveAsync(db, unit, PendingDirectChanges, ct).ConfigureAwait(false);
            }
        }
        else if (db.ChangeTracker.HasChanges())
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
            Invocation = scope.Invocation,
            Operation = operation.Operation,
        };

        if (unit is not null)
        {
            // The unit owns the transaction, the execution strategy and the attempt's snapshot; it commits, and runs
            // the queued after-commit hooks, once its body has succeeded. This write still puts the tracker back as it
            // found it (all unchanged, after the flush) when it stops or throws: otherwise the next write's flush would
            // save what this one applied or staged, without its hooks. What an after-step rejection already saved stays
            // in the transaction; the unit is failed, and its owner rolls it back.
            var unitTracked = Snapshot(db);
            (Problem? Problem, T? Target, ConcurrencyToken? Token) attempt;
            try
            {
                attempt = await RunUntilCommitAsync(operation, context, scope, ct).ConfigureAwait(false);
            }
            catch
            {
                Restore(db, unitTracked);
                throw;
            }

            var (rejected, target, token) = attempt;
            if (rejected is not null)
            {
                Restore(db, unitTracked);
                return new WriteResult(rejected, null);
            }

            unit.AfterCommit.Add(log => operation.Hooks.CommittedAsync(target!, context, scope.Services, log));

            // The unit saves again after this write (its direct changes, its later writes), and its after-commit hooks
            // see the real value: the entity is handed back only once all of that is done.
            unit.Leaving.Add(() => Leave(operation, db, target!));
            return new WriteResult(null, target, token);
        }

        // What the context tracked before the write, all unchanged: a failed attempt restores exactly this.
        var tracked = Snapshot(db);

        // The execution strategy may run this more than once, so everything before the commit must be repeatable.
        (Problem? Problem, T? Target, ConcurrencyToken? Token) outcome;
        try
        {
            outcome = await db.Database.CreateExecutionStrategy().ExecuteAsync(
                async Task<(Problem? Problem, T? Target, ConcurrencyToken? Token)> (attemptCt) =>
                {
                    var transaction = await db.Database.BeginTransactionAsync(attemptCt).ConfigureAwait(false);
                    await using (transaction.ConfigureAwait(false))
                    {
                        try
                        {
                            var (rejected, target, token) = await RunUntilCommitAsync(operation, context, scope, attemptCt).ConfigureAwait(false);
                            if (rejected is null)
                            {
                                await transaction.CommitAsync(attemptCt).ConfigureAwait(false);
                                return (null, target, token);
                            }

                            await transaction.RollbackAsync(attemptCt).ConfigureAwait(false);
                            Restore(db, tracked);
                            return (rejected, default(T), null);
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

        var (problem, written, writtenToken) = outcome;
        if (problem is not null)
        {
            return new WriteResult(problem, null);
        }

        // The last committed hook has seen the real value; only now is the entity handed back.
        await operation.Hooks.CommittedAsync(written!, context, scope.Services, logger).ConfigureAwait(false);
        Leave(operation, db, written!);
        return new WriteResult(null, written, writtenToken);
    }

    /// <summary>
    /// Hands a written entity back to its caller: its hidden properties get their defaults, in place, and the context
    /// stops tracking it, so that no later save stores them. A deleted entity is not handed back.
    /// </summary>
    /// <typeparam name="T">The entity type of the set the write went through.</typeparam>
    /// <param name="operation">The write.</param>
    /// <param name="db">The database context of the write.</param>
    /// <param name="entity">The written entity.</param>
    private static void Leave<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(WriteOperation<T> operation, DbContext db, T entity)
        where T : class
    {
        if (operation.Operation != Operation.Delete && db.Model.FindEntityType(typeof(T)) is { } type)
        {
            operation.Binding.Model.HiddenValues.Release(db, entity, type);
        }
    }

    /// <summary>
    /// Gives the caller's own object of a write that was stopped, or threw, the defaults of its hidden properties: a
    /// step may have set them. The tracker was restored, so the object is no longer tracked by the write.
    /// </summary>
    /// <typeparam name="T">The entity type of the set the write went through.</typeparam>
    /// <param name="operation">The write.</param>
    /// <param name="db">The database context of the write.</param>
    private static void LeaveCallerItem<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(WriteOperation<T> operation, DbContext db)
        where T : class
    {
        if (operation.CallerItem is { } item)
        {
            Leave(operation, db, item);
        }
    }
}
