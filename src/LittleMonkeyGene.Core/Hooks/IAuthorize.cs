namespace LittleMonkeyGene;

/// <summary>
/// A policy that decides whether the caller may perform an operation on an entity type at all. Every authorizer must let the request continue.
/// </summary>
/// <typeparam name="T">The entity type, or a base type or interface of the entities, the hook applies to.</typeparam>
public interface IAuthorize<T>
    where T : class
{
    /// <summary>
    /// Decides whether the operation may proceed.
    /// </summary>
    /// <param name="context">The operation and the caller.</param>
    /// <returns><see cref="HookResult.Continue"/> to allow, or a rejection.</returns>
    ValueTask<HookResult> Authorize(AuthorizeContext context);
}
