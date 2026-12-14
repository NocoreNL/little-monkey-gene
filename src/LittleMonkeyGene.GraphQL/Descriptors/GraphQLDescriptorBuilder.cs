using System.Diagnostics.CodeAnalysis;

namespace LittleMonkeyGene;

/// <summary>
/// Builds the GraphQL adapter's descriptors from Core's neutral descriptor table. The visitors close the entity, value
/// and child types as generic arguments of interface methods, so nothing is made generic at run time.
/// </summary>
internal static class GraphQLDescriptorBuilder
{
    /// <summary>
    /// Builds one GraphQL entity set per entry, in the order given.
    /// </summary>
    /// <param name="entries">The entries of the context's <see cref="EntityTable{TContext}"/>.</param>
    /// <returns>The entity sets.</returns>
    internal static IReadOnlyList<GraphQLEntitySet> Build(IReadOnlyList<EntitySetEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var sets = new GraphQLEntitySet[entries.Count];
        for (var i = 0; i < sets.Length; i++)
        {
            sets[i] = entries[i].Accept(SetBuilder.Instance);
        }

        return sets;
    }

    /// <summary>
    /// Builds an entity set at its entity type.
    /// </summary>
    private sealed class SetBuilder : IEntitySetEntryVisitor<GraphQLEntitySet>
    {
        /// <summary>
        /// The one instance; the builder has no state.
        /// </summary>
        internal static readonly SetBuilder Instance = new();

        /// <inheritdoc/>
        GraphQLEntitySet IEntitySetEntryVisitor<GraphQLEntitySet>.Visit<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(EntitySetEntry<T> entry)
            where T : class
        {
            var properties = new GraphQLProperty<T>[entry.Properties.Count];
            for (var i = 0; i < properties.Length; i++)
            {
                properties[i] = entry.Properties[i].Accept(PropertyBuilder<T>.Instance);
            }

            var navigations = new GraphQLNavigation<T>[entry.Navigations.Count];
            for (var i = 0; i < navigations.Length; i++)
            {
                navigations[i] = entry.Navigations[i].Accept(NavigationBuilder<T>.Instance);
            }

            // Inserts use the precompiled factory, projections the expression's constructor call. A hand-written entry
            // with only the expression still inserts: it is compiled once, here, at startup.
            return new GraphQLEntitySet<T>(entry.Name, entry.Create, entry.CreateInstance ?? entry.Create?.Compile(), properties, navigations);
        }
    }

    /// <summary>
    /// Builds a property at its value type.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    private sealed class PropertyBuilder<T> : IPropertyEntryVisitor<T, GraphQLProperty<T>>
        where T : class
    {
        /// <summary>
        /// The one instance per entity type; the builder has no state.
        /// </summary>
        internal static readonly PropertyBuilder<T> Instance = new();

        /// <inheritdoc/>
        GraphQLProperty<T> IPropertyEntryVisitor<T, GraphQLProperty<T>>.Visit<TValue>(PropertyEntry<T, TValue> entry)
            => new GraphQLProperty<T, TValue>(entry.Name, entry.Template, entry.Get, entry.Set);
    }

    /// <summary>
    /// Builds a navigation at its child type. GraphQL reads navigations from loaded entities too, so it takes the
    /// getter beside the template.
    /// </summary>
    /// <typeparam name="T">The parent entity type.</typeparam>
    private sealed class NavigationBuilder<T> : INavigationEntryVisitor<T, GraphQLNavigation<T>>
        where T : class
    {
        /// <summary>
        /// The one instance per entity type; the builder has no state.
        /// </summary>
        internal static readonly NavigationBuilder<T> Instance = new();

        /// <inheritdoc/>
        GraphQLNavigation<T> INavigationEntryVisitor<T, GraphQLNavigation<T>>.VisitReference<[DynamicallyAccessedMembers(Trimming.EntityMembers)] TChild>(ReferenceEntry<T, TChild> entry)
            where TChild : class
            => new GraphQLReference<T, TChild>(entry.Name, entry.Template, entry.Get);

        /// <inheritdoc/>
        GraphQLNavigation<T> INavigationEntryVisitor<T, GraphQLNavigation<T>>.VisitCollection<[DynamicallyAccessedMembers(Trimming.EntityMembers)] TChild>(CollectionEntry<T, TChild> entry)
            where TChild : class
            => new GraphQLCollection<T, TChild>(entry.Name, entry.Template, entry.Get);
    }
}
