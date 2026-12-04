using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// The hooks of one entity type and the typed query operations the pipeline needs for it.
/// </summary>
/// <typeparam name="T">The entity type.</typeparam>
internal sealed class EntityBinding<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(string setName) : EntityBinding
    where T : class
{
    private static readonly bool[] SyncThenAsync = [false, true];

    internal List<Func<IServiceProvider, IAuthorize<T>>> Authorizers { get; } = [];

    internal List<FilterEntry<T>> Filters { get; } = [];

    internal OrderedHooks<IBeforeInsert<T>> BeforeInsert { get; } = new();

    internal OrderedHooks<IValidate<T>> Validators { get; } = new();

    internal OrderedHooks<IAroundInsert<T>> AroundInsert { get; } = new();

    internal OrderedHooks<IAfterInsert<T>> AfterInsert { get; } = new();

    internal OrderedHooks<IAfterInsertCommitted<T>> AfterInsertCommitted { get; } = new();

    internal override string SetName { get; } = setName;

    internal override Type EntityType => typeof(T);

    internal override IEnumerable<(Type HookType, Type FilteredType, ScopeDefinition Scope)> FilterScopes
        => Filters.Select(f => (f.HookType, f.FilteredType, f.Scope));

    internal override async ValueTask<Problem?> AuthorizeAsync(
        Operation operation,
        OperationScope scope,
        CancellationToken cancellationToken)
    {
        if (Authorizers.Count == 0)
        {
            return null;
        }

        var context = new AuthorizeContext
        {
            User = scope.User,
            DbContext = scope.DbContext,
            EntityType = typeof(T),
            CancellationToken = cancellationToken,
            Items = scope.Items,
            Operation = operation,
        };
        foreach (var resolve in Authorizers)
        {
            var result = await resolve(scope.Services).Authorize(context).ConfigureAwait(false);
            if (result.IsRejected)
            {
                return result.Problem;
            }
        }

        return null;
    }

    internal override async ValueTask<object> CollectFiltersAsync(
        IReadOnlyList<NavigationHop> path,
        Operation operation,
        OperationScope scope,
        CancellationToken cancellationToken)
    {
        var predicates = new List<Expression<Func<T, bool>>>();
        if (Filters.Count == 0)
        {
            return predicates;
        }

        var context = new ReadContext
        {
            User = scope.User,
            DbContext = scope.DbContext,
            EntityType = typeof(T),
            CancellationToken = cancellationToken,
            Items = scope.Items,
            Path = path,
            Operation = operation,
        };

        // Synchronous filters first, then the asynchronous ones, awaited one at a time.
        foreach (var isAsync in SyncThenAsync)
        {
            foreach (var filter in Filters)
            {
                if (filter.IsAsync == isAsync && filter.Scope.Applies(path))
                {
                    predicates.Add(await filter.GetPredicate(scope.Services, context).ConfigureAwait(false));
                }
            }
        }

        return predicates;
    }

    internal override async Task<WriteResult> InsertAsync(object item, OperationScope scope, ILogger? logger, CancellationToken cancellationToken)
    {
        if (item is not T entity)
        {
            return new WriteResult(
                new Problem(ProblemKind.Invalid, $"An item for '{SetName}' must be a {typeof(T).Name}."),
                null);
        }

        var db = scope.DbContext;
        if (db.ChangeTracker.HasChanges())
        {
            // The insert's SaveChanges would write them too, without their hooks; discarding them would lose the
            // host's work. Neither is the insert's to decide.
            throw new InvalidOperationException(
                $"The database context has pending changes, which an insert into '{SetName}' would save without their hooks. "
                + "Save or discard them before the insert.");
        }

        if (FindRelatedEntity(db, entity) is { } navigation)
        {
            return new WriteResult(
                new Problem(
                    ProblemKind.Invalid,
                    $"An item for '{SetName}' must not carry related entities; set the foreign key instead (navigation '{navigation}')."),
                null);
        }

        var denied = await AuthorizeAsync(Operation.Insert, scope, cancellationToken).ConfigureAwait(false);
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
                        var rejected = await RunUntilCommitAsync(entity, context, scope.Services, ct).ConfigureAwait(false);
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

        await RunCommittedAsync(entity, context, scope.Services, logger).ConfigureAwait(false);
        return new WriteResult(null, entity);
    }

    /// <summary>
    /// Starts a query at the entity set without tracking: the context may already track entities this operation's
    /// filters hide, and a tracking query would fix navigations up to them; nor should a read leave entities behind.
    /// </summary>
    internal override IQueryable Query(DbContext dbContext) => QueryOperators.AsNoTracking(dbContext.Set<T>());

    internal override IQueryable ApplyFilters(IQueryable source, object predicates)
    {
        var query = (IQueryable<T>)source;
        foreach (var predicate in (List<Expression<Func<T, bool>>>)predicates)
        {
            // One Where per predicate: the provider combines them with AND, and no predicate can replace another.
            query = QueryOperators.Where(query, predicate);
        }

        return query;
    }

    internal override LambdaExpression? CombineFilters(object predicates)
    {
        var list = (List<Expression<Func<T, bool>>>)predicates;
        if (list.Count <= 1)
        {
            return list.Count == 0 ? null : list[0];
        }

        // Every predicate is kept and joined with AND over one shared parameter; none can replace another.
        var parameter = list[0].Parameters[0];
        var body = list[0].Body;
        foreach (var predicate in list.Skip(1))
        {
            body = Expression.AndAlso(body, ParameterReplacer.Inline(predicate, parameter));
        }

        return Expression.Lambda<Func<T, bool>>(body, parameter);
    }

    internal override async Task<IReadOnlyList<object>> ToListAsync(IQueryable source, CancellationToken cancellationToken)
        => await QueryOperators.ToListAsync((IQueryable<T>)source, cancellationToken).ConfigureAwait(false);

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

    private async Task<Problem?> RunUntilCommitAsync(
        T entity,
        WriteContext<T> context,
        IServiceProvider services,
        CancellationToken cancellationToken)
    {
        var db = context.DbContext;

        foreach (var hook in BeforeInsert.Resolve(services))
        {
            var result = await hook.BeforeInsert(entity, context).ConfigureAwait(false);
            if (result.IsRejected)
            {
                return result.Problem;
            }
        }

        foreach (var hook in Validators.Resolve(services))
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
        foreach (var wrapper in AroundInsert.Resolve(services).Reverse())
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

        foreach (var hook in AfterInsert.Resolve(services))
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

    private async Task RunCommittedAsync(T entity, WriteContext<T> context, IServiceProvider services, ILogger? logger)
    {
        if (AfterInsertCommitted.Count == 0)
        {
            return;
        }

        foreach (var (hookType, resolve) in AfterInsertCommitted.Entries)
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
