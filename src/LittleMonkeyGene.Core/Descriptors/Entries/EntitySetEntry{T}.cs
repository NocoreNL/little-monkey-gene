using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// An entity set of the neutral descriptor table, with its properties and navigations.
/// </summary>
/// <typeparam name="T">The entity type.</typeparam>
/// <remarks>
/// For code the source generator writes; not a supported API, and it can change in any release. The generator
/// ships with the library, so the code it writes always matches this version.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class EntitySetEntry<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T> : EntitySetEntry
    where T : class
{
    /// <summary>
    /// Initializes a new instance of the <see cref="EntitySetEntry{T}"/> class.
    /// </summary>
    /// <param name="name">The name of the entity set.</param>
    /// <param name="create">
    /// An expression creating a new, empty entity, or <see langword="null"/> if the type cannot be created.
    /// </param>
    /// <param name="createInstance">The compiled form of <paramref name="create"/>, or <see langword="null"/>.</param>
    /// <param name="properties">The properties, in declaration order.</param>
    /// <param name="navigations">The navigations, in declaration order.</param>
    /// <exception cref="ArgumentException">Two properties, or two navigations, have the same name.</exception>
    public EntitySetEntry(
        string name,
        Expression<Func<T>>? create,
        Func<T>? createInstance,
        IReadOnlyList<PropertyEntry<T>> properties,
        IReadOnlyList<NavigationEntry<T>> navigations)
        : base(name)
    {
        ArgumentNullException.ThrowIfNull(properties);
        ArgumentNullException.ThrowIfNull(navigations);
        EnsureUniqueNames(properties, p => p.Name);
        EnsureUniqueNames(navigations, n => n.Name);
        Create = create;
        CreateInstance = createInstance;
        Properties = properties;
        Navigations = navigations;
    }

    /// <inheritdoc/>
    public override Type ClrType => typeof(T);

    /// <summary>
    /// Gets the expression creating a new, empty entity, or <see langword="null"/>.
    /// </summary>
    public Expression<Func<T>>? Create { get; }

    /// <summary>
    /// Gets the compiled factory of new, empty entities, or <see langword="null"/>.
    /// </summary>
    public Func<T>? CreateInstance { get; }

    /// <summary>
    /// Gets the properties, in the order given.
    /// </summary>
    public IReadOnlyList<PropertyEntry<T>> Properties { get; }

    /// <summary>
    /// Gets the navigations, in the order given.
    /// </summary>
    public IReadOnlyList<NavigationEntry<T>> Navigations { get; }

    /// <inheritdoc/>
    internal override TResult Accept<TResult>(IEntitySetEntryVisitor<TResult> visitor) => visitor.Visit(this);

    private static void EnsureUniqueNames<TItem>(IReadOnlyList<TItem> items, Func<TItem, string> name)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            ArgumentNullException.ThrowIfNull(item);
            if (!seen.Add(name(item)))
            {
                throw new ArgumentException($"Entity set of {typeof(T).Name} has two descriptors named '{name(item)}'.");
            }
        }
    }
}
