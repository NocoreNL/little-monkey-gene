using LittleMonkeyGene.Core.Tests.Shop;
using LittleMonkeyGene.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene.Core.Tests.Validation;

public sealed class ContextBootstrapTests
{
    // The event id of Log.ReferencedHookUnused in the core, which is internal to it.
    private const int ReferencedHookUnusedEventId = 6;

    private const string Sqlite = "Microsoft.EntityFrameworkCore.Sqlite";

    private static readonly ApiModel ValidModel = ApiModelBuilder.For<ShopContext>()
        .Entity<Category>("Categories", _ => { })
        .Entity<Product>("Products", _ => { })
        .Build();

    [Fact]
    public void Reads_the_model_once_from_the_factory()
    {
        var factory = new CountingFactory();
        using var provider = new ServiceCollection().AddSingleton<IDbContextFactory<ShopContext>>(factory).BuildServiceProvider();
        var bootstrap = Bootstrap(provider, ValidModel);

        var first = bootstrap.EntityModel;
        bootstrap.EntityModel.Should().BeSameAs(first);
        bootstrap.ProviderName.Should().Be(Sqlite);
        bootstrap.ProviderName.Should().Be(Sqlite);
        bootstrap.ValidatedModel.Should().BeSameAs(first);
        bootstrap.ValidatedModel.Should().BeSameAs(first);

        factory.Created.Should().Be(1);
    }

    [Fact]
    public void Reads_the_model_from_a_scoped_context_without_a_factory()
    {
        var created = 0;
        using var provider = new ServiceCollection()
            .AddScoped(_ =>
            {
                created++;
                return NewContext();
            })
            .BuildServiceProvider();
        var bootstrap = Bootstrap(provider, ValidModel);

        bootstrap.ValidatedModel.FindEntityType(typeof(Product)).Should().NotBeNull();
        bootstrap.ProviderName.Should().Be(Sqlite);
        bootstrap.EntityModel.Should().BeSameAs(bootstrap.ValidatedModel);

        created.Should().Be(1);
    }

    [Fact]
    public void Reads_the_model_from_a_scope_that_holds_an_async_only_disposable()
    {
        // A synchronous dispose of the scope would throw for a service that is only asynchronously disposable.
        var resource = new AsyncOnlyResource();
        using var provider = new ServiceCollection()
            .AddScoped(_ => resource)
            .AddScoped(sp =>
            {
                sp.GetRequiredService<AsyncOnlyResource>();
                return NewContext();
            })
            .BuildServiceProvider();
        var bootstrap = Bootstrap(provider, ValidModel);

        var read = () => bootstrap.ValidatedModel;

        read.Should().NotThrow();
        resource.Disposed.Should().BeTrue();
    }

    [Fact]
    public void Validation_failure_is_cached()
    {
        using var provider = ScopedProvider();
        var bootstrap = Bootstrap(provider, InvalidModel());

        var read = () => bootstrap.ValidatedModel;

        var first = read.Should().Throw<ApiModelValidationException>()
            .WithMessage("*Category.Wares is not a navigation in the model.*").Which;
        read.Should().Throw<ApiModelValidationException>().Which.Should().BeSameAs(first);
    }

    [Fact]
    public void Validation_logs_once()
    {
        var model = new ApiModelBuilder()
            .Entity<Category>("Categories", _ => { })
            .UnusedReferencedHook("Hooks.SupplierFilter", "Hooks", "ShopContext")
            .Build();
        using var logs = new RecordingLoggerProvider();
        using var loggers = LoggerFactory.Create(b => b.AddProvider(logs));
        using var provider = ScopedProvider();

        // Two bootstraps share the hook table, as two hosts of one application would.
        _ = new ContextBootstrap<ShopContext>(provider.GetRequiredService<IServiceScopeFactory>(), model, loggers).ValidatedModel;
        _ = new ContextBootstrap<ShopContext>(provider.GetRequiredService<IServiceScopeFactory>(), model, loggers).ValidatedModel;

        var entry = logs.Entries.Should().ContainSingle(e => e.EventId.Id == ReferencedHookUnusedEventId).Subject;
        entry.Category.Should().Be("LittleMonkeyGene");
    }

    [Fact]
    public void EntityModel_does_not_validate()
    {
        using var provider = ScopedProvider();
        var bootstrap = Bootstrap(provider, InvalidModel());

        var read = () => bootstrap.EntityModel;

        read.Should().NotThrow().Subject.FindEntityType(typeof(Category)).Should().NotBeNull();
    }

    [Fact]
    public void TryAdd_registers_one_singleton()
    {
        var services = new ServiceCollection()
            .AddScoped(_ => NewContext())
            .AddTestModel<ShopContext>(ValidModel);
        ContextBootstrap<ShopContext>.TryAdd(services);
        ContextBootstrap<ShopContext>.TryAdd(services);
        using var provider = services.BuildServiceProvider();

        services.Should().ContainSingle(d => d.ServiceType == typeof(ContextBootstrap<ShopContext>));
        provider.GetRequiredService<ContextBootstrap<ShopContext>>()
            .Should().BeSameAs(provider.GetRequiredService<ContextBootstrap<ShopContext>>());
    }

    // Model only: no query reaches the database, so the provider name does not depend on the test provider.
    private static ShopContext NewContext()
        => new(new DbContextOptionsBuilder<ShopContext>().UseSqlite("DataSource=:memory:").Options);

    private static ServiceProvider ScopedProvider()
        => new ServiceCollection().AddScoped(_ => NewContext()).BuildServiceProvider();

    private static ContextBootstrap<ShopContext> Bootstrap(ServiceProvider provider, ApiModel model)
        => new(provider.GetRequiredService<IServiceScopeFactory>(), model, loggers: null);

    // Registers a navigation the model of the context lacks.
    private static ApiModel InvalidModel()
        => new ApiModelBuilder()
            .Entity<Category>("Categories", _ => { })
            .Entity<Product>("Products", _ => { })
            .Collection<Category, Product>("Wares", c => c.Products)
            .Build();

    private sealed class AsyncOnlyResource : IAsyncDisposable
    {
        public bool Disposed { get; private set; }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class CountingFactory : IDbContextFactory<ShopContext>
    {
        public int Created { get; private set; }

        public ShopContext CreateDbContext()
        {
            Created++;
            return NewContext();
        }
    }
}
