using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene;

/// <summary>
/// Creates callers for protocol adapters, whose operations run in the service scope of the current request instead
/// of a new scope per operation.
/// </summary>
internal static class RequestCallers
{
    /// <summary>
    /// Creates a caller whose operations run in <paramref name="requestServices"/>.
    /// </summary>
    /// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
    /// <param name="requestServices">The request's service provider; it is not disposed by the operations.</param>
    /// <param name="model">The hook table.</param>
    /// <param name="user">The caller.</param>
    /// <param name="values">The values for the caller context classes, with their static types.</param>
    /// <returns>A caller that runs its operations in the request scope.</returns>
    internal static ApiCaller<TContext> Create<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(
        IServiceProvider requestServices,
        ApiModel model,
        ClaimsPrincipal user,
        IReadOnlyList<(Type Type, object Value)> values)
        where TContext : DbContext
        => new(new OperationRunner<TContext>(requestServices, model), user, [.. values]);
}
