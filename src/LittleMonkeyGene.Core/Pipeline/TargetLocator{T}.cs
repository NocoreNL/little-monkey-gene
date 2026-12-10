using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace LittleMonkeyGene;

/// <summary>
/// Finds the entity an update, replace or delete is about: by its key, through the filters that apply where the write
/// takes place, and tracked, so that the write changes the loaded entity. When the caller gives the concurrency token
/// it read the entity with, the entity found must still have it.
/// </summary>
/// <typeparam name="T">The entity type of the set the write goes through.</typeparam>
internal static class TargetLocator<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>
    where T : class
{
    /// <summary>
    /// Validates the key, then loads the tracked target through the root filters, which see
    /// <see cref="ReadContext.Operation"/> set to the write's operation, and compares its concurrency token with the
    /// expected one. Called before the write changes the target or runs a hook.
    /// </summary>
    /// <param name="binding">The hooks of the entity type.</param>
    /// <param name="key">The key value; for a composite key an <see cref="object"/> array in key order.</param>
    /// <param name="expected">
    /// The concurrency token the caller read the entity with, or <see langword="null"/> to compare none; Entity
    /// Framework still checks at save that the tokens are those it loaded. The token holds the values of the
    /// concurrency tokens of <typeparamref name="T"/>, declared on it or its base types, as a read through the set gives
    /// them, whatever the entity's own type.
    /// </param>
    /// <param name="path">The place of the write for the filters; empty at the root.</param>
    /// <param name="operation">The write's operation.</param>
    /// <param name="scope">The operation's services, database context and caller.</param>
    /// <param name="model">The API model, to tell whether a derived entity has a set of its own.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <param name="tracked">
    /// Whether to track the target, as a write needs; a function's locate reads it untracked, its token values read
    /// beside it in the database.
    /// </param>
    /// <returns>
    /// The target; or a <see cref="ProblemKind.NotFound"/> problem when no visible entity has the key, an
    /// <see cref="ProblemKind.Invalid"/> one when the entity is of a type derived from <typeparamref name="T"/> that has,
    /// or derives from a type that has, a set of its own, or a <see cref="ProblemKind.PreconditionFailed"/> one when its
    /// concurrency token is not the expected one.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The key does not match the entity's key in arity or type, or a token is expected of an entity type that has no
    /// concurrency tokens of its own or of its base types.
    /// </exception>
    internal static async Task<(Problem? Problem, T? Target)> LocateAsync(
        EntityBinding<T> binding,
        object key,
        ConcurrencyToken? expected,
        IReadOnlyList<NavigationHop> path,
        Operation operation,
        OperationScope scope,
        ApiModel model,
        CancellationToken ct,
        bool tracked = true)
    {
        ArgumentNullException.ThrowIfNull(binding);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(model);
        var db = scope.DbContext;
        var type = db.Model.FindEntityType(typeof(T))
            ?? throw new InvalidOperationException($"{typeof(T).Name} is not an entity type of {db.GetType().Name}.");
        var values = KeyValues(key, type, binding.SetName);
        var tokens = ConcurrencyTokens.Of(type);
        if (expected is not null && tokens.Count == 0)
        {
            throw new ArgumentException(
                $"The entities of '{binding.SetName}' have no concurrency token, so a write to them cannot expect one.",
                nameof(expected));
        }

        // A tracking query for a write, which changes the entity it loads; an untracked one for a read, which reads the
        // token values beside the entity, as the tracker is not there to give them. The filters come first, as in a read.
        // Neither loads the navigations the model auto-includes: their targets' filters would not apply.
        var filters = await binding.CollectFiltersAsync(path, operation, scope, ct).ConfigureAwait(false);
        var source = tracked ? QueryOperators.IgnoreAutoIncludes(db.Set<T>()) : (IQueryable<T>)binding.Query(db);
        var query = (IQueryable<T>)binding.ApplyFilters(source, filters);
        query = QueryOperators.Where(query, KeyPredicate.For<T>(type.FindPrimaryKey()!.Properties, values));
        return await FindAsync(query, key, KeyText.NotFound(binding.SetName, key), null, expected, tokens, model, db, ct, tracked).ConfigureAwait(false);
    }

    /// <summary>
    /// Loads the target through a query that already addresses it, filtered at every place of its path, such as the
    /// walk of a navigation path with its key, and compares its concurrency token with the expected one, as
    /// <see cref="LocateAsync(EntityBinding{T}, object, ConcurrencyToken?, IReadOnlyList{NavigationHop}, Operation, OperationScope, ApiModel, CancellationToken, bool)"/>
    /// does for a key.
    /// </summary>
    /// <param name="binding">The hooks of the entity type.</param>
    /// <param name="query">
    /// The untracked query that addresses the target, its filters applied and the navigations the model auto-includes
    /// ignored; at most one entity.
    /// </param>
    /// <param name="notFound">The problem to answer when the query addresses no visible entity.</param>
    /// <param name="operationName">The name of the operation the target is located for, for the message of a query that addresses more.</param>
    /// <param name="expected">The concurrency token the caller read the entity with, or <see langword="null"/> to compare none.</param>
    /// <param name="scope">The operation's services, database context and caller.</param>
    /// <param name="model">The API model, to tell whether a derived entity has a set of its own.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <param name="tracked">Whether to track the target, as a write needs.</param>
    /// <returns>
    /// The target; or <paramref name="notFound"/>, or the <see cref="ProblemKind.Invalid"/> and
    /// <see cref="ProblemKind.PreconditionFailed"/> problems of the locate by key.
    /// </returns>
    /// <exception cref="ArgumentException">A token is expected of an entity type that has no concurrency tokens.</exception>
    /// <exception cref="InvalidOperationException">The query addresses more than one entity, a programming mistake.</exception>
    internal static Task<(Problem? Problem, T? Target)> LocateAsync(
        EntityBinding<T> binding,
        IQueryable<T> query,
        Problem notFound,
        string operationName,
        ConcurrencyToken? expected,
        OperationScope scope,
        ApiModel model,
        CancellationToken ct,
        bool tracked = true)
    {
        ArgumentNullException.ThrowIfNull(binding);
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(notFound);
        ArgumentException.ThrowIfNullOrEmpty(operationName);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(model);
        var db = scope.DbContext;
        var type = db.Model.FindEntityType(typeof(T))
            ?? throw new InvalidOperationException($"{typeof(T).Name} is not an entity type of {db.GetType().Name}.");
        var tokens = ConcurrencyTokens.Of(type);
        if (expected is not null && tokens.Count == 0)
        {
            throw new ArgumentException(
                $"The entities of '{binding.SetName}' have no concurrency token, so a write to them cannot expect one.",
                nameof(expected));
        }

        // Two rows are read to tell a query that addresses more than one entity: in key order, so that the read is
        // deterministic and Entity Framework has no row limit without an ordering to warn about.
        var tooMany = $"The target of operation {operationName} addresses more than one entity.";
        var keyNames = type.FindPrimaryKey()!.Properties.Select(p => p.Name).ToList();
        var ordered = KeyOrdering.OrderByKey(tracked ? QueryOperators.AsTracking(query) : query, keyNames);
        return FindAsync(ordered, null, notFound, tooMany, expected, tokens, model, db, ct, tracked);
    }

    /// <summary>
    /// Checks a key against the entity's key and gives its values in key order.
    /// </summary>
    /// <param name="key">The key value; for a composite key an <see cref="object"/> array in key order.</param>
    /// <param name="type">The entity type.</param>
    /// <param name="setName">The name of the set, for the message.</param>
    /// <returns>One value per key property, each of its CLR type.</returns>
    /// <exception cref="ArgumentException">
    /// The entity has no key, or the key has another number of values, or a value of another type.
    /// </exception>
    internal static IReadOnlyList<object> KeyValues(object key, IEntityType type, string setName)
    {
        ArgumentNullException.ThrowIfNull(type);
        var properties = type.FindPrimaryKey()?.Properties
            ?? throw new ArgumentException($"The entities of '{setName}' have no key.", nameof(type));
        object?[] values = key is object?[] parts ? parts : [key];
        if (values.Length != properties.Count)
        {
            throw WrongKey(setName, properties);
        }

        for (var i = 0; i < values.Length; i++)
        {
            var expected = Nullable.GetUnderlyingType(properties[i].ClrType) ?? properties[i].ClrType;
            if (values[i]?.GetType() != expected)
            {
                throw WrongKey(setName, properties);
            }
        }

        return values!;
    }

    /// <summary>
    /// Loads the one entity the query addresses, refuses one whose own type has a set of its own between it and
    /// <typeparamref name="T"/>, and compares its concurrency token with the expected one. With
    /// <paramref name="tooMany"/>, the query is not narrowed by a key the locate gave it: two rows are read, and a
    /// second one throws with that message. The messages give the caller's <paramref name="key"/>, or, without one, the
    /// key read from the entity found.
    /// </summary>
    private static async Task<(Problem? Problem, T? Target)> FindAsync(
        IQueryable<T> query,
        object? key,
        Problem notFound,
        string? tooMany,
        ConcurrencyToken? expected,
        IReadOnlyList<IProperty> tokens,
        ApiModel model,
        DbContext db,
        CancellationToken ct,
        bool tracked)
    {
        T? target;
        TokenValues? read = null;
        if (tracked)
        {
            target = await FirstAsync(query, tooMany, db, ct).ConfigureAwait(false);
        }
        else
        {
            var row = await FirstAsync(EntityRow<T>.Select(query, tokens), tooMany, null, ct).ConfigureAwait(false);
            (target, read) = (row?.Item, row?.Tokens);
        }

        if (target is null)
        {
            return (notFound, null);
        }

        // Only the hooks of T would run: a type between the entity's own type and T with a set of its own has hooks
        // the write would bypass. The nearest such type is the set to write through.
        for (var actual = target.GetType(); actual is not null && actual != typeof(T); actual = actual.BaseType)
        {
            if (model.FindEntity(actual) is { } own)
            {
                return (
                    new Problem(
                        ProblemKind.Invalid,
                        $"The entity with key {KeyText.Format(key ?? KeyOf(db, target))} is a {actual.Name}; change it through the set of {own.SetName}."),
                    null);
            }
        }

        // The tokens are those of T, as a read through the set gives them, whatever the entity's own type.
        if (expected is not null)
        {
            var current = tracked
                ? ConcurrencyToken.From([.. tokens.Select(t => db.Entry(target).Property(t).CurrentValue)])
                : ConcurrencyToken.From(read?.ToList() ?? []);
            if (!expected.Equals(current))
            {
                return (WriteRunner.ChangedSinceRead, null);
            }
        }

        return (null, target);
    }

    /// <summary>
    /// Reads the first row; with <paramref name="tooMany"/>, reads two and throws with it when there is a second. When
    /// <paramref name="tracking"/> is given, the rows are tracked entities, and the entities that read loaded are
    /// detached before the throw, so that the context is left as it was.
    /// </summary>
    private static async Task<TRow?> FirstAsync<TRow>(IQueryable<TRow> query, string? tooMany, DbContext? tracking, CancellationToken ct)
        where TRow : class
    {
        if (tooMany is null)
        {
            return await QueryOperators.FirstOrDefaultAsync(query, ct).ConfigureAwait(false);
        }

        var before = tracking?.ChangeTracker.Entries().Select(static e => e.Entity).ToHashSet(ReferenceEqualityComparer.Instance);
        var rows = await QueryOperators.ToListAsync(QueryOperators.Take(query, 2), ct).ConfigureAwait(false);
        if (rows.Count > 1)
        {
            if (tracking is not null)
            {
                foreach (var row in rows.Where(r => !before!.Contains(r)))
                {
                    tracking.Entry(row).State = EntityState.Detached;
                }
            }

            throw new InvalidOperationException(tooMany);
        }

        return rows.FirstOrDefault();
    }

    /// <summary>
    /// Gives the key of a loaded entity as a caller gives it: a single value, or an <see cref="object"/> array in key order.
    /// </summary>
    private static object KeyOf(DbContext db, T target)
    {
        var entry = db.Entry(target);
        object?[] values = [.. db.Model.FindEntityType(typeof(T))!.FindPrimaryKey()!.Properties.Select(p => entry.Property(p).CurrentValue)];
        return values.Length == 1 ? values[0]! : values;
    }

    private static ArgumentException WrongKey(string setName, IReadOnlyList<IProperty> properties)
    {
        var types = string.Join(", ", properties.Select(p => TypeNames.Of(Nullable.GetUnderlyingType(p.ClrType) ?? p.ClrType)));
        return properties.Count == 1
            ? new ArgumentException($"The key of '{setName}' must be a {types}.", "key")
            : new ArgumentException($"The key of '{setName}' must be an object[] of {types}, in key order.", "key");
    }
}
