using System.ComponentModel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace LittleMonkeyGene;

/// <summary>
/// Registers the model of a context as a <see cref="ContextModel{TContext}"/>, so that each context has its own.
/// Generated code calls this; an application does not need to.
/// </summary>
/// <remarks>
/// For code the source generator writes; not a supported API, and it can change in any release. The generator
/// ships with the library, so the code it writes always matches this version.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class ApiModelServiceCollectionExtensions
{
    /// <summary>
    /// Registers the model of <typeparamref name="TContext"/> as a singleton <see cref="ContextModel{TContext}"/>,
    /// built by <paramref name="build"/>. A second call for the same context changes nothing; a call for another
    /// context adds that context's model beside it. The model must have been built for <typeparamref name="TContext"/>,
    /// or resolving it fails.
    /// </summary>
    /// <typeparam name="TContext">The database context the model belongs to.</typeparam>
    /// <param name="services">The services of the application.</param>
    /// <param name="build">Builds the model when it is first resolved.</param>
    /// <returns>The same services, for chaining.</returns>
    public static IServiceCollection AddApiModel<TContext>(this IServiceCollection services, Func<ApiModel> build)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(build);
        services.TryAddSingleton(_ => new ContextModel<TContext>(build()));
        return services;
    }
}
