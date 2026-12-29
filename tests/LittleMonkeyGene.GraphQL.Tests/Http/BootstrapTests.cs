using LittleMonkeyGene.Samples.Shop;
using LittleMonkeyGene.Testing;
using LittleMonkeyGene.Testing.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene.GraphQL.Tests.Http;

/// <summary>
/// Checks that a host serving one context through both adapters starts it once: one context reads the model, the hook
/// table is checked once, and its warnings are logged once.
/// </summary>
public sealed class BootstrapTests
{
    [Fact]
    public async Task Host_with_both_adapters_creates_one_startup_context()
    {
        var counter = new Counter();

        await using var shop = await ShopFactory.StartAsync(services: s =>
        {
            s.AddSingleton(counter);
            s.AddScoped<IDbContextFactory<ShopContext>>(sp => new CountingFactory(
                sp.GetRequiredService<DbContextOptions<ShopContext>>(),
                sp.GetRequiredService<Counter>()));
        });

        counter.Created.Should().Be(1, "OData and GraphQL build from the context's one bootstrap");
    }

    [Fact]
    public async Task Host_with_both_adapters_fails_with_the_validation_exception()
    {
        var invalid = ApiModelBuilder.For<ShopContext>()
            .Entity<Category>("Categories", _ => { })
            .Entity<Product>("Products", _ => { })
            .Collection<Category, Product>("Wares", c => c.Products)
            .Build();

        var start = () => ShopFactory.StartAsync(services: s =>
        {
            s.RemoveAll<ContextModel<ShopContext>>();
            s.AddTestModel<ShopContext>(invalid);
        });

        (await start.Should().ThrowAsync<ApiModelValidationException>())
            .WithMessage("*Category.Wares is not a navigation in the model.*");
    }

    [Fact]
    public async Task Host_with_both_adapters_logs_the_validator_warnings_once()
    {
        var logs = new LogCollector();

        await using var shop = await ShopFactory.StartAsync(services: s => s.AddSingleton<ILoggerProvider>(logs));

        var core = logs.Entries.Where(e => e.Category == "LittleMonkeyGene").Select(e => e.Message).ToList();
        core.Should().ContainSingle(m => m
            == "Operation CheapProducts of ShopContext has no IAuthorize<CheapProducts>; it is allowed to every caller the bound type allows.");
        core.Should().ContainSingle(m => m
            == "Operation CategorySummary bound to Categories of ShopContext has no IAuthorize<CategorySummary>; it is allowed to every caller the bound type allows.");
    }

    /// <summary>
    /// Counts the contexts the factories of one host create.
    /// </summary>
    private sealed class Counter
    {
        private int _created;

        /// <summary>Gets how many contexts were created.</summary>
        public int Created => Volatile.Read(ref _created);

        /// <summary>Counts one more context.</summary>
        public void Add() => Interlocked.Increment(ref _created);
    }

    /// <summary>
    /// Creates the sample's contexts on the host's options and counts them.
    /// </summary>
    private sealed class CountingFactory(DbContextOptions<ShopContext> options, Counter counter) : IDbContextFactory<ShopContext>
    {
        public ShopContext CreateDbContext()
        {
            counter.Add();
            return new ShopContext(options);
        }
    }
}
