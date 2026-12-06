using System.Diagnostics.CodeAnalysis;

namespace LittleMonkeyGene;

/// <summary>
/// The reads of the API that a function may call.
/// </summary>
public interface IFunctionApi
{
    /// <summary>
    /// Starts a query at the entity set of <typeparamref name="T"/>.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <returns>An empty query description.</returns>
    ApiQuery<T> Query<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>()
        where T : class;
}
