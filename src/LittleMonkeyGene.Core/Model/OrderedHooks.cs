namespace LittleMonkeyGene;

/// <summary>
/// The hooks of one stage, kept in execution order: ascending order value, then ordinal full type name, so that the
/// order is deterministic and independent of registration order.
/// </summary>
/// <typeparam name="THook">The hook interface of the stage.</typeparam>
internal sealed class OrderedHooks<THook>
{
    private readonly List<(int Order, string Name, Type HookType, Func<IServiceProvider, THook> Resolve)> _hooks = [];

    internal int Count => _hooks.Count;

    /// <summary>
    /// Gets the hooks in execution order, unresolved, for callers that must guard the resolution itself.
    /// </summary>
    internal IEnumerable<(Type HookType, Func<IServiceProvider, THook> Resolve)> Entries
        => _hooks.Select(static hook => (hook.HookType, hook.Resolve));

    internal void Add(int order, Type hookType, Func<IServiceProvider, THook> resolve)
    {
        _hooks.Add((order, hookType.FullName ?? hookType.Name, hookType, resolve));
        _hooks.Sort(static (x, y) => x.Order != y.Order
            ? x.Order.CompareTo(y.Order)
            : string.CompareOrdinal(x.Name, y.Name));
    }

    internal IEnumerable<THook> Resolve(IServiceProvider services)
    {
        foreach (var hook in _hooks)
        {
            yield return hook.Resolve(services);
        }
    }
}
