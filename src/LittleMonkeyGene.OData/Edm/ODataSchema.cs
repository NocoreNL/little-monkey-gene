using Microsoft.OData.Edm;

namespace LittleMonkeyGene;

/// <summary>
/// The EDM model of a context and the entity sets it exposes, built once at startup.
/// </summary>
internal sealed class ODataSchema
{
    private readonly Dictionary<string, ODataEntitySet> _byName;
    private readonly Dictionary<Type, ODataEntitySet> _byType;
    private readonly IReadOnlyDictionary<string, HashSet<string>> _exposed;
    private readonly IReadOnlyDictionary<string, HashSet<string>> _setByServer;

    /// <summary>
    /// Initializes a new instance of the <see cref="ODataSchema"/> class.
    /// </summary>
    /// <param name="model">The EDM model.</param>
    /// <param name="sets">The entity sets in the model.</param>
    /// <param name="exposed">Per entity set name, the names of the properties and navigations in the model.</param>
    /// <param name="setByServer">
    /// Per entity set name, the names of the exposed properties whose value the database sets on insert: generated on
    /// add (identity keys, row versions) or computed.
    /// </param>
    /// <param name="warnings">What was left out of the model, and why.</param>
    internal ODataSchema(
        IEdmModel model,
        IReadOnlyList<ODataEntitySet> sets,
        IReadOnlyDictionary<string, HashSet<string>> exposed,
        IReadOnlyDictionary<string, HashSet<string>> setByServer,
        IReadOnlyList<string> warnings)
    {
        _exposed = exposed;
        _setByServer = setByServer;
        Model = model;
        Warnings = warnings;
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
        return [.. set.Properties.Where(p => IsExposed(set, p.Name))];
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
        return [.. set.Navigations.Where(n => IsExposed(set, n.Name))];
    }

    /// <summary>
    /// Decides whether a property or navigation of a set is in the EDM model.
    /// </summary>
    /// <param name="set">An entity set of this schema.</param>
    /// <param name="member">The name of the property or navigation.</param>
    /// <returns>Whether the member is in the model.</returns>
    internal bool IsExposed(ODataEntitySet set, string member)
    {
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(member);
        return FindSet(set.ClrType) == set && _exposed.TryGetValue(set.Name, out var members) && members.Contains(member);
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
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(property);
        return FindSet(set.ClrType) == set && _setByServer.TryGetValue(set.Name, out var members) && members.Contains(property);
    }
}
