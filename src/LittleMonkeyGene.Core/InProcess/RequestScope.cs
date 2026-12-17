using System.Security.Claims;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene;

/// <summary>
/// A scope source that runs every operation in the current request's scope, which it never disposes.
/// </summary>
internal sealed class RequestScope : ScopeSource
{
    private readonly IServiceProvider _requestServices;

    /// <summary>
    /// Initializes a new instance of the <see cref="RequestScope"/> class.
    /// </summary>
    /// <param name="requestServices">The request's service provider.</param>
    internal RequestScope(IServiceProvider requestServices)
    {
        _requestServices = requestServices;
    }

    /// <inheritdoc/>
    internal override IServiceScopeFactory ScopeFactory => _requestServices.GetRequiredService<IServiceScopeFactory>();

    /// <inheritdoc/>
    internal override async Task<TResult> RunAsync<TResult>(
        object runner,
        ClaimsPrincipal user,
        IReadOnlyList<(Type Type, object Value)> values,
        Func<IServiceProvider, Task<TResult>> run)
    {
        RequestCallers.Enter(_requestServices, runner, user, values);
        return await run(_requestServices).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    internal override IServiceProvider Enter(
        object runner,
        ClaimsPrincipal user,
        IReadOnlyList<(Type Type, object Value)> values)
    {
        RequestCallers.Enter(_requestServices, runner, user, values);
        return _requestServices;
    }
}
