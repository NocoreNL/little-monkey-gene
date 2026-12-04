using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// The insert's write contract: guards, authorization, the hooks around one transactional write, and what happens
/// after it commits.
/// </summary>
/// <typeparam name="T">The entity type.</typeparam>
internal static class InsertOperation<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>
    where T : class
{
    /// <summary>
    /// Inserts one item through the hooks of its binding.
    /// </summary>
    /// <param name="binding">The hooks of the entity type.</param>
    /// <param name="entity">The item to insert.</param>
    /// <param name="scope">The scope of the operation.</param>
    /// <param name="logger">Where failures after the commit are logged, if anywhere.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The written item, or why the write was stopped.</returns>
    internal static async Task<WriteResult> RunAsync(EntityBinding<T> binding, T entity, OperationScope scope, ILogger? logger, CancellationToken cancellationToken)
    {
        var db = scope.DbContext;
        if (db.ChangeTracker.HasChanges())
        {
            // The insert's SaveChanges would write them too, without their hooks; discarding them would lose the
            // host's work. Neither is the insert's to decide.
            throw new InvalidOperationException(
                $"The database context has pending changes, which an insert into '{binding.SetName}' would save without their hooks. "
                + "Save or discard them before the insert.");
        }

        if (FindRelatedEntity(db, entity) is { } navigation)
        {
            return new WriteResult(
                new Problem(
                    ProblemKind.Invalid,
                    $"An item for '{binding.SetName}' must not carry related entities; set the foreign key instead (navigation '{navigation}')."),
                null);
        }

        var denied = await binding.AuthorizeAsync(Operation.Insert, scope, cancellationToken).ConfigureAwait(false);
        if (denied is not null)
        {
            return new WriteResult(denied, null);
        }

        var context = new WriteContext<T>
        {
            User = scope.User,
            DbContext = db,
            EntityType = typeof(T),
            CancellationToken = cancellationToken,
            Items = scope.Items,
            Operation = Operation.Insert,
        };

        // Values the database generates on insert, and which the caller left unset, are reset before every attempt:
        // a retried insert must not carry the key the rolled-back attempt was given.
        var generated = new List<IProperty>();
        foreach (var property in db.Entry(entity).Properties)
        {
            if ((property.Metadata.ValueGenerated & ValueGenerated.OnAdd) != 0
                && Equals(property.CurrentValue, property.Metadata.Sentinel))
            {
                generated.Add(property.Metadata);
            }
        }

        // What the context tracked before the insert, all unchanged: a failed attempt restores exactly this.
        var tracked = db.ChangeTracker.Entries().Select(e => (Entry: e, Values: e.CurrentValues.Clone())).ToList();

        // The execution strategy may run this more than once, so everything before the commit must be repeatable.
        var problem = await db.Database.CreateExecutionStrategy().ExecuteAsync(
            async ct =>
            {
                foreach (var property in generated)
                {
                    db.Entry(entity).Property(property).CurrentValue = property.Sentinel;
                }

                var transaction = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
                await using (transaction.ConfigureAwait(false))
                {
                    try
                    {
                        var rejected = await RunUntilCommitAsync(binding, entity, context, scope.Services, ct).ConfigureAwait(false);
                        if (rejected is null)
                        {
                            await transaction.CommitAsync(ct).ConfigureAwait(false);
                            return null;
                        }

                        await transaction.RollbackAsync(ct).ConfigureAwait(false);
                        Restore(db, tracked);
                        return rejected;
                    }
                    catch
                    {
                        Restore(db, tracked);
                        throw;
                    }
                }
            },
            cancellationToken).ConfigureAwait(false);
        if (problem is not null)
        {
            return new WriteResult(problem, null);
        }

        await RunCommittedAsync(binding, entity, context, scope.Services, logger).ConfigureAwait(false);
        return new WriteResult(null, entity);
    }

    /// <summary>
    /// Finds the first navigation of an item that carries a related entity which is not owned: a reference with a
    /// value, or a collection with an element. An insert writes one item; a graph would let the related entities
    /// bypass their own hooks. Owned entities are part of the item, so the same check applies to their navigations:
    /// those of an owned reference's value and of every element of an owned collection, at any depth. Reading the
    /// entry does not track the item.
    /// </summary>
    /// <param name="db">The database context of the operation.</param>
    /// <param name="entity">The item to insert.</param>
    /// <returns>The path of the navigation, such as <c>Contact.Mailing</c>, or <see langword="null"/> when the item carries no related entity.</returns>
    private static string? FindRelatedEntity(DbContext db, T entity)
        => FindRelatedEntity(db.Entry(entity).Metadata, entity, prefix: string.Empty);

    private static string? FindRelatedEntity(IEntityType entityType, object value, string prefix)
    {
        foreach (var navigation in entityType.GetNavigations().Concat<INavigationBase>(entityType.GetSkipNavigations()))
        {
            var current = navigation.GetGetter().GetClrValue(value);
            if (current is null)
            {
                continue;
            }

            var path = prefix + navigation.Name;
            IEnumerable<object> targets = navigation.IsCollection && current is System.Collections.IEnumerable elements
                ? elements.Cast<object>()
                : [current];
            if (!navigation.TargetEntityType.IsOwned())
            {
                if (targets.Any())
                {
                    return path;
                }

                continue;
            }

            foreach (var target in targets)
            {
                if (FindRelatedEntity(navigation.TargetEntityType, target, path + ".") is { } found)
                {
                    return found;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Undoes what a failed insert attempt did to the change tracker: entities it began tracking are detached, and
    /// those tracked before it get back their values and the unchanged state, even if a hook saved changes to them
    /// in the rolled-back transaction.
    /// </summary>
    /// <param name="db">The database context of the operation.</param>
    /// <param name="tracked">The entries tracked before the insert, with their values then.</param>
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

    private static async Task<Problem?> RunUntilCommitAsync(
        EntityBinding<T> binding,
        T entity,
        WriteContext<T> context,
        IServiceProvider services,
        CancellationToken cancellationToken)
    {
        var db = context.DbContext;

        foreach (var hook in binding.BeforeInsert.Resolve(services))
        {
            var result = await hook.BeforeInsert(entity, context).ConfigureAwait(false);
            if (result.IsRejected)
            {
                return result.Problem;
            }
        }

        foreach (var hook in binding.Validators.Resolve(services))
        {
            var result = await hook.Validate(entity, context).ConfigureAwait(false);
            if (result.IsRejected)
            {
                return result.Problem;
            }
        }

        // Wrappers nest around the staging of the change; the first in order is the outermost.
        WriteStep step = () =>
        {
            db.Set<T>().Add(entity);
            return HookResult.Continue;
        };
        foreach (var wrapper in binding.AroundInsert.Resolve(services).Reverse())
        {
            var next = step;
            step = () => wrapper.AroundInsert(entity, context, next);
        }

        var staged = await step().ConfigureAwait(false);
        if (staged.IsRejected)
        {
            return staged.Problem;
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        foreach (var hook in binding.AfterInsert.Resolve(services))
        {
            var result = await hook.AfterInsert(entity, context).ConfigureAwait(false);
            if (result.IsRejected)
            {
                return result.Problem;
            }
        }

        // After-steps may stage further changes; they are saved in the same transaction and run no hooks.
        if (db.ChangeTracker.HasChanges())
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        return null;
    }

    private static async Task RunCommittedAsync(EntityBinding<T> binding, T entity, WriteContext<T> context, IServiceProvider services, ILogger? logger)
    {
        if (binding.AfterInsertCommitted.Count == 0)
        {
            return;
        }

        foreach (var (hookType, resolve) in binding.AfterInsertCommitted.Entries)
        {
            try
            {
                // Resolving is inside the try: a hook that cannot be constructed must not undo a committed write.
                await resolve(services).AfterInsertCommitted(entity, context).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // The write has committed; a failing side effect must not change the response.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                if (logger is not null)
                {
                    Log.AfterCommitHookFailed(logger, exception, hookType.Name, typeof(T).Name);
                }
            }
        }
    }
}
