using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// An entity set the GraphQL adapter exposes: its name and the typed access to the entity's properties and
/// navigations. The generated code builds one per <c>DbSet</c>; the EF Core model decides which of them are used.
/// </summary>
public abstract class GraphQLEntitySet
{
    private protected GraphQLEntitySet(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        Name = name;
    }

    /// <summary>
    /// Gets the name of the entity set, from which the GraphQL list field is named.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Gets the CLR type of the set's entities.
    /// </summary>
    public abstract Type ClrType { get; }

    /// <summary>
    /// Gets the call of the entity type's parameterless constructor, from which projections build entities; without
    /// it the entity type is left out of the GraphQL schema.
    /// </summary>
    internal abstract NewExpression? CreateExpression { get; }

    /// <summary>
    /// Gets a value indicating whether the set has a factory of new, empty entities, which inserts need.
    /// </summary>
    internal abstract bool CanCreateInstance { get; }

    /// <summary>
    /// Describes a property that has a descriptor.
    /// </summary>
    /// <param name="name">The property name.</param>
    /// <param name="valueType">The value type, if the property has a descriptor.</param>
    /// <param name="canWrite">Whether the descriptor can write the property, which inserts need.</param>
    /// <param name="canProject">Whether a projection can set the property, which reads need.</param>
    /// <returns>Whether the property has a descriptor.</returns>
    internal abstract bool TryGetProperty(string name, [NotNullWhen(true)] out Type? valueType, out bool canWrite, out bool canProject);

    /// <summary>
    /// Gives the shape of a navigation that has a descriptor.
    /// </summary>
    /// <param name="name">The navigation name.</param>
    /// <param name="targetType">The entity type it leads to, if the navigation has a descriptor.</param>
    /// <param name="isCollection">Whether it leads to a collection.</param>
    /// <param name="canProject">Whether a projection can set the navigation, which reads need.</param>
    /// <returns>Whether the navigation has a descriptor.</returns>
    internal abstract bool TryGetNavigation(string name, [NotNullWhen(true)] out Type? targetType, out bool isCollection, out bool canProject);

    /// <summary>
    /// Gives a reader of a property that has a descriptor, which reads it from an entity of <see cref="ClrType"/>.
    /// </summary>
    /// <param name="name">The property name.</param>
    /// <returns>The reader, which takes the entity and returns the property's value, boxed.</returns>
    /// <exception cref="ArgumentException">The property has no descriptor.</exception>
    internal abstract Func<object, object?> Reader(string name);
}
