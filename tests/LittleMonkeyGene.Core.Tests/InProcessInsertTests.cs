using System.Security.Claims;
using LittleMonkeyGene.Core.Tests.Sales;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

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

    public void Dispose()
    {
        _provider.Dispose();
        Db.Dispose();
    }

    private IApi<SalesContext> Api() => _provider.GetRequiredService<IApi<SalesContext>>();

    private ApiCaller<SalesContext> Caller(int tenant) => Api().For(User).With(new Tenant(tenant));
}
