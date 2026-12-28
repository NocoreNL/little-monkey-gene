using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using HotChocolate;
using HotChocolate.AspNetCore;
using HotChocolate.Execution;
using HotChocolate.Execution.Configuration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// Registers the GraphQL adapter.
/// </summary>
/// <remarks>
/// For code the source generator writes; not a supported API, and it can change in any release. The generator
/// ships with the library, so the code it writes always matches this version.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class GraphQLApiServiceCollectionExtensions
{
    /// <summary>
    /// Registers the GraphQL schema of <typeparamref name="TContext"/>: a Hot Chocolate schema named after the context's
    /// namespace and generated name with double underscores for dots, such as <c>Shop__Data__ShopContext</c> for
    /// <c>Shop.Data.ShopContext</c>, <c>Shop__Outer_Db</c> for a context <c>Db</c> nested in <c>Outer</c>, and the
    /// generated name alone in the global namespace; whose types and fields come from the EF Core model and the entity
    /// sets of the context's entity table, which the generated <c>Add{Context}Api</c> registers. The generated <c>Add{Context}GraphQL</c> calls both. The schema is
    /// built once, when the host starts, from the EF Core model of a <typeparamref name="TContext"/> resolved in a
    /// fresh scope with no caller context applied, so a context that reads request state when it is created must allow
    /// that state to be missing. That context is created once for the context type, and its model and provider name
    /// are shared with the OData adapter and the in-process API of the same context. A descriptor table that does not
    /// match the EF Core model, such as a key property without a descriptor, makes the host fail to start. When the
    /// host starts, the API model is also checked against the EF Core model, once for the context type, and an
    /// <see cref="ApiModelValidationException"/> listing every fault stops the host; so does a schema without a
    /// <c>Query</c> field, when every entity set is hidden or nested-only and there are no functions. The
    /// model, as a <see cref="ContextModel{TContext}"/>, the database context and the hooks are registered by the
    /// application. A second call for the same context changes nothing and returns the builder of the same schema.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The schema keeps Hot Chocolate's default security (introspection off outside Development, a field cycle depth of
    /// 3, the cost analyser, whose limits are enforced only when <see cref="GraphQLOptions.EnforceCostLimits"/> is
    /// set). Query resolvers take their services from the request's scope, HTTP request batching is off, and the
    /// endpoint is served with <see cref="GraphQLApiEndpointRouteBuilderExtensions.MapGraphQLApi{TContext}"/>.
    /// </para>
    /// <para>
    /// Introspection off does not hide the schema: Hot Chocolate still serves its SDL at <c>GET /graphql?sdl</c> in
    /// every environment, Production included. A host that must not publish its schema has to refuse that request itself.
    /// </para>
    /// <para>
    /// A field the host adds to a generated type sees only what the root query loaded: a navigation the client did not
    /// select reads as its default (an empty list or <see langword="null"/>). Host fields do not run through the hook
    /// pipeline unless they call the in-process API.
    /// </para>
    /// <para>
    /// Root fields run in parallel, and the adapter's operations hold a per-request lock on the request's
    /// <typeparamref name="TContext"/> that host fields do not take. A host field must therefore not use the request's
    /// <typeparamref name="TContext"/> unless an <see cref="IDbContextFactory{TContext}"/> is registered, which gives
    /// each adapter operation a context of its own. The caller context classes must be thread-safe as well as
    /// idempotent: they are applied once when the request arrives and again by every operation, and with a context
    /// factory the operations of one request run at the same time, beside the host's fields.
    /// </para>
    /// <para>
    /// Every HTTP request gets one caller, whose caller context classes are applied to the request's scope when the
    /// request arrives, so a host field that injects scoped state (a tenant) sees the request's, even when no adapter
    /// field runs. When the mapping's caller values callback fails, or a required caller context value is missing,
    /// nothing is applied: host fields then see unfilled caller context state, and every adapter field fails with the
    /// stored error (<c>INVALID_ARGUMENT</c> for a <see cref="GraphQLBadRequestException"/>, else <c>INTERNAL</c>).
    /// </para>
    /// <para>
    /// The registration installs the schema's HTTP request interceptor, which gives every request its caller; a host
    /// interceptor registered with <c>AddHttpRequestInterceptor</c> replaces it, and the adapter's fields then fail.
    /// </para>
    /// <para>
    /// Without the entity table the host fails to start with an <see cref="InvalidOperationException"/> that names
    /// the missing <c>Add{Context}Api</c>. GraphQL requires at least one field of <c>Query</c>, so a schema without
    /// any fails to start too: no entity set is exposed at the top level (every one is hidden, nested-only or left out)
    /// and there are no functions.
    /// </para>
    /// </remarks>
    /// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
    /// <param name="services">The services of the application.</param>
    /// <param name="configure">Changes the adapter's options; <see langword="null"/> keeps the defaults.</param>
    /// <returns>The builder of the context's schema, for adding the host's own types and options.</returns>
    /// <exception cref="ArgumentOutOfRangeException">An option is out of range.</exception>
    public static IRequestExecutorBuilder AddGraphQLApi<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(
        this IServiceCollection services,
        Action<GraphQLOptions>? configure = null)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        return AddGraphQLApiCore<TContext>(
            services,
            static sp =>
            {
                // Checked before anything else the service needs, so that a host that skipped Add{Context}Api learns
                // which call is missing rather than which service.
                var table = sp.GetService<EntityTable<TContext>>()
                    ?? throw new InvalidOperationException(
                        $"No descriptor table is registered for {typeof(TContext).Name}. Call the generated Add{GeneratedNames.Of(typeof(TContext))}Api() (or Add{GeneratedNames.Of(typeof(TContext))}GraphQL()) first.");
                return () => EntitySets.Build(table.Sets, GraphQLProtocol.Instance);
            },
            configure);
    }

    /// <summary>
    /// Registers the GraphQL schema of <typeparamref name="TContext"/> with entity sets built by hand rather than from
    /// the entity table, for the adapter's tests.
    /// </summary>
    /// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
    /// <param name="services">The services of the application.</param>
    /// <param name="entries">Gives the entity set entries Core's entity sets are built from; called once, at the host's start.</param>
    /// <param name="configure">Changes the adapter's options; <see langword="null"/> keeps the defaults.</param>
    /// <returns>The builder of the context's schema.</returns>
    /// <exception cref="ArgumentOutOfRangeException">An option is out of range.</exception>
    internal static IRequestExecutorBuilder AddGraphQLApi<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(
        this IServiceCollection services,
        Func<IReadOnlyList<EntitySetEntry>> entries,
        Action<GraphQLOptions>? configure = null)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(entries);
        return AddGraphQLApiCore<TContext>(services, _ => () => EntitySets.Build(entries(), GraphQLProtocol.Instance), configure);
    }

    /// <summary>
    /// Registers the service, its start-up build and the schema once per context.
    /// </summary>
    /// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
    /// <param name="services">The services of the application.</param>
    /// <param name="sets">Reads from the application's services where Core's entity sets come from.</param>
    /// <param name="configure">Changes the adapter's options; <see langword="null"/> keeps the defaults.</param>
    /// <returns>The builder of the context's schema.</returns>
    private static IRequestExecutorBuilder AddGraphQLApiCore<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(
        IServiceCollection services,
        Func<IServiceProvider, Func<IReadOnlyList<EntitySet>>> sets,
        Action<GraphQLOptions>? configure)
        where TContext : DbContext
    {
        var name = GraphQLService<TContext>.SchemaName;
        ContextBootstrap<TContext>.TryAdd(services);
        if (services.Any(d => d.ServiceType == typeof(GraphQLService<TContext>)))
        {
            // AddGraphQL only gives the builder of the named schema; AddGraphQLServer would add its defaults again.
            return services.AddGraphQL(name);
        }

        var options = new GraphQLOptions();
        configure?.Invoke(options);
        options.Validate();
        services.AddSingleton(sp =>
        {
            // The sets first: a host without the entity table learns that from them, before the bootstrap needs the
            // API model.
            var built = sets(sp);
            return new GraphQLService<TContext>(
                sp.GetRequiredService<ContextBootstrap<TContext>>(),
                sp.GetRequiredService<ContextModel<TContext>>().Model,
                sp.GetRequiredService<ILoggerFactory>(),
                options,
                built,
                sp.GetService<OperationTable<TContext>>());
        });

        // Before AddGraphQLServer, whose own warm-up service would otherwise meet a descriptor problem first, wrapped.
        services.AddSingleton<IHostedService>(sp => new GraphQLSchemaStartup<TContext>(
            sp.GetRequiredService<GraphQLService<TContext>>(),
            sp.GetRequiredService<IRequestExecutorProvider>()));

        return services
            .AddGraphQLServer(name)
            .AddApplicationService<GraphQLService<TContext>>()
            .AddTypeModule(sp => new GraphQLTypeModule<TContext>(sp.GetRequiredService<GraphQLService<TContext>>()))
            .ModifyOptions(o => o.DefaultQueryDependencyInjectionScope = DependencyInjectionScope.Request)
            .ModifyCostOptions(o => o.EnforceCostLimits = options.EnforceCostLimits)
            .ModifyServerOptions(o => o.Batching = AllowedBatching.None)
            .AddHttpRequestInterceptor(sp => new GraphQLRequestInterceptor<TContext>(sp.GetRequiredService<GraphQLService<TContext>>()));
    }
}
