using Microsoft.OData.Edm;

namespace LittleMonkeyGene;

/// <summary>
/// The EDM model of a context and the entity sets it exposes, built once at startup.
/// </summary>
internal sealed class ODataSchema
{
    private readonly Dictionary<string, ODataEntitySet> _byName;
    private readonly Dictionary<Type, ODataEntitySet> _byType;

    /// <summary>
    /// Initializes a new instance of the <see cref="ODataSchema"/> class.
    /// </summary>
    /// <param name="model">The EDM model.</param>
    /// <param name="sets">The entity sets in the model.</param>
    /// <param name="warnings">What was left out of the model, and why.</param>
    internal ODataSchema(IEdmModel model, IReadOnlyList<ODataEntitySet> sets, IReadOnlyList<string> warnings)
    {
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
}
