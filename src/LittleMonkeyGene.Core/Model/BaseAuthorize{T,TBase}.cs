namespace LittleMonkeyGene;

/// <summary>
/// Runs an authorizer written against a base type or interface of the entity as one of the entity's own.
/// </summary>
/// <remarks>Hook interfaces are invariant, so the hook cannot stand in the entity's own list; this adapter does.</remarks>
/// <typeparam name="T">The entity type.</typeparam>
/// <typeparam name="TBase">The base type or interface the hook is written against.</typeparam>
/// <param name="hook">The resolved hook.</param>
internal sealed class BaseAuthorize<T, TBase>(IAuthorize<TBase> hook) : IAuthorize<T>
    where T : class
    where TBase : class
{
    public ValueTask<HookResult> Authorize(AuthorizeContext context) => hook.Authorize(context);
}
