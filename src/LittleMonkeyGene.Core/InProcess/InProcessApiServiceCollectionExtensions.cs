using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// Registers the in-process API.
/// </summary>
/// <remarks>
/// For code the source generator writes; not a supported API, and it can change in any release. The generator
/// ships with the library, so the code it writes always matches this version.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class InProcessApiServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="IApi{TContext}"/> as a singleton. The model, as a <see cref="ContextModel{TContext}"/>, the
    /// database context (or a factory for it), the hooks and the caller context classes are registered by the
    /// application. When an
    /// <see cref="ILoggerFactory"/> is registered, failures that must not change a result, such as a failing
    /// after-commit hook, are logged in the <c>LittleMonkeyGene</c> category.
    /// </summary>
    /// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
    /// <param name="services">The services of the application.</param>
    /// <returns>The same services, for chaining.</returns>
    public static IServiceCollection AddInProcessApi<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(this IServiceCollection services)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        ContextBootstrap<TContext>.TryAdd(services);
        services.TryAddSingleton<IApi<TContext>>(sp => new Api<TContext>(
            sp.GetRequiredService<IServiceScopeFactory>(),
            sp.GetRequiredService<ContextModel<TContext>>().Model,
            sp.GetService<ILoggerFactory>()));
        return services;
    }
}
