namespace LittleMonkeyGene;

/// <summary>
/// What <see cref="ExposedModelBuilder.Build"/> keeps of the EF Core model, and the warnings for what it leaves out.
/// </summary>
/// <typeparam name="TProperty">The adapter's property descriptor type.</typeparam>
/// <typeparam name="TNavigation">The adapter's navigation descriptor type.</typeparam>
internal sealed class ExposedModel<TProperty, TNavigation>
    where TProperty : class, IPropertyDescriptor
    where TNavigation : class, INavigationDescriptor
{
    private readonly Dictionary<Type, ExposedEntity<TProperty, TNavigation>> _byClrType;

    /// <summary>
    /// Initializes a new instance of the <see cref="ExposedModel{TProperty, TNavigation}"/> class.
    /// </summary>
    /// <param name="entities">The exposed entities, in the order of their sets.</param>
    /// <param name="warnings">The warnings, in the order met.</param>
    internal ExposedModel(IReadOnlyList<ExposedEntity<TProperty, TNavigation>> entities, IReadOnlyList<string> warnings)
    {
        Entities = entities;
        Warnings = warnings;
        _byClrType = entities.ToDictionary(e => e.Set.ClrType);
    }

    /// <summary>
    /// Gets the exposed entities, in the order of their sets.
    /// </summary>
    internal IReadOnlyList<ExposedEntity<TProperty, TNavigation>> Entities { get; }

    /// <summary>
    /// Gets one warning per thing left out, in the order met.
    /// </summary>
    internal IReadOnlyList<string> Warnings { get; }

    /// <summary>
    /// Finds the exposed entity of a CLR type.
    /// </summary>
    /// <param name="clrType">The entity type.</param>
    /// <returns>The exposed entity, or <see langword="null"/> if the type has no exposed set.</returns>
    internal ExposedEntity<TProperty, TNavigation>? Find(Type clrType) => _byClrType.GetValueOrDefault(clrType);
}
