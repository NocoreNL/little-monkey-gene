using System.Security.Claims;
using LittleMonkeyGene.Samples.Shop;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene.Core.Tests.Operations;

/// <summary>
/// The sample's operations, which the OData and GraphQL adapters are tested against, called through the typed methods
/// the sample's generator writes, on SQLite with <see cref="ShopSeed"/>.
/// </summary>
public sealed class SampleOperationTests : IDisposable
{
    private const int Tools = 1;
    private const int Hammer = 1;
    private const int Saw = 2;
    private const int Drill = 3;
    private const int Rake = 50;

    private static readonly ClaimsPrincipal Alice = new(new ClaimsIdentity([new Claim(ClaimTypes.Name, "alice")], "test"));

    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly RecordingLoggerProvider _logs = new();
    private readonly ServiceProvider _services;

    public SampleOperationTests()
    {
        _connection.Open();
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.AddProvider(_logs));
        services.AddDbContext<ShopContext>(o => o.UseSqlite(_connection));
        services.AddScoped<CurrentTenant>();
        services.AddShopContextApi();
        _services = services.BuildServiceProvider(validateScopes: true);
        using var scope = _services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ShopContext>();
        context.Database.EnsureCreated();
        ShopSeed.Add(context, bulkProducts: 0);
        context.SaveChanges();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _services.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public async Task Discontinue_through_the_action_is_allowed_and_PATCH_is_refused()
    {
        await using (var scope = _services.CreateAsyncScope())
        {
            var patch = await Caller(scope).UpdateAsync<Product>(Hammer, c => c.Set(p => p.Discontinued, true), cancellationToken: Ct);

            patch.IsSuccess.Should().BeFalse();
            patch.Problem!.Kind.Should().Be(ProblemKind.Forbidden);
            patch.Problem.Message.Should().Be("A product is discontinued through the Discontinue action only.");
        }

        (await Stored(Hammer)).Discontinued.Should().BeFalse();

        await using (var scope = _services.CreateAsyncScope())
        {
            var result = await Caller(scope).DiscontinueProductAsync(Hammer, new DiscontinueArgs("old"), Ct);

            result.IsSuccess.Should().BeTrue();
            result.Value!.Id.Should().Be(Hammer);
            result.Value.Discontinued.Should().BeTrue();
        }

        (await Stored(Hammer)).Discontinued.Should().BeTrue();
    }

    [Fact]
    public async Task Discontinue_needs_a_signed_in_caller_and_a_reason()
    {
        await using var scope = _services.CreateAsyncScope();
        var api = scope.ServiceProvider.GetRequiredService<IApi<ShopContext>>();

        var anonymous = await api.For(new ClaimsPrincipal(new ClaimsIdentity())).For(new Tenant(1))
            .DiscontinueProductAsync(Hammer, new DiscontinueArgs("old"), Ct);
        var blank = await Caller(scope).DiscontinueProductAsync(Hammer, new DiscontinueArgs(" "), Ct);

        anonymous.Problem!.Kind.Should().Be(ProblemKind.Forbidden);
        anonymous.Problem.Message.Should().Be("Sign in to discontinue products.");
        blank.Problem!.Kind.Should().Be(ProblemKind.Invalid);
        blank.Problem.Message.Should().Be("Give a reason to discontinue the product.");
        (await Stored(Hammer)).Discontinued.Should().BeFalse();
    }

    [Fact]
    public async Task ArchiveDiscontinued_deletes_only_visible_discontinued_products()
    {
        // Besides tenant 1's saw: tenant 2's drill and tenant 1's retired rake, both hidden from tenant 1.
        await using (var scope = _services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<ShopContext>();
            await context.Products.Where(p => p.Id == Drill || p.Id == Rake)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.Discontinued, true), Ct);
        }

        int archived;
        await using (var scope = _services.CreateAsyncScope())
        {
            var result = await Caller(scope).ArchiveDiscontinuedProductsAsync(cancellationToken: Ct);
            result.IsSuccess.Should().BeTrue();
            archived = result.Value;
        }

        archived.Should().Be(1);
        await using (var scope = _services.CreateAsyncScope())
        {
            var ids = await scope.ServiceProvider.GetRequiredService<ShopContext>().Products
                .Select(p => p.Id).OrderBy(id => id).ToListAsync(Ct);
            ids.Should().Equal(Hammer, Drill, 4, Rake);
        }
    }

    [Fact]
    public async Task Functions_answer_from_what_the_caller_sees()
    {
        await using var scope = _services.CreateAsyncScope();
        var caller = Caller(scope);

        var cheap = await caller.CheapProducts(new CheapProductsArgs(15)).ToListAsync(Ct);
        var count = await caller.PriceCountAsync(new PriceCountArgs(15), Ct);
        var summary = await caller.CategorySummaryCategoryAsync(Tools, Ct);

        cheap.Value.Select(p => p.Name).Should().Equal("Hammer");
        count.Value.Should().Be(1);
        summary.Value.Should().Be(new CategoryStats(Products: 2, AveragePrice: 15));
    }

    [Fact]
    public async Task A_failed_read_inside_a_function_answers_its_problem()
    {
        await using var scope = _services.CreateAsyncScope();
        var anonymous = scope.ServiceProvider.GetRequiredService<IApi<ShopContext>>()
            .For(new ClaimsPrincipal(new ClaimsIdentity())).For(new Tenant(1));

        var summary = await anonymous.CategorySummaryCategoryAsync(Tools, Ct);

        summary.IsSuccess.Should().BeFalse();
        summary.Problem!.Kind.Should().Be(ProblemKind.Forbidden);
        summary.Problem.Message.Should().Be("Sign in to work with products.");
    }

    [Fact]
    public async Task ArchiveDiscontinued_needs_a_signed_in_caller()
    {
        await using (var scope = _services.CreateAsyncScope())
        {
            var result = await scope.ServiceProvider.GetRequiredService<IApi<ShopContext>>()
                .For(new ClaimsPrincipal(new ClaimsIdentity())).For(new Tenant(1))
                .ArchiveDiscontinuedProductsAsync(cancellationToken: Ct);

            result.Problem!.Kind.Should().Be(ProblemKind.Forbidden);
            result.Problem.Message.Should().Be("Sign in to archive products.");
        }

        (await Stored(Saw)).Discontinued.Should().BeTrue();
    }

    [Fact]
    public async Task RestockAll_restocks_the_visible_products_and_logs_after_the_commit()
    {
        await using (var scope = _services.CreateAsyncScope())
        {
            var result = await Caller(scope).RestockAllAsync(new RestockArgs(5), Ct);
            result.IsSuccess.Should().BeTrue();
        }

        await using (var scope = _services.CreateAsyncScope())
        {
            var levels = await scope.ServiceProvider.GetRequiredService<ShopContext>().StockLevels
                .OrderBy(s => s.ProductId).ThenBy(s => s.Warehouse)
                .Select(s => $"{s.ProductId} {s.Warehouse} {s.Quantity}")
                .ToListAsync(Ct);
            levels.Should().Equal("1 North 10", "1 South 5", "2 North 8", "3 North 2", "4 South 8", "50 South 4");
        }

        _logs.Entries.Should().ContainSingle(e => e.Message == "Restocked 3 stock levels by 5.");
    }

    [Fact]
    public async Task Operation_without_authorizer_is_logged_once_at_startup()
    {
        var logger = _logs.CreateLogger("Startup");
        await using var scope = _services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<ShopContext>();

        ApiModelValidator.Validate(ShopContextApi.BuildModel(), context.Model, logger);

        var warnings = _logs.Entries.Where(e => e.EventId.Id == 3).ToList();
        warnings.Should().OnlyContain(e => e.Level == LogLevel.Warning);
        warnings.Should().ContainSingle(e => e.Message
            == "Operation CheapProducts has no IAuthorize<CheapProducts>; it is allowed to every caller the bound type allows.");
        warnings.Should().ContainSingle(e => e.Message
            == "Operation CategorySummary bound to Categories has no IAuthorize<CategorySummary>; it is allowed to every caller the bound type allows.");
        warnings.Should().NotContain(e => e.Message.StartsWith("Operation Discontinue ", StringComparison.Ordinal));
        warnings.Select(e => e.Message.Split(' ')[1])
            .Should().Equal("CategorySummary", "CheapProducts", "PriceCount", "RestockAll");
    }

    [Fact]
    public async Task Operation_without_authorizer_is_logged_once_with_both_adapters()
    {
        var logger = _logs.CreateLogger("Startup");
        await using var scope = _services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<ShopContext>();
        var model = ShopContextApi.BuildModel();

        ApiModelValidator.Validate(model, context.Model, null);
        ApiModelValidator.Validate(model, context.Model, logger);
        ApiModelValidator.Validate(model, context.Model, logger);

        _logs.Entries.Where(e => e.EventId.Id == 3).Select(e => e.Message.Split(' ')[1])
            .Should().Equal("CategorySummary", "CheapProducts", "PriceCount", "RestockAll");
    }

    private ApiCaller<ShopContext> Caller(AsyncServiceScope scope)
        => scope.ServiceProvider.GetRequiredService<IApi<ShopContext>>().For(Alice).For(new Tenant(1));

    private async Task<Product> Stored(int id)
    {
        await using var scope = _services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ShopContext>().Products.AsNoTracking().SingleAsync(p => p.Id == id, Ct);
    }

    private sealed class RecordingLoggerProvider : ILoggerProvider
    {
        private readonly List<(EventId EventId, LogLevel Level, string Message)> _entries = [];

        public IReadOnlyList<(EventId EventId, LogLevel Level, string Message)> Entries
        {
            get
            {
                lock (_entries)
                {
                    return [.. _entries];
                }
            }
        }

        public ILogger CreateLogger(string categoryName) => new Logger(this);

        public void Dispose()
        {
        }

        private sealed class Logger(RecordingLoggerProvider owner) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull
                => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                lock (owner._entries)
                {
                    owner._entries.Add((eventId, logLevel, formatter(state, exception)));
                }
            }
        }
    }
}
