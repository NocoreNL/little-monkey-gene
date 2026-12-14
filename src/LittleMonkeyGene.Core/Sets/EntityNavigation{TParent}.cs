namespace LittleMonkeyGene;

/// <summary>
/// A navigation of entity type <typeparamref name="TParent"/>, which a visitor receives at its target type.
/// </summary>
/// <typeparam name="TParent">The entity type that declares the navigation.</typeparam>
internal abstract class EntityNavigation<TParent> : EntityNavigation
    where TParent : class
{
    private protected EntityNavigation(string name)
        : base(name)
    {
    }

    /// <summary>
    /// Calls the visitor with this navigation at its target type and gives its result.
    /// </summary>
    /// <typeparam name="TResult">The type of the visitor's result.</typeparam>
    /// <param name="visitor">The visitor.</param>
    /// <returns>The visitor's result.</returns>
    internal abstract TResult Accept<TResult>(IEntityNavigationVisitor<TParent, TResult> visitor);
}
