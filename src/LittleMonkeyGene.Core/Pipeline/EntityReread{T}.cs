using System.Collections;
using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore.Metadata;

namespace LittleMonkeyGene;

/// <summary>
/// Reads the entities an operation returned again, by their keys, untracked, through the root filters
/// (<see cref="Operation.Read"/>), so that what an operation returns is what the database holds and the caller may
/// see. Entities the filters hide, and <see langword="null"/> items, are dropped; the others keep their order. Each
/// entity read carries its concurrency token in the <see cref="TokenTable"/>, and leaves the operation for its caller,
/// so its hidden properties are reset in place (<see cref="HiddenValues"/>), after its token is attached, which keeps
/// the token with the entity. With a projection each entity is read projected instead, and the projection does both:
/// it reads the tokens when its selection does, and holds no hidden property.
/// </summary>
/// <typeparam name="T">The entity type.</typeparam>
internal static class EntityReread<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>
    where T : class
{
    // Keys per query: a composite key spends one parameter per part, so a chunk stays well under SQL Server's 2 100.
    private const int ChunkSize = 100;

    /// <summary>
    /// Reads the items again.
    /// </summary>
    /// <param name="binding">The hooks of the entity type.</param>
    /// <param name="model">The hook table, whose configuration says which properties are hidden.</param>
    /// <param name="items">The entities the operation returned.</param>
    /// <param name="scope">The scope to read in.</param>
    /// <param name="cap">The largest number of items that may be read again.</param>
    /// <param name="operationName">The name of the operation, for the message.</param>
    /// <param name="asArray">Whether to give the entities as an array of <typeparamref name="T"/> instead of a list.</param>
    /// <param name="projection">
    /// The selection of <typeparamref name="T"/>, the prepared guard session it was analysed with at the root, and the
    /// most elements of every collection it reaches; <see langword="null"/> to read whole entities.
    /// </param>
    /// <param name="cancellationToken">Signals cancellation.</param>
    /// <returns>
    /// The entities read, in the order of the items, as a list of <typeparamref name="T"/>, or an array of it when
    /// <paramref name="asArray"/> is set.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// There are more items than <paramref name="cap"/>, or <typeparamref name="T"/> has no primary key.
    /// </exception>
    internal static async Task<IReadOnlyList<object>> RunAsync(
        EntityBinding<T> binding,
        ApiModel model,
        IReadOnlyList<object?> items,
        OperationScope scope,
        int cap,
        string operationName,
        bool asArray,
        (EntitySelection Selection, GuardSession Session, int? CollectionLimit)? projection,
        CancellationToken cancellationToken)
    {
        if (items.Count > cap)
        {
            throw new InvalidOperationException(
                $"The operation {operationName} returned {items.Count} entities; at most {cap} can be returned.");
        }

        var result = new List<T>(items.Count);
        if (items.Count == 0)
        {
            return asArray ? Array.Empty<T>() : result;
        }

        var db = scope.DbContext;
        var type = db.Model.FindEntityType(typeof(T))
            ?? throw new InvalidOperationException($"{typeof(T).Name} is not an entity type of {db.GetType().Name}.");
        var key = type.FindPrimaryKey()?.Properties
            ?? throw new InvalidOperationException($"{typeof(T).Name} has no primary key, so the operation {operationName} cannot return it.");
        var tokens = ConcurrencyTokens.Of(type);
        var hidden = model.HiddenValues.MayHide(type) ? model.HiddenValues : null;
        var keys = items.Select(item => item is null ? null : KeyOf(item, key)).ToList();

        var filtered = await binding.FilteredAsync(EntityBinding<T>.Query(db), [], Operation.Read, scope, cancellationToken).ConfigureAwait(false);
        var projected = projection is var (selection, session, limit)
            ? ProjectionBuilder.Build<T>(selection, session, [], model, limit)
            : null;
        var found = new Dictionary<object?[], EntityRow<T>>(KeyComparer.Instance);
        foreach (var chunk in keys.OfType<object?[]>().Distinct(KeyComparer.Instance).Chunk(ChunkSize))
        {
            var query = QueryOperators.Where(filtered, KeyPredicate.AnyOf([.. chunk.Select(values => KeyPredicate.For<T>(key, values!))]));

            // A projected row carries its key, which the selection must name, and its tokens when the selection reads them.
            var rows = projected is null
                ? await QueryOperators.ToListAsync(EntityRow<T>.Select(query, tokens), cancellationToken).ConfigureAwait(false)
                : (await QueryOperators.ToListAsync(QueryOperators.Select(query, projected), cancellationToken).ConfigureAwait(false))
                    .ConvertAll(item => new EntityRow<T>(item, null));
            foreach (var row in rows)
            {
                found[KeyOf(row.Item, key)] = row;
            }
        }

        foreach (var itemKey in keys)
        {
            if (itemKey is not null && found.TryGetValue(itemKey, out var row))
            {
                if (projected is null)
                {
                    if (tokens.Count > 0)
                    {
                        TokenTable.Attach(row.Item, row.Tokens);
                    }

                    // A key the operation returned twice finds the same row twice; resetting it again changes nothing.
                    hidden?.Reset(db, row.Item, type);
                }

                result.Add(row.Item);
            }
        }

        return asArray ? result.ToArray() : result;
    }

    private static object?[] KeyOf(object entity, IReadOnlyList<IProperty> key)
        => [.. key.Select(p => p.GetGetter().GetClrValue(entity))];

    /// <summary>
    /// Compares keys by their values, part by part.
    /// </summary>
    private sealed class KeyComparer : IEqualityComparer<object?[]>
    {
        internal static readonly KeyComparer Instance = new();

        public bool Equals(object?[]? x, object?[]? y) => StructuralComparisons.StructuralEqualityComparer.Equals(x, y);

        public int GetHashCode(object?[] obj) => StructuralComparisons.StructuralEqualityComparer.GetHashCode(obj);
    }
}
