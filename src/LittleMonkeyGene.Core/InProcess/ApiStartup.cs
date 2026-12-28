using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// The startup check of a database context's API. Generated code calls this; an application calls the generated
/// <c>Validate{Context}Api</c> instead.
/// </summary>
/// <remarks>
/// For code the source generator writes; not a supported API, and it can change in any release. The generator
/// ships with the library, so the code it writes always matches this version.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class ApiStartup
{
    /// <summary>
    /// Checks the hook table against the model of <typeparamref name="TContext"/> and fails with every fault at once.
    /// The context comes from its factory when one is registered. With the in-process API registered, the check runs
    /// once per application and a later call throws the first failure again.
    /// </summary>
    /// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
    /// <param name="services">The application's service provider.</param>
    /// <exception cref="ApiModelValidationException">The hook table does not match the model.</exception>
    public static void Validate<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(IServiceProvider services)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(services);

        // A host with the hook table but without the in-process API, such as a test host, has no bootstrap; it still validates.
        var bootstrap = services.GetService<ContextBootstrap<TContext>>()
            ?? new ContextBootstrap<TContext>(
                services.GetRequiredService<IServiceScopeFactory>(),
                services.GetRequiredService<ContextModel<TContext>>().Model,
                services.GetService<ILoggerFactory>());
        _ = bootstrap.ValidatedModel;
    }
}
