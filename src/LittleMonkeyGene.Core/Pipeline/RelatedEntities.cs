using Microsoft.EntityFrameworkCore.Metadata;

namespace LittleMonkeyGene;

/// <summary>
/// The rule that an item a caller writes carries no related entities: an insert or replace writes one item, and a
/// graph would let the related entities bypass their own hooks.
/// </summary>
internal static class RelatedEntities
{
    /// <summary>
    /// Refuses an item that carries a related entity which is not owned: a reference with a value, or a collection
    /// with an element. Owned entities are part of the item, so the same check applies to their navigations: those of
    /// an owned reference's value and of every element of an owned collection, at any depth. The item is only read.
    /// </summary>
    /// <param name="entityType">The entity type of the item.</param>
    /// <param name="item">The item.</param>
    /// <param name="setName">The name of the set the item is written to.</param>
    /// <returns>The problem, or <see langword="null"/> when the item carries no related entity.</returns>
    internal static Problem? Refuse(IEntityType entityType, object item, string setName)
        => Find(entityType, item, prefix: string.Empty) is { } navigation
            ? new Problem(
                ProblemKind.Invalid,
                $"An item for '{setName}' must not carry related entities; set the foreign key instead (navigation '{navigation}').")
            : null;

    /// <summary>
    /// Finds the first navigation of a value that carries a related entity which is not owned.
    /// </summary>
    /// <param name="entityType">The entity type of the value.</param>
    /// <param name="value">The item or one of its owned values.</param>
    /// <param name="prefix">The path to the value, ending in a dot, or empty for the item.</param>
    /// <returns>The path of the navigation, such as <c>Contact.Mailing</c>, or <see langword="null"/>.</returns>
    private static string? Find(IEntityType entityType, object value, string prefix)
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
                if (Find(navigation.TargetEntityType, target, path + ".") is { } found)
                {
                    return found;
                }
            }
        }

        return null;
    }
}
