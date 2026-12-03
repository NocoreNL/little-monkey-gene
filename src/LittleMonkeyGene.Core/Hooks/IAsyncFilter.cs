using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// A filter that must await something, such as a cache lookup, before it can build its predicate.
/// </summary>
/// <typeparam name="T">The entity type, or a base type or interface of the entities, the hook applies to.</typeparam>
public interface IAsyncFilter<T>
    where T : class
{
    /// <summary>
    /// Builds the predicate for one occurrence of the entity in a request.
    /// </summary>
    /// <param name="context">The occurrence being filtered.</param>
    /// <returns>A predicate that is translated into the query.</returns>
    ValueTask<Expression<Func<T, bool>>> FilterAsync(ReadContext context);
}
