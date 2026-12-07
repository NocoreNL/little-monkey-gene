using System.Diagnostics.CodeAnalysis;

namespace LittleMonkeyGene;

/// <summary>
/// Takes what a walked path addresses, with the entity type of its end closed, in place of the read that
/// <see cref="PathWalker{TContext}"/> otherwise does: an operation bound to the entity or the collection at the end.
/// </summary>
internal interface IODataPathEnd
{
    /// <summary>
    /// Serves the end of the path.
    /// </summary>
    /// <typeparam name="T">The entity type at the end of the path.</typeparam>
    /// <param name="target">What the path addresses; its anchor, if any, is not checked yet.</param>
    /// <returns>A task that completes when the response is written.</returns>
    Task EndAsync<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(ODataReadTarget<T> target)
        where T : class;
}
