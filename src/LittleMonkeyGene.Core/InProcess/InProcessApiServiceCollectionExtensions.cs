using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace LittleMonkeyGene;

/// <summary>
/// Registers the in-process API.
/// </summary>
public static class InProcessApiServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="IApi{TContext}"/> as a singleton. The <see cref="ApiModel"/>, the database context (or a
    /// factory for it), the hooks and the caller context classes are registered by the application. The in-process API
    /// does not use <see cref="ApiPipeline"/>; the adapters' registration adds that.
    /// </summary>
    /// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
    /// <param name="services">The services of the application.</param>
    /// <returns>The same services, for chaining.</returns>
    public static IServiceCollection AddInProcessApi<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(this IServiceCollection services)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IApi<TContext>>(sp => new Api<TContext>(
            sp.GetRequiredService<IServiceScopeFactory>(),
            sp.GetRequiredService<ApiModel>()));
        return services;
    }
}
