using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Security.Claims;
using LittleMonkeyGene.Core.Tests.Sales;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using static LittleMonkeyGene.Core.Tests.SalesSelections;

namespace LittleMonkeyGene.Core.Tests;

public sealed class NestedOptionTests : IDisposable
{
    private static readonly ClaimsPrincipal User = new(new ClaimsIdentity([new Claim("sub", "user")], "test"));

    private readonly ConcurrentQueue<string> _sql = new();

    private ServiceProvider? _provider;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private SalesDb Db { get; } = SalesDb.CreateSeeded();

    [Fact]
    public async Task Options_on_a_reference_are_refused()
    {
        var query = Caller().Query<Order>().Project(
            Orders([M((Order o) => o.Id)], new NavigationSelection("Customer", Customers([M((Customer c) => c.Id)])) { Take = 1 }));

        await ((Func<Task>)(() => query.ToListAsync(Ct))).Should().ThrowAsync<NotSupportedException>().WithMessage("*Order.Customer*options*");
    }

    [Fact]
    public async Task Malformed_options_are_refused()
    {
        var lines = Lines([M((OrderLine l) => l.Id)]);
        ((Action)(() => _ = new NavigationSelection("Lines", lines) { Skip = -1 })).Should().Throw<ArgumentOutOfRangeException>();
        ((Action)(() => _ = new NavigationSelection("Lines", lines) { Take = -1 })).Should().Throw<ArgumentOutOfRangeException>();

        Expression<Func<Order, bool>> wrongType = o => o.Id == 1;
        await AnalysisOf(new NavigationSelection("Lines", lines) { Filter = wrongType }).Should().ThrowAsync<ArgumentException>().WithMessage("*Order.Lines*");

        Expression<Func<OrderLine, int>> notBool = l => l.Id;
        await AnalysisOf(new NavigationSelection("Lines", lines) { Filter = notBool }).Should().ThrowAsync<ArgumentException>().WithMessage("*bool*");

        Expression<Func<Order, int>> wrongKey = o => o.Id;
        await AnalysisOf(new NavigationSelection("Lines", lines) { Ordering = [new NavigationOrdering(wrongKey, false)] })
            .Should().ThrowAsync<ArgumentException>().WithMessage("*Order.Lines*");
    }

    [Fact]
    public async Task Nested_filter_reaching_a_denied_type_denies_the_operation()
    {
        Expression<Func<OrderLine, bool>> filter = l => l.Order.Customer!.Name == "Ann";
        var result = await DeniedCustomers(new NavigationSelection("Lines", Lines([M((OrderLine l) => l.Id)])) { Filter = filter });

        result.IsSuccess.Should().BeFalse();
        result.Problem!.Kind.Should().Be(ProblemKind.Forbidden);
    }

    [Fact]
    public async Task Nested_ordering_key_reaching_a_denied_type_denies_the_operation()
    {
        Expression<Func<OrderLine, string?>> key = l => l.Order.Customer!.Name;
        var result = await DeniedCustomers(
            new NavigationSelection("Lines", Lines([M((OrderLine l) => l.Id)])) { Ordering = [new NavigationOrdering(key, false)] });

        result.IsSuccess.Should().BeFalse();
        result.Problem!.Kind.Should().Be(ProblemKind.Forbidden);
    }

    public void Dispose()
    {
        _provider?.Dispose();
        Db.Dispose();
    }

    // orders { id lines { ... } } with Customer reads denied
    private async Task<ApiResult<IReadOnlyList<Order>>> DeniedCustomers(NavigationSelection lines)
        => await Caller(customer: c => c.Authorize<DenyCustomers>()).Query<Order>().Project(Orders([M((Order o) => o.Id)], lines)).ToListAsync(Ct);

    private Func<Task> AnalysisOf(NavigationSelection lines)
    {
        var query = Caller().Query<Order>().Project(Orders([M((Order o) => o.Id)], lines));
        return () => query.ToListAsync(Ct);
    }

    private ApiCaller<SalesContext> Caller(Action<EntityBuilder<Customer>>? customer = null)
    {
        if (_provider is not null)
        {
            return customer is null
                ? _provider.GetRequiredService<IApi<SalesContext>>().For(User).With(new Tenant(1))
                : throw new InvalidOperationException("The provider of this test is already built; configure it in the first call.");
        }

        var services = new ServiceCollection();
        services.AddDbContext<SalesContext>(o => Db.Database.Use(o)
            .LogTo(_sql.Enqueue, [RelationalEventId.CommandExecuted]));
        services.AddScoped<CurrentTenant>();
        services.AddScoped<TenantFilter>();
        services.AddScoped<DenyCustomers>();
        services.AddScoped<TenantContext>();
        services.AddSingleton(SalesModel.Build(customer: customer, extra: b => b.CallerContext<Tenant, TenantContext>()));
        services.AddInProcessApi<SalesContext>();
        _provider = services.BuildServiceProvider();
        return _provider.GetRequiredService<IApi<SalesContext>>().For(User).With(new Tenant(1));
    }
}
