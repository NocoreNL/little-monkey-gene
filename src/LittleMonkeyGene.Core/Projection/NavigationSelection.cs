using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// A navigation in a selection, with what was selected of the related entity and, for a collection, the options
/// that narrow, order, page and count its elements.
/// </summary>
/// <param name="Name">The navigation's name as registered in the API model.</param>
/// <param name="Child">The selection of the related entity.</param>
internal sealed record NavigationSelection(string Name, EntitySelection Child)
{
    private readonly int? _skip;

    private readonly int? _take;

    /// <summary>
    /// Gets a filter over the related entity, a lambda <c>Expression&lt;Func&lt;TChild, bool&gt;&gt;</c>, combined with
    /// the hook filters of the entity at this place, or <see langword="null"/> for none.
    /// </summary>
    internal LambdaExpression? Filter { get; init; }

    /// <summary>
    /// Gets the ordering of the elements. The key names of the related entity always end it.
    /// A key can read a value that is NULL in SQL but not in the model, which is not ranked yet;
    /// see <see href="https://github.com/NocoreNL/little-monkey-gene/issues/18">issue 18</see>.
    /// </summary>
    internal IReadOnlyList<NavigationOrdering> Ordering { get; init; } = [];

    /// <summary>
    /// Gets the number of elements to skip, or <see langword="null"/> for none.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    internal int? Skip
    {
        get => _skip;
        init => _skip = value is < 0 ? throw new ArgumentOutOfRangeException(nameof(value), value, "Skip must not be negative.") : value;
    }

    /// <summary>
    /// Gets the most elements to read, or <see langword="null"/> for the caller's default limit.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    internal int? Take
    {
        get => _take;
        init => _take = value is < 0 ? throw new ArgumentOutOfRangeException(nameof(value), value, "Take must not be negative.") : value;
    }

    /// <summary>
    /// Gets a value indicating whether the number of elements, ignoring skip and take, is read too.
    /// </summary>
    internal bool Count { get; init; }

    /// <summary>
    /// Gets a value indicating whether the database applies <see cref="Skip"/> and <see cref="Take"/>;
    /// <see langword="false"/> leaves them to the caller.
    /// </summary>
    internal bool LimitInDatabase { get; init; } = true;

    /// <summary>
    /// Gets a value indicating whether any of filter, ordering, skip, take or count is set.
    /// </summary>
    internal bool HasOptions => Filter is not null || Ordering.Count > 0 || Skip is not null || Take is not null || Count;
}
