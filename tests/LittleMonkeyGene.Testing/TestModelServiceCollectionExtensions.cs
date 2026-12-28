using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.Testing;

/// <summary>
/// Registers a hand-built model for a test host, in place of the generated <c>Add{Context}Api</c>. Every registration
/// uses <c>AddSingleton</c>, so the last one wins: a test model added after the generated call replaces the generated
/// model, and one added before it wins too, because the generated call adds its model only when none is registered.
/// </summary>
public static class TestModelServiceCollectionExtensions
{
    /// <summary>
    /// Registers the model of <typeparamref name="TContext"/>, built by <paramref name="build"/> from
    /// <see cref="ApiModelBuilder.For{TContext}"/>.
    /// </summary>
    /// <typeparam name="TContext">The database context the host serves.</typeparam>
    /// <param name="services">The services of the host.</param>
    /// <param name="build">Adds the entities, hooks and operations of the model.</param>
    /// <returns>The same services, for chaining.</returns>
    public static IServiceCollection AddTestModel<TContext>(this IServiceCollection services, Func<ApiModelBuilder, ApiModelBuilder> build)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(build);
        return services.AddTestModel<TContext>(build(ApiModelBuilder.For<TContext>()).Build());
    }

    /// <summary>
    /// Registers a model built with <see cref="ApiModelBuilder.For{TContext}"/>, for a test that also uses the model
    /// itself.
    /// </summary>
    /// <typeparam name="TContext">The database context the host serves.</typeparam>
    /// <param name="services">The services of the host.</param>
    /// <param name="model">The model, built for <typeparamref name="TContext"/>.</param>
    /// <returns>The same services, for chaining.</returns>
    public static IServiceCollection AddTestModel<TContext>(this IServiceCollection services, ApiModel model)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton(new ContextModel<TContext>(model));

        // TRANSITIONAL: removed in the next commit, when the resolutions read ContextModel<TContext>.
        services.AddSingleton(model);
        return services;
    }
}
