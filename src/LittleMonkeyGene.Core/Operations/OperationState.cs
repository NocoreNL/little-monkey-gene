using System.Security.Claims;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene;

/// <summary>
/// What a <see cref="FunctionContext"/> or <see cref="ActionContext"/> hands to the operation: the parts the runner
/// wires in for each invocation. A part that is not wired in throws when the operation asks for it.
/// </summary>
internal sealed class OperationState(ClaimsPrincipal user, Invocation invocation)
{
    internal ClaimsPrincipal User { get; } = user;

    internal Invocation Invocation { get; } = invocation;

    internal IFunctionApi? FunctionApi { get; init; }

    internal IActionApi? ActionApi { get; init; }

    internal IApiQuery? Query { get; init; }

    internal DbContext? Db { get; init; }

    internal Action<Func<CancellationToken, ValueTask>>? AfterCommit { get; init; }

    internal static T Require<T>(T? part, string name)
        where T : class
        => part ?? throw new NotSupportedException($"{name} is not available in this context.");
}
