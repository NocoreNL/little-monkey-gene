namespace LittleMonkeyGene;

/// <summary>
/// The pages of every expanded collection in a response, with their next links, worked out before anything is
/// written, so that a link that is too long is refused with <c>400</c> rather than breaking a response under way,
/// and the entities a response would write can be counted before it starts.
/// </summary>
internal sealed class ExpandPages
{
    private readonly Dictionary<(object Parent, ExpandBranch Branch), ExpandPage> _pages = new(ParentComparer.Instance);
    private readonly ExpandLinks? _links;

    private ExpandPages(ExpandLinks? links) => _links = links;

    /// <summary>
    /// Pages every expanded collection below the top-level entities. Each collection writes its page and gets a
    /// link when it read more and its <c>$top</c> does not stop there, the rule of a top-level collection
    /// (<see cref="ODataWindow.Cut"/>).
    /// </summary>
    /// <param name="root">What is written of the top-level entities.</param>
    /// <param name="items">The top-level entities.</param>
    /// <param name="links">
    /// Builds the next links; <see langword="null"/> to write none, as when the pages are only counted, before it is
    /// known which top-level entities the response keeps.
    /// </param>
    /// <returns>The pages.</returns>
    /// <exception cref="ODataRequestException">A next link would be longer than <see cref="ODataOptions.MaxUrlLength"/>.</exception>
    internal static ExpandPages Plan(ExpandLevel root, IReadOnlyList<object> items, ExpandLinks? links)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(items);
        var pages = new ExpandPages(links);
        var segments = new List<string>();
        foreach (var item in items)
        {
            var keyed = links is { RequestIsCollection: true } && root.Branches.Count > 0;
            if (keyed)
            {
                segments.Add(ExpandLinks.KeySegment(root.Set, root.EdmSet.EntityType, item));
            }

            pages.Visit(root, item, segments);
            if (keyed)
            {
                segments.RemoveAt(segments.Count - 1);
            }
        }

        return pages;
    }

    /// <summary>
    /// Gives the page of a collection under a parent.
    /// </summary>
    /// <param name="parent">The parent entity.</param>
    /// <param name="branch">The expanded collection.</param>
    /// <returns>The page.</returns>
    internal ExpandPage Find(object parent, ExpandBranch branch) => _pages[(parent, branch)];

    /// <summary>
    /// Counts the entities written of an entity planned here: itself, and below it every child of its pages and every
    /// visible reference, recursively. The extra child a collection reads to learn whether a next link follows is not
    /// written, so it is not counted.
    /// </summary>
    /// <param name="level">What is written of the entity.</param>
    /// <param name="item">The entity.</param>
    /// <returns>The number of entities written.</returns>
    internal long Count(ExpandLevel level, object item)
    {
        ArgumentNullException.ThrowIfNull(level);
        var count = 1L;
        foreach (var branch in level.Branches)
        {
            if (branch.IsCollection)
            {
                foreach (var child in Find(item, branch).Children)
                {
                    count += Count(branch.Child, child);
                }
            }
            else if (branch.Get(item) is { } value)
            {
                count += Count(branch.Child, value);
            }
        }

        return count;
    }

    /// <summary>
    /// Gives the children a collection read: all of them when the database applied the navigation's skip and take,
    /// otherwise the window they ask for, skipped and then taken here, from the list Core ordered by key. Either way
    /// they are at most one more than the collection's page.
    /// </summary>
    private static IEnumerable<object> Window(NavigationSelection selection, System.Collections.IEnumerable children)
    {
        var all = children.Cast<object>();
        if (selection.LimitInDatabase)
        {
            return all;
        }

        if (selection.Skip is { } skip)
        {
            all = all.Skip(skip);
        }

        return selection.Take is { } take ? all.Take(take) : all;
    }

    private void Visit(ExpandLevel level, object item, List<string> segments)
    {
        foreach (var branch in level.Branches)
        {
            var value = branch.Get(item);
            if (!branch.IsCollection)
            {
                if (value is not null)
                {
                    Descend(branch, value, segments, $"/{branch.Name}");
                }

                continue;
            }

            var read = Window(branch.Selection, (System.Collections.IEnumerable?)value ?? Array.Empty<object>()).ToList();
            var more = read.Count > branch.PageSize && (branch.Item.TopOption is not { } top || top > branch.PageSize);
            var children = read.Count > branch.PageSize ? read.GetRange(0, branch.PageSize) : read;
            var next = more && _links is not null ? _links.Next(segments, branch, branch.Selection.Skip ?? 0, branch.PageSize) : null;
            _pages[(item, branch)] = new ExpandPage(children, next);
            foreach (var child in children)
            {
                var keyed = _links is not null && branch.Child.Branches.Count > 0;
                var segment = keyed ? $"/{branch.Name}{ExpandLinks.KeySegment(branch.Child.Set, branch.Child.EdmSet.EntityType, child)}" : string.Empty;
                Descend(branch, child, segments, segment);
            }
        }
    }

    private void Descend(ExpandBranch branch, object child, List<string> segments, string segment)
    {
        if (branch.Child.Branches.Count == 0)
        {
            return;
        }

        segments.Add(segment);
        Visit(branch.Child, child, segments);
        segments.RemoveAt(segments.Count - 1);
    }
}
