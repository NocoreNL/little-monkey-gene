namespace LittleMonkeyGene;

/// <summary>
/// An authorizer as a binding stores it: the <c>Authorize</c> method of a hook class, whether it is written against
/// the entity itself or, since <see cref="AuthorizeContext"/> is not generic, against a base type or interface of it.
/// </summary>
/// <param name="context">The context of the operation to authorize.</param>
/// <returns>The rejection, or <see cref="HookResult.Continue"/>.</returns>
internal delegate ValueTask<HookResult> AuthorizeHook(AuthorizeContext context);
