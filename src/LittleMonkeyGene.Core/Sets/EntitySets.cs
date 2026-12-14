using System.Diagnostics.CodeAnalysis;

namespace LittleMonkeyGene;

/// <summary>
/// Builds Core's entity sets from the neutral descriptor table, with the protocol of the adapter they are built for.
/// The visitors close the entity, value and child types as generic arguments of interface methods, so nothing is made
/// generic at run time.
/// </summary>
internal static class EntitySets
{
    /// <summary>
    /// Builds one entity set per entry, in the order given.
    /// </summary>
    /// <param name="entries">The entries of the context's <see cref="EntityTable{TContext}"/>.</param>
    /// <param name="protocol">The adapter's protocol, which every descriptor of the sets keeps.</param>
    /// <returns>The entity sets.</returns>
    internal static IReadOnlyList<EntitySet> Build(IReadOnlyList<EntitySetEntry> entries, AdapterProtocol protocol)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(protocol);
        var builder = new SetBuilder(protocol);
        var sets = new EntitySet[entries.Count];
        for (var i = 0; i < sets.Length; i++)
        {
            sets[i] = entries[i].Accept(builder);
        }

        return sets;
    }

    /// <summary>
    /// Builds the entity set of one entry.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="entry">The entry.</param>
    /// <param name="protocol">The adapter's protocol, which every descriptor of the set keeps.</param>
    /// <returns>The entity set.</returns>
    internal static EntitySet<T> Of<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(EntitySetEntry<T> entry, AdapterProtocol protocol)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(protocol);
        var propertyBuilder = new PropertyBuilder<T>(protocol);
        var properties = new EntityProperty<T>[entry.Properties.Count];
        for (var i = 0; i < properties.Length; i++)
        {
            properties[i] = entry.Properties[i].Accept(propertyBuilder);
        }

        var navigationBuilder = new NavigationBuilder<T>(protocol);
        var navigations = new EntityNavigation<T>[entry.Navigations.Count];
        for (var i = 0; i < navigations.Length; i++)
        {
            navigations[i] = entry.Navigations[i].Accept(navigationBuilder);
        }

        // Inserts use the precompiled factory, projections the expression's constructor call. A hand-written entry
        // with only the expression still inserts: it is compiled once, here, at startup.
        return new EntitySet<T>(entry.Name, entry.Create, entry.CreateInstance ?? entry.Create?.Compile(), properties, navigations);
    }

    /// <summary>
    /// Builds an entity set at its entity type.
    /// </summary>
    /// <param name="protocol">The adapter's protocol.</param>
    private sealed class SetBuilder(AdapterProtocol protocol) : IEntitySetEntryVisitor<EntitySet>
    {
        /// <inheritdoc/>
        EntitySet IEntitySetEntryVisitor<EntitySet>.Visit<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(EntitySetEntry<T> entry)
            where T : class
            => Of(entry, protocol);
    }

    /// <summary>
    /// Builds a property at its value type.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="protocol">The adapter's protocol, which converts the property's values.</param>
    private sealed class PropertyBuilder<T>(AdapterProtocol protocol) : IPropertyEntryVisitor<T, EntityProperty<T>>
        where T : class
    {
        /// <inheritdoc/>
        EntityProperty<T> IPropertyEntryVisitor<T, EntityProperty<T>>.Visit<TValue>(PropertyEntry<T, TValue> entry)
            => new EntityProperty<T, TValue>(entry.Name, entry.Template, entry.Get, entry.Set, protocol);
    }

    /// <summary>
    /// Builds a navigation at its child type: the template for queries, the getter for reading loaded entities.
    /// </summary>
    /// <typeparam name="T">The parent entity type.</typeparam>
    /// <param name="protocol">The adapter's protocol, which refuses <c>any</c> and <c>all</c> over a reference.</param>
    private sealed class NavigationBuilder<T>(AdapterProtocol protocol) : INavigationEntryVisitor<T, EntityNavigation<T>>
        where T : class
    {
        /// <inheritdoc/>
        EntityNavigation<T> INavigationEntryVisitor<T, EntityNavigation<T>>.VisitReference<[DynamicallyAccessedMembers(Trimming.EntityMembers)] TChild>(ReferenceEntry<T, TChild> entry)
            where TChild : class
            => new EntityReference<T, TChild>(entry.Name, entry.Template, entry.Get, protocol);

        /// <inheritdoc/>
        EntityNavigation<T> INavigationEntryVisitor<T, EntityNavigation<T>>.VisitCollection<[DynamicallyAccessedMembers(Trimming.EntityMembers)] TChild>(CollectionEntry<T, TChild> entry)
            where TChild : class
            => new EntityCollection<T, TChild>(entry.Name, entry.Template, entry.Get);
    }
}
