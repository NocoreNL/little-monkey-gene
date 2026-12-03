using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// An ordering key whose collections are filtered, together with the visibility of the references it reads.
/// An ordering step first orders by <c>Visible ? 0 : 1</c>, so that rows with a hidden reference sort last, then by
/// <c>Visible ? Body : default</c>, so that a hidden value never decides a position.
/// </summary>
/// <param name="Body">The key's body, with every collection navigation restricted to its visible elements.</param>
/// <param name="Visible">
/// The conjunction of the guards of every reference the key reads outside nested lambdas, each true when the
/// reference is missing or visible; <see langword="null"/> when the key reads no reference that has filters.
/// </param>
internal readonly record struct GuardedKey(Expression Body, Expression? Visible);
