using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// Registers the entity set of a descriptor entry, and the navigations it lists, on an <see cref="ApiModelBuilder"/>,
/// closing the entity types through the entry visitors, without reflection.
/// </summary>
/// <param name="builder">The builder to register on.</param>
internal sealed class SetRegistrar(ApiModelBuilder builder) : IEntitySetEntryVisitor<ApiModelBuilder>
{
    /// <inheritdoc/>
    ApiModelBuilder IEntitySetEntryVisitor<ApiModelBuilder>.Visit<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(EntitySetEntry<T> entry)
        where T : class
    {
        builder.Entity<T>(entry.Name, static _ => { });
        var navigations = new NavigationRegistrar<T>(builder);
        foreach (var navigation in entry.Navigations)
        {
            navigation.Accept(navigations);
        }

        return builder;
    }

    /// <summary>
    /// Registers a navigation at its child type.
    /// </summary>
    /// <typeparam name="T">The parent entity type.</typeparam>
    /// <param name="builder">The builder to register on.</param>
    private sealed class NavigationRegistrar<T>(ApiModelBuilder builder) : INavigationEntryVisitor<T, ApiModelBuilder>
        where T : class
    {
        /// <inheritdoc/>
        ApiModelBuilder INavigationEntryVisitor<T, ApiModelBuilder>.VisitReference<[DynamicallyAccessedMembers(Trimming.EntityMembers)] TChild>(ReferenceEntry<T, TChild> entry)
            where TChild : class

            // The cast through object only drops the nested nullability of TChild?; a direct cast is a CS8619 warning.
            => builder.Reference<T, TChild>(entry.Name, (Expression<Func<T, TChild>>)(object)entry.Template);

        /// <inheritdoc/>
        ApiModelBuilder INavigationEntryVisitor<T, ApiModelBuilder>.VisitCollection<[DynamicallyAccessedMembers(Trimming.EntityMembers)] TChild>(CollectionEntry<T, TChild> entry)
            where TChild : class
            => builder.Collection<T, TChild>(entry.Name, entry.Template);
    }
}
