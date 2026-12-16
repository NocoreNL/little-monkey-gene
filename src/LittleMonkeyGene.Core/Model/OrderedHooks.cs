namespace LittleMonkeyGene;

/// <summary>
/// The hooks of one stage, kept in execution order: ascending order value, then ordinal full type name, so that the
/// order is deterministic and independent of registration order. Registrations of one hook class with the same order
/// (a class registered for the entity and for one of its base types, say) keep the order they were registered in.
/// </summary>
/// <typeparam name="THook">The delegate type the stage stores.</typeparam>
internal sealed class OrderedHooks<THook>
{
    private readonly List<(int Order, string Name, int Index, Type HookType, Func<IServiceProvider, THook> Resolve)> _hooks = [];

    internal int Count => _hooks.Count;

    /// <summary>
    /// Gets the hooks in execution order, unresolved, for callers that must guard the resolution itself.
    /// </summary>
    internal IEnumerable<(Type HookType, Func<IServiceProvider, THook> Resolve)> Entries
        => _hooks.Select(static hook => (hook.HookType, hook.Resolve));

    internal void Add(int order, Type hookType, Func<IServiceProvider, THook> resolve)
    {
        _hooks.Add((order, hookType.FullName ?? hookType.Name, _hooks.Count, hookType, resolve));
        _hooks.Sort(static (x, y) =>
        {
            if (x.Order != y.Order)
            {
                return x.Order.CompareTo(y.Order);
            }

            var byName = string.CompareOrdinal(x.Name, y.Name);
            return byName != 0 ? byName : x.Index.CompareTo(y.Index);
        });
    }

    internal IEnumerable<THook> Resolve(IServiceProvider services)
    {
        foreach (var hook in _hooks)
        {
            yield return hook.Resolve(services);
        }
    }
}
