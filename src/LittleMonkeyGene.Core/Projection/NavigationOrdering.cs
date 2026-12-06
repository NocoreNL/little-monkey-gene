using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// One ordering term of a navigation in a selection.
/// </summary>
/// <param name="Key">The key, a lambda <c>Func&lt;TChild, TValue&gt;</c> over the related entity.</param>
/// <param name="Descending">Whether the term orders descending.</param>
internal readonly record struct NavigationOrdering(LambdaExpression Key, bool Descending);
