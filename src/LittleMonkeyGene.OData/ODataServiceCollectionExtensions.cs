using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// Registers the OData adapter.
/// </summary>
public static class ODataServiceCollectionExtensions
{
    /// <summary>
    /// Registers what the OData endpoints of <typeparamref name="TContext"/> share. The EDM model is built once, on the
    /// first request, from a <typeparamref name="TContext"/> resolved in a fresh scope with no caller context applied,
    /// so a context that reads request state when it is created must allow that state to be missing. The
    /// <see cref="ApiModel"/>, the database context and the hooks are registered by the application.
    /// </summary>
    /// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
    /// <param name="services">The services of the application.</param>
    /// <param name="sets">Gives the entity set descriptors, normally the generated table; called once.</param>
    /// <returns>The same services, for chaining.</returns>
    public static IServiceCollection AddOData<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(
        this IServiceCollection services,
        Func<IReadOnlyList<ODataEntitySet>> sets)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(sets);
        services.TryAddSingleton(sp => new ODataService<TContext>(
            sp.GetRequiredService<IServiceScopeFactory>(),
            sp.GetRequiredService<ApiModel>(),
            sp.GetRequiredService<ILoggerFactory>(),
            sets));
        return services;
    }
}
