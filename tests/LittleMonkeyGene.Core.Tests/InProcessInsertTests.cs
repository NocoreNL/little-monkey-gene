using System.Security.Claims;
using LittleMonkeyGene.Core.Tests.Sales;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene.Core.Tests;

public sealed class InProcessInsertTests : IDisposable
{
    private static readonly ClaimsPrincipal User = new(new ClaimsIdentity([new Claim("sub", "user")], "test"));

    private readonly ServiceProvider _provider;

    public InProcessInsertTests()
    {
        var services = new ServiceCollection();
        services.AddDbContext<SalesContext>(o => o.UseSqlite(Db.ConnectionString));
        services.AddScoped<CurrentTenant>();
        services.AddScoped<TenantFilter>();
        services.AddScoped<TenantContext>();
        services.AddScoped<PositiveQuantity>();
        services.AddSingleton(SalesModel.Build(
            extra: b => b.CallerContext<Tenant, TenantContext>(),
            orderLine: l => l.Validate<PositiveQuantity>()));
        services.AddInProcessApi<SalesContext>();
        _provider = services.BuildServiceProvider();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private SalesDb Db { get; } = SalesDb.CreateSeeded();

    [Fact]
    public async Task Insert_runs_the_pipeline()
    {
        var result = await Caller(1).InsertAsync(new OrderLine { OrderId = 1, ProductName = "Nail", Quantity = 3, TenantId = 1 }, Ct);

        result.IsSuccess.Should().BeTrue();
        result.Value.Id.Should().BeGreaterThan(0);
        var lines = await Caller(1).Query<OrderLine>().ToListAsync(Ct);
        lines.Value.Select(l => l.ProductName).Should().Contain("Nail");
    }

    [Fact]
    public async Task Item_with_related_entity_is_rejected_and_nothing_is_written()
    {
        var customer = (await Caller(1).Query<Customer>().Where(c => c.Name == "Ann").FirstOrDefaultAsync(Ct)).Value!;

        var result = await Caller(1).InsertAsync(new Order { Customer = customer, Status = OrderStatus.Open }, Ct);

        result.Problem!.Kind.Should().Be(ProblemKind.Invalid);
        result.Problem.Message.Should().Be(
            "An item for 'Orders' must not carry related entities; set the foreign key instead (navigation 'Customer').");
        (await Caller(1).Query<Customer>().CountAsync(Ct)).Value.Should().Be(2);
        (await Caller(1).Query<Order>().CountAsync(Ct)).Value.Should().Be(4);
    }

    [Fact]
    public async Task Item_with_related_collection_is_rejected()
    {
        var result = await Caller(1).InsertAsync(
            new Order { CustomerId = 1, Lines = [new OrderLine { ProductName = "Nail", Quantity = 1, TenantId = 1 }] },
            Ct);

        result.Problem!.Kind.Should().Be(ProblemKind.Invalid);
        result.Problem.Message.Should().EndWith("(navigation 'Lines').");
        (await Caller(1).Query<OrderLine>().CountAsync(Ct)).Value.Should().Be(2);
    }

    [Fact]
    public async Task Empty_collection_is_allowed()
    {
        var result = await Caller(1).InsertAsync(new Order { CustomerId = 1, Lines = [] }, Ct);

        result.IsSuccess.Should().BeTrue();
        (await Caller(1).Query<Order>().CountAsync(Ct)).Value.Should().Be(5);
    }

    [Fact]
    public async Task Owned_values_are_part_of_the_item()
    {
        var result = await Caller(1).InsertAsync(
            new Customer
            {
                Name = "Dan",
                TenantId = 1,
                Contact = new ContactInfo { Phone = "555", Pager = new PagerInfo { Number = "9" } },
                Tags = [new CustomerTag { Label = "vip" }],
            },
            Ct);

        result.IsSuccess.Should().BeTrue();
        await using var context = Db.NewContext();
        var stored = await context.Customers.Include(c => c.Tags).SingleAsync(c => c.Name == "Dan", Ct);
        stored.Contact!.Phone.Should().Be("555");
        stored.Contact.Pager!.Number.Should().Be("9");
        stored.Tags.Select(t => t.Label).Should().Equal("vip");
    }

    [Fact]
    public async Task Owned_value_carrying_an_entity_is_rejected_and_nothing_is_written()
    {
        var result = await Caller(1).InsertAsync(
            new Customer { Name = "Dan", TenantId = 1, Contact = new ContactInfo { Phone = "555", Mailing = new Address { City = "Utrecht", TenantId = 1 } } },
            Ct);

        result.Problem!.Kind.Should().Be(ProblemKind.Invalid);
        result.Problem.Message.Should().Be(
            "An item for 'Customers' must not carry related entities; set the foreign key instead (navigation 'Contact.Mailing').");
        await ShouldBeUnchanged();
    }

    [Fact]
    public async Task Owned_collection_element_carrying_an_entity_is_rejected()
    {
        var result = await Caller(1).InsertAsync(
            new Customer { Name = "Dan", TenantId = 1, Tags = [new CustomerTag { Label = "vip", Origin = new Address { City = "Utrecht", TenantId = 1 } }] },
            Ct);

        result.Problem!.Kind.Should().Be(ProblemKind.Invalid);
        result.Problem.Message.Should().EndWith("(navigation 'Tags.Origin').");
        await ShouldBeUnchanged();
    }

    [Fact]
    public async Task Owned_value_carrying_an_entity_is_rejected_by_the_insert()
    {
        await using var provider = new ServiceCollection().AddScoped<CurrentTenant>().AddScoped<TenantFilter>().BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await using var context = Db.NewContext();
        var operation = new OperationScope(scope.ServiceProvider, context, User);
        var item = new Customer { Name = "Dan", TenantId = 1, Contact = new ContactInfo { Phone = "555", Mailing = new Address { City = "Utrecht", TenantId = 1 } } };

        var result = await SalesModel.Build().FindEntity(typeof(Customer))!.InsertAsync(item, operation, null, Ct);

        result.Problem!.Kind.Should().Be(ProblemKind.Invalid);
        result.Problem.Message.Should().EndWith("(navigation 'Contact.Mailing').");
        context.ChangeTracker.Entries().Should().BeEmpty();
        await ShouldBeUnchanged();
    }

    [Fact]
    public async Task Missing_required_value_throws_on_insert()
    {
        var call = () => Api().For(User).InsertAsync(new OrderLine { OrderId = 1, ProductName = "Nail", Quantity = 3, TenantId = 1 }, Ct);

        await call.Should().ThrowAsync<InvalidOperationException>().WithMessage("*TenantContext*");
        (await Caller(1).Query<OrderLine>().CountAsync(Ct)).Value.Should().Be(2);
    }

    [Fact]
    public async Task Rejected_insert_is_a_problem()
    {
        var result = await Caller(1).InsertAsync(new OrderLine { OrderId = 1, ProductName = "Nail", Quantity = 0, TenantId = 1 }, Ct);

        result.IsSuccess.Should().BeFalse();
        result.Problem!.Kind.Should().Be(ProblemKind.Invalid);
        (await Caller(1).Query<OrderLine>().CountAsync(Ct)).Value.Should().Be(2);
    }

    [Fact]
    public async Task Unregistered_entity_type_is_not_found()
    {
        var result = await Caller(1).InsertAsync(new CustomerNote { Text = "x" }, Ct);

        result.Problem!.Kind.Should().Be(ProblemKind.NotFound);
    }

    [Fact]
    public async Task Item_of_a_separately_registered_derived_type_is_refused_as_its_base()
    {
        // PriorityOrder has an entity registration, and so hooks, of its own; inserting it as an Order would skip them.
        var model = SalesModel.Build(extra: b => b.Entity<PriorityOrder>("PriorityOrders", _ => { }));
        var runner = new OperationRunner<SalesContext>(_provider.GetRequiredService<IServiceScopeFactory>(), model, null);
        var caller = new ApiCaller<SalesContext>(runner, User, [(typeof(Tenant), new Tenant(1))]);

        var insert = () => caller.InsertAsync<Order>(new PriorityOrder { CustomerId = 1 }, Ct);

        await insert.Should().ThrowAsync<ArgumentException>().WithParameterName("item").WithMessage("*PriorityOrder*Order*");
        (await Caller(1).Query<Order>().CountAsync(Ct)).Value.Should().Be(4);
    }

    [Fact]
    public async Task Request_scope_caller_refuses_an_item_of_a_separately_registered_derived_type()
    {
        var model = SalesModel.Build(extra: b => b.Entity<PriorityOrder>("PriorityOrders", _ => { }));
        await using var scope = _provider.CreateAsyncScope();
        var caller = RequestCallers.Create<SalesContext>(scope.ServiceProvider, model, User, [(typeof(Tenant), new Tenant(1))], null);

        var insert = () => caller.InsertAsync<Order>(new PriorityOrder { CustomerId = 1 }, Ct);

        await insert.Should().ThrowAsync<ArgumentException>().WithParameterName("item");
    }

    [Fact]
    public async Task After_commit_hook_that_throws_is_logged_in_the_core_category()
    {
        var logs = new RecordingLoggerProvider();
        var services = new ServiceCollection();
        services.AddLogging(b => b.AddProvider(logs));
        services.AddDbContext<SalesContext>(o => o.UseSqlite(Db.ConnectionString));
        services.AddScoped<CurrentTenant>();
        services.AddScoped<TenantFilter>();
        services.AddScoped<TenantContext>();
        services.AddScoped<ThrowingAfterCommit>();
        services.AddSingleton(SalesModel.Build(
            extra: b => b.CallerContext<Tenant, TenantContext>(),
            orderLine: l => l.AfterInsertCommitted<ThrowingAfterCommit>()));
        services.AddInProcessApi<SalesContext>();
        await using var provider = services.BuildServiceProvider();

        var result = await provider.GetRequiredService<IApi<SalesContext>>().For(User).With(new Tenant(1))
            .InsertAsync(new OrderLine { OrderId = 1, ProductName = "Nail", Quantity = 3, TenantId = 1 }, Ct);

        result.IsSuccess.Should().BeTrue();
        var error = logs.Entries.Where(e => e.Level == LogLevel.Error).Should().ContainSingle().Which;
        error.Category.Should().Be("LittleMonkeyGene");
        error.Message.Should().Contain("After-commit hook ThrowingAfterCommit failed");
    }

    public void Dispose()
    {
        _provider.Dispose();
        Db.Dispose();
    }

    private async Task ShouldBeUnchanged()
    {
        await using var context = Db.NewContext();
        (await context.Customers.CountAsync(Ct)).Should().Be(3);
        (await context.Addresses.CountAsync(Ct)).Should().Be(3);
    }

    private IApi<SalesContext> Api() => _provider.GetRequiredService<IApi<SalesContext>>();

    private ApiCaller<SalesContext> Caller(int tenant) => Api().For(User).With(new Tenant(tenant));

    /// <summary>
    /// Fails after every committed insert of an order line, standing in for a side effect that fails.
    /// </summary>
    private sealed class ThrowingAfterCommit : IAfterInsertCommitted<OrderLine>
    {
        public ValueTask AfterInsertCommitted(OrderLine item, WriteContext<OrderLine> context)
            => throw new InvalidOperationException("The side effect failed.");
    }

    /// <summary>
    /// Keeps what every logger it creates was given, with the logger's category.
    /// </summary>
    private sealed class RecordingLoggerProvider : ILoggerProvider
    {
        private readonly List<(string Category, LogLevel Level, string Message)> _entries = [];

        public IReadOnlyList<(string Category, LogLevel Level, string Message)> Entries
        {
            get
            {
                lock (_entries)
                {
                    return [.. _entries];
                }
            }
        }

        public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

        public void Dispose()
        {
        }

        private sealed class Logger(RecordingLoggerProvider owner, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull
                => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                lock (owner._entries)
                {
                    owner._entries.Add((category, logLevel, formatter(state, exception)));
                }
            }
        }
    }
}
