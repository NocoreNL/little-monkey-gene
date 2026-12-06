namespace LittleMonkeyGene;

/// <summary>
/// Works out the most rows one expanded read could take from the database, before it runs. Core reads every expanded
/// navigation in one query, joined to its parent, so sibling collections multiply: each parent row is repeated for
/// every combination of the rows its collections read.
/// </summary>
internal static class ExpandCost
{
    /// <summary>
    /// Gives the worst case of rows a read with the tree's expansions could take: <paramref name="rootTake"/> times the
    /// worst case of the top level, where the worst case of a level is the product over its collections of the rows
    /// each reads per parent (its page and one more) times the worst case of its child level, and a reference counts as
    /// the worst case of its child level alone. The product saturates at <see cref="long.MaxValue"/>.
    /// </summary>
    /// <param name="tree">The translated <c>$select</c> and <c>$expand</c>.</param>
    /// <param name="rootTake">The top-level rows read: the page and one more for a collection, 1 for one entity.</param>
    /// <returns>The worst case of rows.</returns>
    internal static long WorstCase(ExpandTree tree, int rootTake)
    {
        ArgumentNullException.ThrowIfNull(tree);
        return Multiply(rootTake, PerRow(tree.Root));
    }

    private static long PerRow(ExpandLevel level)
    {
        var rows = 1L;
        foreach (var branch in level.Branches)
        {
            var child = PerRow(branch.Child);

            // A collection reads one more than its page per parent, to learn whether a next link follows.
            rows = Multiply(rows, branch.IsCollection ? Multiply(branch.PageSize + 1L, child) : child);
        }

        return rows;
    }

    private static long Multiply(long left, long right)
    {
        try
        {
            return checked(left * right);
        }
        catch (OverflowException)
        {
            return long.MaxValue;
        }
    }
}
