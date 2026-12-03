using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// One registered filter for an entity: where it applies and how to obtain its predicate.
/// </summary>
/// <typeparam name="T">The entity type the predicate is expressed over.</typeparam>
internal sealed record FilterEntry<T>(
    Type HookType,
    Type FilteredType,
    ScopeDefinition Scope,
    bool IsAsync,
    Func<IServiceProvider, ReadContext, ValueTask<Expression<Func<T, bool>>>> GetPredicate)
    where T : class;
