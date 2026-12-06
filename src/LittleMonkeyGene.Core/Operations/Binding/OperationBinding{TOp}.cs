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
    internal List<Func<IServiceProvider, IAuthorize<TOp>>> Authorizers { get; } = [];

    internal override bool HasAuthorizers => Authorizers.Count > 0;

    internal override async ValueTask<Problem?> AuthorizeAsync(OperationScope scope, CancellationToken cancellationToken)
    {
        if (Authorizers.Count == 0)
        {
            return null;
        }

        var context = new AuthorizeContext
        {
            User = scope.User,
            DbContext = scope.DbContext,
            EntityType = OperationType,
            CancellationToken = cancellationToken,
            Items = scope.Items,
            Invocation = scope.Invocation,
            Operation = Operation.Invoke,
        };
        foreach (var resolve in Authorizers)
        {
            var result = await resolve(scope.Services).Authorize(context).ConfigureAwait(false);
            if (result.IsRejected)
            {
                return result.Problem;
            }
        }

        return null;
    }

    internal override ValueTask<object?> InvokeAsync(
        IServiceProvider services,
        object? bound,
        object args,
        FunctionContext context,
        CancellationToken cancellationToken)
        => invoke(services.GetRequiredService<TOp>(), bound, args, context, cancellationToken);
}
