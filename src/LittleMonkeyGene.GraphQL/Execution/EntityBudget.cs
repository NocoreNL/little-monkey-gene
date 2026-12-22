namespace LittleMonkeyGene;

/// <summary>
/// The entities one request may load, against <see cref="GraphQLOptions.MaxEntitiesPerRequest"/>: the fields of the
/// request reserve some before they load and settle the reservation after, in parallel. Built by
/// <see cref="GraphQLRequestState"/> for the request.
/// </summary>
/// <param name="max">The request's cap, <see cref="GraphQLOptions.MaxEntitiesPerRequest"/>.</param>
internal sealed class EntityBudget(int max)
{
    // The entities the request's fields have reserved or answered; root fields run in parallel, so it changes
    // atomically.
    private int _entities;

    // Set once a field's load did not fit what was left of the cap: no later field may reserve.
    private volatile bool _exhausted;

    /// <summary>
    /// Reserves entities of the request's cap before a field loads: <paramref name="wanted"/>, or what is left of the
    /// cap when less is left. Safe for fields that run in parallel. The reservation is settled with
    /// <see cref="Charge"/> or given back with <see cref="Release"/>. Once a load has not fit (see <see cref="Charge"/>)
    /// nothing more can be reserved.
    /// </summary>
    /// <param name="wanted">The entities the field means to load at its top level: one more than a page, or one.</param>
    /// <returns>The entities reserved, at least one.</returns>
    /// <exception cref="GraphQLBadRequestException">Nothing is left of the request's cap.</exception>
    internal int Reserve(int wanted)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(wanted);
        if (_exhausted)
        {
            throw new GraphQLBadRequestException(RequestCapMessage(max));
        }

        var current = Volatile.Read(ref _entities);
        while (true)
        {
            var reserved = Math.Min(wanted, max - current);
            if (reserved <= 0)
            {
                throw new GraphQLBadRequestException(RequestCapMessage(max));
            }

            var seen = Interlocked.CompareExchange(ref _entities, current + reserved, current);
            if (seen == current)
            {
                return reserved;
            }

            current = seen;
        }
    }

    /// <summary>
    /// Settles a reservation with the entities the field loaded, at every level: gives back what it reserved and did
    /// not use, or takes the difference from what is left of the cap. When the difference does not fit, the field is
    /// refused and the request's cap is exhausted: the reservation is kept and no later field of the request can
    /// reserve, so one field may load past the cap, but none after it loads at all. Either way the reservation is
    /// used up; it must not be given back with <see cref="Release"/>. Safe for fields that run in parallel.
    /// </summary>
    /// <param name="reserved">The entities <see cref="Reserve"/> gave the field.</param>
    /// <param name="count">The entities the field loaded, at every level.</param>
    /// <exception cref="GraphQLBadRequestException">The entities do not fit what is left of the cap.</exception>
    internal void Charge(int reserved, int count)
    {
        if (count <= reserved)
        {
            Interlocked.Add(ref _entities, count - reserved);
            return;
        }

        var extra = count - reserved;
        var current = Volatile.Read(ref _entities);
        while (true)
        {
            if (extra > max - current)
            {
                _exhausted = true;
                throw new GraphQLBadRequestException(RequestCapMessage(max));
            }

            var seen = Interlocked.CompareExchange(ref _entities, current + extra, current);
            if (seen == current)
            {
                return;
            }

            current = seen;
        }
    }

    /// <summary>
    /// Gives back a reservation that was not charged: the field failed before it was charged.
    /// </summary>
    /// <param name="reserved">The entities <see cref="Reserve"/> gave the field.</param>
    internal void Release(int reserved) => Interlocked.Add(ref _entities, -reserved);

    /// <summary>
    /// Runs a field's load within the request's cap: reserves <paramref name="wanted"/> entities of it (or what is
    /// left) before the load, refusing the field when nothing is left. After a successful load it charges everything
    /// the field loaded (the answered entities and the look-ahead row of a page, with their nested entities) against
    /// the reservation, giving back what it did not use, and only then checks what the field answers against the
    /// field's cap: a field refused by its own cap is charged what it loaded all the same. A field whose load does not
    /// fit what is left of the request's cap exhausts it, so that every later root field of the request is refused
    /// before it loads. Only a failed load (a problem, or an exception before the charge) gives the reservation back.
    /// </summary>
    /// <typeparam name="TResult">The type of the load's result.</typeparam>
    /// <param name="wanted">The entities to reserve: one more than a page, or one.</param>
    /// <param name="count">
    /// Counts the entities in a list of loaded entities, nested ones included, as
    /// <see cref="EntityLoads.CountEntities"/> does for the field's entity type and selection.
    /// </param>
    /// <param name="fieldMax">The field's cap, <see cref="GraphQLOptions.MaxEntitiesPerField"/>.</param>
    /// <param name="load">
    /// Loads, giving the result, the entities the field answers (none when it failed) and those it loaded beyond them
    /// (the look-ahead row of a page).
    /// </param>
    /// <returns>The load's result.</returns>
    /// <exception cref="GraphQLBadRequestException">A cap was reached.</exception>
    internal async Task<TResult> LoadAsync<TResult>(
        int wanted,
        Func<IReadOnlyList<object>, int> count,
        int fieldMax,
        Func<Task<(TResult Result, IReadOnlyList<object> Answered, IReadOnlyList<object> Extra)>> load)
    {
        ArgumentNullException.ThrowIfNull(count);
        ArgumentNullException.ThrowIfNull(load);
        var reserved = Reserve(wanted);
        var charged = false;
        try
        {
            var (result, answered, extra) = await load().ConfigureAwait(false);
            if (answered.Count + extra.Count > 0)
            {
                // Everything the field loaded counts against the request's cap, even when the field is then refused by
                // its own cap, which applies to what it answers.
                var answeredCount = count(answered);
                var loaded = answeredCount + count(extra);

                // Charge settles the reservation, or, when the load does not fit, exhausts the request's cap: either
                // way the reservation is used up and is not given back.
                charged = true;
                Charge(reserved, loaded);
                if (answeredCount > fieldMax)
                {
                    throw FieldCapExceeded(fieldMax);
                }
            }

            return result;
        }
        finally
        {
            if (!charged)
            {
                Release(reserved);
            }
        }
    }

    /// <summary>
    /// Gives the refusal of a root field that loads more entities than <paramref name="max"/>.
    /// </summary>
    /// <param name="max">The field's cap, <see cref="GraphQLOptions.MaxEntitiesPerField"/>.</param>
    /// <returns>The exception to throw.</returns>
    private static GraphQLBadRequestException FieldCapExceeded(int max)
        => new($"The selection loads more than {max} entities, the most one root field may load; select fewer nested lists or ask for fewer with '{GraphQLArguments.First}'.");

    private static string RequestCapMessage(int max)
        => $"The request loads more than {max} entities, the most one request may load; select fewer root fields or "
            + $"nested lists, or ask for fewer with '{GraphQLArguments.First}'.";
}
