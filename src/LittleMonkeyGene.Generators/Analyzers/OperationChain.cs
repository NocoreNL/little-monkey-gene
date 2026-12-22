using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace LittleMonkeyGene.Generators.Analyzers;

/// <summary>
/// Walks a chain of calls, such as <c>api.For(user).Query&lt;T&gt;().Where(…)</c>, from one call to the call before it.
/// </summary>
internal static class OperationChain
{
    /// <summary>
    /// Returns what a call is made on: its instance, or the first argument of an extension method, as written.
    /// </summary>
    /// <param name="invocation">The call.</param>
    /// <returns>The receiver, not stripped, or <see langword="null"/> for a static call.</returns>
    internal static IOperation? Receiver(IInvocationOperation invocation)
        => invocation.Instance ?? (invocation.TargetMethod.IsExtensionMethod && invocation.Arguments.Length > 0 ? invocation.Arguments[0].Value : null);

    /// <summary>
    /// Strips the conversions and parentheses around an operation, and when asked the awaits too.
    /// </summary>
    /// <param name="operation">The operation.</param>
    /// <param name="throughAwait">Whether to strip an <c>await</c> as well.</param>
    /// <returns>The innermost operation.</returns>
    internal static IOperation Strip(IOperation operation, bool throughAwait)
    {
        while (true)
        {
            switch (operation)
            {
                case IConversionOperation conversion:
                    operation = conversion.Operand;
                    break;
                case IParenthesizedOperation parenthesized:
                    operation = parenthesized.Operand;
                    break;
                case IAwaitOperation awaited when throughAwait:
                    operation = awaited.Operation;
                    break;
                default:
                    return operation;
            }
        }
    }
}
