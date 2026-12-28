using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// Registers the OData adapter.
/// </summary>
/// <remarks>
/// For code the source generator writes; not a supported API, and it can change in any release. The generator
/// ships with the library, so the code it writes always matches this version.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class ODataServiceCollectionExtensions
{
    /// <summary>
    /// Registers what the OData endpoints of <typeparamref name="TContext"/> share, with the entity sets of the
    /// context's entity table, which the generated <c>Add{Context}Api</c> registers. The generated
    /// <c>Add{Context}OData</c> calls both. The operations of the context's operation table, which
    /// <c>Add{Context}Api</c> registers too, become functions and actions; without the table there are none. The EDM
    /// model is built once, when the host starts, from the EF Core model of a <typeparamref name="TContext"/> resolved
    /// in a fresh scope with no caller context applied, so a context that reads request state when it is created must
    /// allow that state to be missing. That context is created once for the context type, and its model and provider
    /// name are shared with the GraphQL adapter and the in-process API of the same context. A descriptor table that
    /// does not match the EF Core model, such as a key property without a descriptor, or an operation named like a
    /// type of the model, makes the host fail to start. When the host starts, the API model is also checked against
    /// the EF Core model, once for the context type, and an <see cref="ApiModelValidationException"/> listing every
    /// fault stops the host. The model, as a <see cref="ContextModel{TContext}"/>, the database context and the hooks
    /// are registered by the application. A second call for the same context is ignored.
    /// </summary>
    /// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
    /// <param name="services">The services of the application.</param>
    /// <returns>The same services, for chaining.</returns>
    /// <remarks>
    /// Without the entity table the host fails to start with an <see cref="InvalidOperationException"/> that names
    /// the missing <c>Add{Context}Api</c>.
    /// </remarks>
    public static IServiceCollection AddOData<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(
        this IServiceCollection services)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        return AddODataCore<TContext>(services, static sp =>
        {
            // Checked before anything else the service needs, so that a host that skipped Add{Context}Api learns
            // which call is missing rather than which service.
            var table = sp.GetService<EntityTable<TContext>>()
                ?? throw new InvalidOperationException(
                    $"No descriptor table is registered for {typeof(TContext).Name}. Call the generated Add{GeneratedNames.Of(typeof(TContext))}Api() (or Add{GeneratedNames.Of(typeof(TContext))}OData()) first.");
            return () => EntitySets.Build(table.Sets, ODataProtocol.Instance);
        });
    }

    /// <summary>
    /// Registers what the OData endpoints of <typeparamref name="TContext"/> share, with entity set entries written by
    /// hand rather than taken from the entity table, for the adapter's tests.
    /// </summary>
    /// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
    /// <param name="services">The services of the application.</param>
    /// <param name="entries">Gives the entity set entries the descriptors are built from; called once, at the host's start.</param>
    /// <returns>The same services, for chaining.</returns>
    internal static IServiceCollection AddOData<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(
        this IServiceCollection services,
        Func<IReadOnlyList<EntitySetEntry>> entries)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(entries);
        return AddODataCore<TContext>(services, _ => () => EntitySets.Build(entries(), ODataProtocol.Instance));
    }

    /// <summary>
    /// Registers the service and its start-up check once per context.
    /// </summary>
    /// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
    /// <param name="services">The services of the application.</param>
    /// <param name="sets">Reads from the application's services where Core's entity sets come from.</param>
    /// <returns>The same services, for chaining.</returns>
    private static IServiceCollection AddODataCore<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(
        IServiceCollection services,
        Func<IServiceProvider, Func<IReadOnlyList<EntitySet>>> sets)
        where TContext : DbContext
    {
        ContextBootstrap<TContext>.TryAdd(services);
        if (services.Any(d => d.ServiceType == typeof(ODataService<TContext>)))
        {
            return services;
        }

        services.AddSingleton(sp =>
        {
            // The sets first: a host without the entity table learns that from them, before the bootstrap needs the
            // API model.
            var built = sets(sp);
            return new ODataService<TContext>(
                sp.GetRequiredService<ContextBootstrap<TContext>>(),
                sp.GetRequiredService<ContextModel<TContext>>().Model,
                sp.GetRequiredService<ILoggerFactory>(),
                built,
                sp.GetService<OperationTable<TContext>>());
        });
        services.AddSingleton<IHostedService>(sp => new ODataSchemaStartup<TContext>(sp.GetRequiredService<ODataService<TContext>>()));
        return services;
    }
}
