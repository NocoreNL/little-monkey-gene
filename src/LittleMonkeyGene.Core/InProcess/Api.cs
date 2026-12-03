using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene;

/// <summary>
/// The default <see cref="IApi{TContext}"/>: every operation runs in a new scope of the root service provider.
/// </summary>
/// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
/// <param name="scopes">Creates the scope of each operation; from the root provider.</param>
/// <param name="model">The hook table.</param>
internal sealed class Api<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(IServiceScopeFactory scopes, ApiModel model) : IApi<TContext>
    where TContext : DbContext
{
    private readonly OperationRunner<TContext> _runner = new(scopes, model);

    /// <inheritdoc/>
    public ApiCaller<TContext> For(ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return new ApiCaller<TContext>(_runner, user, []);
    }
}
