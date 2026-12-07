using HotChocolate.Execution.Configuration;
using LittleMonkeyGene.Samples.Shop;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.GraphQL.Tests.Http;

/// <summary>
/// The dependency injection container a test host is built on.
/// </summary>
public enum TestContainer
{
    /// <summary>
    /// The Microsoft container, as <c>WebApplication</c> builds it by default.
    /// </summary>
    Microsoft,

    /// <summary>
    /// Autofac, through <c>AutofacServiceProviderFactory</c> with nothing else registered.
    /// </summary>
    Autofac,
}

/// <summary>
/// The base of scenario classes that run once per container: a subclass names the container and whether the host
/// registers an <c>IDbContextFactory</c>, and every host the scenarios start is built that way.
/// </summary>
public abstract class HostScenarios
{
    /// <summary>
    /// Gets the container the hosts are built on.
    /// </summary>
    protected abstract TestContainer Container { get; }

    /// <summary>
    /// Gets a value indicating whether the hosts register an <c>IDbContextFactory</c> beside the context, so that
    /// every operation gets its own context and up to <c>MaxConcurrentOperations</c> of them run at once.
    /// </summary>
    protected virtual bool ContextFactory => false;

    /// <summary>
    /// Starts the sample's own <c>Program</c> on this class's container.
    /// </summary>
    /// <param name="bulkProducts">How many more products to give tenant 1.</param>
    /// <returns>The factory.</returns>
    protected Task<ShopFactory> StartShopAsync(int bulkProducts = 0)
        => ShopFactory.StartAsync(bulkProducts: bulkProducts, container: Container, contextFactory: ContextFactory);

    /// <summary>
    /// Starts a <see cref="GraphQLTestHost"/> on this class's container; the parameters are those of
    /// <see cref="GraphQLTestHost.StartAsync"/>.
    /// </summary>
    /// <param name="categories">Adds hooks to <see cref="Category"/>.</param>
    /// <param name="products">Adds hooks to <see cref="Product"/>.</param>
    /// <param name="stockLevels">Adds hooks to <see cref="StockLevel"/>.</param>
    /// <param name="services">Registers the test's own services.</param>
    /// <param name="options">Changes the adapter's options.</param>
    /// <param name="schema">Changes the schema.</param>
    /// <param name="tenantCallback">Whether to map the endpoint with the sample's <c>X-Tenant</c> callback.</param>
    /// <param name="model">Adds to the hook table, such as the test's own operations.</param>
    /// <param name="operations">Entries of the test's own operations, added to the sample's operation table.</param>
    /// <param name="database">Changes the options of the host's contexts, after the test database's own.</param>
    /// <returns>The started host.</returns>
    protected Task<GraphQLTestHost> StartHostAsync(
        Action<EntityBuilder<Category>>? categories = null,
        Action<EntityBuilder<Product>>? products = null,
        Action<EntityBuilder<StockLevel>>? stockLevels = null,
        Action<IServiceCollection>? services = null,
        Action<GraphQLOptions>? options = null,
        Action<IRequestExecutorBuilder>? schema = null,
        bool tenantCallback = true,
        Action<ApiModelBuilder>? model = null,
        IReadOnlyList<OperationEntry>? operations = null,
        Action<DbContextOptionsBuilder>? database = null)
        => GraphQLTestHost.StartAsync(
            categories,
            products,
            stockLevels,
            services,
            options,
            schema,
            factory: ContextFactory,
            tenantCallback: tenantCallback,
            container: Container,
            model: model,
            operations: operations,
            database: database);
}
