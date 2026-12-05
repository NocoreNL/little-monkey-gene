using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.OData.Edm;
using Microsoft.OData.UriParser;

namespace LittleMonkeyGene;

/// <summary>
/// The EDM model of a context and the entity sets it exposes, built once at startup.
/// </summary>
internal sealed class ODataSchema
{
    private readonly ExposedModel<IPropertyDescriptor, INavigationDescriptor> _exposed;
    private readonly Dictionary<string, ODataEntitySet> _byName;
    private readonly Dictionary<Type, ODataEntitySet> _byType;

    /// <summary>
    /// Initializes a new instance of the <see cref="ODataSchema"/> class.
    /// </summary>
    /// <param name="model">The EDM model.</param>
    /// <param name="exposed">What the EDM model exposes of the EF Core model: the sets, properties and navigations.</param>
    /// <param name="warnings">What was left out of the model, and why.</param>
    internal ODataSchema(
        IEdmModel model,
        ExposedModel<IPropertyDescriptor, INavigationDescriptor> exposed,
        IReadOnlyList<string> warnings)
    {
        _exposed = exposed;
        Model = model;
        Warnings = warnings;

        // The exposed model holds the sets the factory was given, which are all OData's own: the adapter passes only its
        // own sets to the exposed-model pass, so the cast cannot fail.
        var sets = exposed.Entities.Select(e => (ODataEntitySet)e.Set).ToList();
        _byName = sets.ToDictionary(s => s.Name, StringComparer.Ordinal);
        _byType = sets.ToDictionary(s => s.ClrType);
    }

    /// <summary>
    /// Gets the EDM model.
    /// </summary>
    internal IEdmModel Model { get; }

    /// <summary>
    /// Gets what was left out of the model, and why; each was also logged as a warning.
    /// </summary>
    internal IReadOnlyList<string> Warnings { get; }

    /// <summary>
    /// Finds the descriptor of an EDM entity set.
    /// </summary>
    /// <param name="set">The EDM entity set.</param>
    /// <returns>The descriptor, or <see langword="null"/> if the set is not in this model.</returns>
    internal ODataEntitySet? FindSet(IEdmEntitySet set)
    {
        ArgumentNullException.ThrowIfNull(set);
        return set.Container == Model.EntityContainer ? _byName.GetValueOrDefault(set.Name) : null;
    }

    /// <summary>
    /// Finds the entity set of an entity type.
    /// </summary>
    /// <param name="clrType">The entity type.</param>
    /// <returns>The descriptor, or <see langword="null"/> if the type has no entity set in this model.</returns>
    internal ODataEntitySet? FindSet(Type clrType)
    {
        ArgumentNullException.ThrowIfNull(clrType);
        return _byType.GetValueOrDefault(clrType);
    }

    /// <summary>
    /// Finds the descriptor of a property of a set that is in the EDM model.
    /// </summary>
    /// <param name="set">An entity set of this schema.</param>
    /// <param name="name">The name of the property.</param>
    /// <returns>
    /// The descriptor, or <see langword="null"/> if the property is not in the model or the set is not in this schema.
    /// </returns>
    internal IPropertyDescriptor? Property(ODataEntitySet set, string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Entity(set)?.Property(name);
    }

    /// <summary>
    /// Finds the descriptor of a navigation of a set that is in the EDM model.
    /// </summary>
    /// <param name="set">An entity set of this schema.</param>
    /// <param name="name">The name of the navigation.</param>
    /// <returns>
    /// The descriptor, or <see langword="null"/> if the navigation is not in the model or the set is not in this
    /// schema.
    /// </returns>
    internal INavigationDescriptor? Navigation(ODataEntitySet set, string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Entity(set)?.Navigation(name);
    }

    /// <summary>
    /// Gives the property descriptors of a set that are in the EDM model, in descriptor order. Descriptors of
    /// properties EF ignores, of owned references and of properties without an EDM type are not; serialization,
    /// <c>$select</c> and inserts use only these.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="set">An entity set of this schema.</param>
    /// <returns>The exposed property descriptors; empty if the set is not in the model.</returns>
    internal IReadOnlyList<ODataProperty<T>> ExposedProperties<T>(ODataEntitySet<T> set)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(set);
        return Entity(set) is { } entity ? [.. set.Properties.Where(p => entity.Property(p.Name) is not null)] : [];
    }

    /// <summary>
    /// Gives the navigation descriptors of a set that are in the EDM model, in descriptor order.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="set">An entity set of this schema.</param>
    /// <returns>The exposed navigation descriptors; empty if the set is not in the model.</returns>
    internal IReadOnlyList<ODataNavigation<T>> ExposedNavigations<T>(ODataEntitySet<T> set)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(set);
        return Entity(set) is { } entity ? [.. set.Navigations.Where(n => entity.Navigation(n.Name) is not null)] : [];
    }

    /// <summary>
    /// Decides whether a property or navigation of a set is in the EDM model.
    /// </summary>
    /// <param name="set">An entity set of this schema.</param>
    /// <param name="member">The name of the property or navigation.</param>
    /// <returns>Whether the member is in the model.</returns>
    internal bool IsExposed(ODataEntitySet set, string member)
    {
        ArgumentNullException.ThrowIfNull(member);
        return Entity(set) is { } entity && (entity.Property(member) is not null || entity.Navigation(member) is not null);
    }

    /// <summary>
    /// Decides whether the database sets a property's value on insert, so that a client may not give one: the EF Core
    /// model marks it as generated on add, or gives it computed SQL.
    /// </summary>
    /// <param name="set">An entity set of this schema.</param>
    /// <param name="property">The name of the property.</param>
    /// <returns>Whether the property is set by the database.</returns>
    internal bool IsSetByServer(ODataEntitySet set, string property)
    {
        ArgumentNullException.ThrowIfNull(property);
        return Entity(set)?.Properties.Any(p => p.IsSetByServer && string.Equals(p.Property.Name, property, StringComparison.Ordinal)) == true;
    }

    /// <summary>
    /// Decides whether the database generates a property's value on add or on update (the EF Core model's
    /// <c>ValueGenerated</c> is not <c>Never</c>), which the core refuses to change.
    /// </summary>
    /// <param name="set">An entity set of this schema.</param>
    /// <param name="property">The name of the property.</param>
    /// <returns>Whether the property is generated; <see langword="false"/> if the set is not in this schema.</returns>
    internal bool IsGenerated(ODataEntitySet set, string property)
    {
        ArgumentNullException.ThrowIfNull(property);
        return Entity(set)?.Properties.Any(p => p.Property.ValueGenerated != ValueGenerated.Never && string.Equals(p.Property.Name, property, StringComparison.Ordinal)) == true;
    }

    /// <summary>
    /// Decides whether a set's entities carry a concurrency token: the EF Core model marks at least one property of the
    /// entity type, exposed or not, shadow properties included, as a concurrency token.
    /// </summary>
    /// <param name="set">An entity set of this schema.</param>
    /// <returns>Whether the set has a concurrency token; <see langword="false"/> if the set is not in this schema.</returns>
    internal bool HasConcurrency(ODataEntitySet set)
        => Entity(set) is { } entity && ConcurrencyTokens.Of(entity.EntityType).Count > 0;

    /// <summary>
    /// Decides whether a property of a set is one of its concurrency tokens in the EF Core model.
    /// </summary>
    /// <param name="set">An entity set of this schema.</param>
    /// <param name="property">The name of the property.</param>
    /// <returns>Whether the property is a concurrency token; <see langword="false"/> if the set is not in this schema.</returns>
    internal bool IsConcurrencyToken(ODataEntitySet set, string property)
    {
        ArgumentNullException.ThrowIfNull(property);
        return Entity(set)?.EntityType.FindProperty(property) is { IsConcurrencyToken: true };
    }

    /// <summary>
    /// Gives a parsed key as the core takes it: each part converted to the CLR type of its property, in the order of
    /// the EF Core primary key, matched by name, so that a key written in another order addresses the same entity.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="set">An entity set of this schema.</param>
    /// <param name="key">The key, parsed against this schema's model.</param>
    /// <returns>The single value of a one-part key; an <see cref="object"/> array in key order otherwise.</returns>
    /// <exception cref="InvalidOperationException">The set is not in this schema, or a key part has no descriptor or no value.</exception>
    /// <exception cref="ODataRequestException">A key value does not fit its property.</exception>
    internal object KeyOf<T>(ODataEntitySet<T> set, KeySegment key)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(key);
        var entity = Entity(set)
            ?? throw new InvalidOperationException($"The entity set '{set.Name}' is not in this schema.");
        var properties = entity.EntityType.FindPrimaryKey()!.Properties;
        var parts = new object[properties.Count];
        for (var i = 0; i < parts.Length; i++)
        {
            var name = properties[i].Name;
            var descriptor = set.FindProperty(name)
                ?? throw new InvalidOperationException($"The key property '{name}' of '{set.Name}' has no descriptor.");
            var value = key.Keys.FirstOrDefault(k => string.Equals(k.Key, name, StringComparison.Ordinal)).Value;
            parts[i] = descriptor.ClrValue(value)
                ?? throw new InvalidOperationException($"The key of '{set.Name}' has no value for '{name}'.");
        }

        return parts.Length == 1 ? parts[0] : parts;
    }

    /// <summary>
    /// Finds the exposed entity of a set, which only the set this schema was built with has; another set of the same
    /// entity type has none.
    /// </summary>
    /// <param name="set">An entity set.</param>
    /// <returns>The exposed entity, or <see langword="null"/> if the set is not in this schema.</returns>
    private ExposedEntity<IPropertyDescriptor, INavigationDescriptor>? Entity(ODataEntitySet set)
    {
        ArgumentNullException.ThrowIfNull(set);
        return FindSet(set.ClrType) == set ? _exposed.Find(set.ClrType) : null;
    }
}
