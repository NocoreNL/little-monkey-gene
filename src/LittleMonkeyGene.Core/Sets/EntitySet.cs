using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// An entity set both adapters expose: its name, how its entities are created, and the typed access to the entity's
/// properties and navigations. <see cref="EntitySets"/> builds one per set of the context's entity table, with the
/// protocol of the adapter it is built for; the EF Core model decides which of them are used.
/// </summary>
internal abstract class EntitySet : IEntitySetDescriptor<EntityProperty, EntityNavigation>
{
    private protected EntitySet(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        Name = name;
    }

    /// <inheritdoc/>
    string IEntitySetDescriptor<EntityProperty, EntityNavigation>.Name => Name;

    /// <inheritdoc/>
    Type IEntitySetDescriptor<EntityProperty, EntityNavigation>.ClrType => ClrType;

    /// <summary>
    /// Gets the name of the entity set, as it appears in URLs and from which the GraphQL list field is named.
    /// </summary>
    internal string Name { get; }

    /// <summary>
    /// Gets the CLR type of the set's entities.
    /// </summary>
    internal abstract Type ClrType { get; }

    /// <summary>
    /// Gets the expression of the entry that creates a new, empty entity, as the entry gives it; <see langword="null"/>
    /// if the entry has none.
    /// </summary>
    internal abstract LambdaExpression? Create { get; }

    /// <summary>
    /// Gets the parameterless constructor call that creates an entity, from which a projection builds the entities it
    /// reads; <see langword="null"/> if the set has no expression, or its expression is not a parameterless
    /// <c>new T()</c>. Without it, entities of the set cannot be projected.
    /// </summary>
    internal abstract NewExpression? CreateExpression { get; }

    /// <summary>
    /// Gets a value indicating whether an insert can create an entity of the set: the set has a factory of new, empty
    /// entities.
    /// </summary>
    internal abstract bool CanCreate { get; }

    /// <inheritdoc/>
    EntityProperty? IEntitySetDescriptor<EntityProperty, EntityNavigation>.Property(string name) => Descriptor(name);

    /// <inheritdoc/>
    EntityNavigation? IEntitySetDescriptor<EntityProperty, EntityNavigation>.Navigation(string name) => NavigationDescriptor(name);

    /// <summary>
    /// Finds the descriptor of a property, seen without the entity type: every property of the entry has one, whether
    /// the adapter exposes it or not.
    /// </summary>
    /// <param name="name">The property name, as the EF Core model names it.</param>
    /// <returns>The descriptor, or <see langword="null"/> if the entry has no such property.</returns>
    internal abstract EntityProperty? Descriptor(string name);

    /// <summary>
    /// Finds the descriptor of a navigation, seen without the entity types: every navigation of the entry has one,
    /// whether the adapter exposes it or not.
    /// </summary>
    /// <param name="name">The navigation name, as the EF Core model names it.</param>
    /// <returns>The descriptor, or <see langword="null"/> if the entry has no such navigation.</returns>
    internal abstract EntityNavigation? NavigationDescriptor(string name);

    /// <summary>
    /// Decides whether a projection can read entities of the set, as the projection's translator decides it: the set
    /// has a parameterless constructor call to build them with, and every key property a setter to project into.
    /// </summary>
    /// <param name="keys">The names of the key properties.</param>
    /// <returns>Whether entities of the set can be projected.</returns>
    internal abstract bool CanProject(IEnumerable<string> keys);

    /// <summary>
    /// Calls the visitor with this set at its entity type and gives its result.
    /// </summary>
    /// <typeparam name="TResult">The type of the visitor's result.</typeparam>
    /// <param name="visitor">The visitor.</param>
    /// <returns>The visitor's result.</returns>
    internal abstract TResult Accept<TResult>(IEntitySetVisitor<TResult> visitor);
}
