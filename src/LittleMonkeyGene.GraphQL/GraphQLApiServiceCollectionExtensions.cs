using System.Diagnostics.CodeAnalysis;
using HotChocolate.Execution.Configuration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene;

/// <summary>
/// Registers the GraphQL adapter.
/// </summary>
public static class GraphQLApiServiceCollectionExtensions
{
    /// <summary>
    /// Registers the GraphQL schema of <typeparamref name="TContext"/>: a Hot Chocolate schema named after the context,
    /// whose types and fields come from the EF Core model and the entity set descriptors. The <see cref="ApiModel"/>,
    /// the database context and the hooks are registered by the application.
    /// </summary>
    /// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
    /// <param name="services">The services of the application.</param>
    /// <param name="sets">Gives the entity set descriptors, normally the generated table; called once.</param>
    /// <param name="configure">Changes the adapter's options; <see langword="null"/> keeps the defaults.</param>
    /// <returns>The builder of the context's schema, for adding the host's own types and options.</returns>
    /// <exception cref="ArgumentOutOfRangeException">An option is out of range.</exception>
    public static IRequestExecutorBuilder AddGraphQLApi<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(
        this IServiceCollection services,
        Func<IReadOnlyList<GraphQLEntitySet>> sets,
        Action<GraphQLApiOptions>? configure = null)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(sets);
        var options = new GraphQLApiOptions();
        configure?.Invoke(options);
        options.Validate();
        services.AddSingleton(new GraphQLRegistration<TContext>(options, sets));
        return services.AddGraphQLServer(typeof(TContext).Name);
    }
}
