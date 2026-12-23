using System.ComponentModel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace LittleMonkeyGene;

/// <summary>
/// Registers the <see cref="ApiModel"/> of the one context marked <see cref="ApiContextAttribute"/>. Generated code
/// calls this; an application does not need to.
/// </summary>
/// <remarks>
/// For code the source generator writes; not a supported API, and it can change in any release. The generator
/// ships with the library, so the code it writes always matches this version.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class ApiModelServiceCollectionExtensions
{
    /// <summary>
    /// Registers the <see cref="ApiModel"/> as a singleton built by <paramref name="build"/>, and records that it
    /// belongs to <typeparamref name="TContext"/>. A model the application registered itself is left alone, and a
    /// second call for the same context changes nothing.
    /// </summary>
    /// <typeparam name="TContext">The database context the model belongs to.</typeparam>
    /// <param name="services">The services of the application.</param>
    /// <param name="build">Builds the model when it is first resolved.</param>
    /// <returns>The same services, for chaining.</returns>
    /// <exception cref="InvalidOperationException">
    /// The model of another context is already registered: one application serves one context marked
    /// <see cref="ApiContextAttribute"/>.
    /// </exception>
    public static IServiceCollection AddApiModel<TContext>(this IServiceCollection services, Func<ApiModel> build)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(build);

        var existing = services
            .Where(d => d.ServiceType == typeof(ApiModelOwner))
            .Select(d => d.ImplementationInstance)
            .OfType<ApiModelOwner>()
            .FirstOrDefault();
        if (existing is not null)
        {
            if (existing.ContextType == typeof(TContext))
            {
                return services;
            }

            throw new InvalidOperationException(
                $"The API model of {existing.ContextType.Name} is already registered. One application serves one context marked [ApiContext]; {typeof(TContext).Name} cannot be added as well.");
        }

        services.AddSingleton(new ApiModelOwner(typeof(TContext)));
        services.TryAddSingleton(_ => build());
        return services;
    }
}
