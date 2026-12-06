using System.Diagnostics.CodeAnalysis;

namespace LittleMonkeyGene;

/// <summary>
/// Entity sets inside an operation, with the filters and read authorization of the API applied.
/// </summary>
public interface IApiQuery
{
    /// <summary>
    /// Gets the set of <typeparamref name="T"/>, with its synchronous filters applied.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <returns>The filtered set.</returns>
    IQueryable<T> Set<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>()
        where T : class;

    /// <summary>
    /// Gets the set of <typeparamref name="T"/>, with every filter applied, asynchronous ones included.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="cancellationToken">Signals cancellation of the call.</param>
    /// <returns>The filtered set.</returns>
    ValueTask<IQueryable<T>> SetAsync<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(CancellationToken cancellationToken = default)
        where T : class;
}
