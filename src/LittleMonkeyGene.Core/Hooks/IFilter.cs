using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// A policy that restricts which rows the caller may see. All filters that apply to an occurrence of an entity are combined with AND.
/// </summary>
/// <typeparam name="T">The entity type, or a base type or interface of the entities, the hook applies to.</typeparam>
public interface IFilter<T>
    where T : class
{
    /// <summary>
    /// Builds the predicate for one occurrence of the entity in a request.
    /// </summary>
    /// <param name="context">The occurrence being filtered.</param>
    /// <returns>A predicate that is translated into the query.</returns>
    Expression<Func<T, bool>> Filter(ReadContext context);
}
