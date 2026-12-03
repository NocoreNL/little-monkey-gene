namespace LittleMonkeyGene;

/// <summary>
/// Limits a filter on the same class to certain places in a request. A filter without this interface applies everywhere.
/// </summary>
/// <typeparam name="T">The entity type the filter on the same class applies to.</typeparam>
public interface IScoped<T>
    where T : class
{
    /// <summary>
    /// Declares where the filter applies, either by listing places or by listing exceptions.
    /// </summary>
    /// <param name="scope">The scope to configure.</param>
    static abstract void Scope(FilterScope<T> scope);
}
