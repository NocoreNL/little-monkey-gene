namespace LittleMonkeyGene;

/// <summary>
/// Runs a before-insert step written against a base type or interface of the entity.
/// </summary>
/// <remarks>
/// Hook interfaces are invariant, so the hook cannot stand in the entity's own list; this adapter does, handing it the
/// item as <typeparamref name="TBase"/> and a view of the context. The registration checks that
/// <typeparamref name="T"/> is assignable to <typeparamref name="TBase"/>, which makes the cast safe.
/// </remarks>
/// <typeparam name="T">The entity type.</typeparam>
/// <typeparam name="TBase">The base type or interface the hook is written against.</typeparam>
/// <param name="hook">The resolved hook.</param>
internal sealed class BaseBeforeInsert<T, TBase>(IBeforeInsert<TBase> hook) : IBeforeInsert<T>
    where T : class
    where TBase : class
{
    public ValueTask<HookResult> BeforeInsert(T item, WriteContext<T> context) => hook.BeforeInsert((TBase)(object)item, context.As<TBase>());
}
