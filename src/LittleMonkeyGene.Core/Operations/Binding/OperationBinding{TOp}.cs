using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene;

/// <summary>
/// The authorizers and the invoke delegate of one operation class.
/// </summary>
/// <typeparam name="TOp">The operation class.</typeparam>
internal sealed class OperationBinding<TOp>(
    string name,
    OperationKind kind,
    BindingKind binding,
    Type? boundType,
    Type argsType,
    [DynamicallyAccessedMembers(Trimming.ResultMembers)] Type resultType,
    Func<TOp, object?, object, FunctionContext, CancellationToken, ValueTask<object?>> invoke)
    : OperationBinding(name, typeof(TOp), kind, binding, boundType, argsType, resultType)
    where TOp : class
{
    /// <summary>
    /// Gets the authorizers of the operation, in registration order.
    /// </summary>
    internal Authorizers Authorizers { get; } = new();

    internal override bool HasAuthorizers => Authorizers.Count > 0;

    internal override ValueTask<Problem?> AuthorizeAsync(OperationScope scope, CancellationToken cancellationToken)
        => Authorizers.RunAsync(OperationType, Operation.Invoke, scope, cancellationToken);

    internal override ValueTask<object?> InvokeAsync(
        IServiceProvider services,
        object? bound,
        object args,
        FunctionContext context,
        CancellationToken cancellationToken)
        => invoke(services.GetRequiredService<TOp>(), bound, args, context, cancellationToken);
}
