using System.Security.Claims;
using LittleMonkeyGene.Core.Tests.Sales;
using LittleMonkeyGene.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.Core.Tests;

/// <summary>
/// Owned types in caller lambdas: an owned reference is part of its owner, with the owner's place and guard.
/// </summary>
public sealed class GuardOwnedTests : IDisposable
{
    private static readonly ClaimsPrincipal User = new(new ClaimsIdentity([new Claim("sub", "user")], "test"));

    private readonly ServiceProvider _provider;

    public GuardOwnedTests()
    {
        var services = new ServiceCollection();
        services.AddDbContext<SalesContext>(o => Db.Database.Use(o));
        services.AddScoped<CurrentTenant>();
        services.AddScoped<TenantFilter>();
        services.AddScoped<TenantContext>();
        services.AddTestModel<SalesContext>(SalesModel.Build(extra: b => b.CallerContext<Tenant, TenantContext>()));
        services.AddInProcessApi<SalesContext>();
        _provider = services.BuildServiceProvider();

        // Ann (tenant 1) 111 with pager 9, Bob (tenant 2) 222, Cid (tenant 1) 333.
        using var context = Db.NewContext();
        foreach (var customer in context.Customers.ToList())
        {
            customer.Contact = new ContactInfo
            {
                Phone = customer.Name switch { "Ann" => "111", "Bob" => "222", _ => "333" },
                Pager = customer.Name == "Ann" ? new PagerInfo { Number = "9" } : null,
            };
        }

        context.SaveChanges();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private SalesDb Db { get; } = SalesDb.CreateSeeded();

    [Fact]
    public async Task Owned_member_in_a_root_where()
        => (await CustomerNames(q => q.Where(c => c.Contact!.Phone == "333"))).Should().Equal("Cid");

    [Fact]
    public async Task Nested_owned_member_in_a_root_where()
        => (await CustomerNames(q => q.Where(c => c.Contact!.Pager!.Number == "9"))).Should().Equal("Ann");

    [Fact]
    public async Task Owned_member_in_an_ordering()
        => (await CustomerNames(q => q.OrderByDescending(c => c.Contact!.Phone))).Should().Equal("Cid", "Ann");

    [Fact]
    public async Task Owned_member_behind_a_hidden_reference_does_not_match() // unguarded: [2]
        => (await OrderIds(q => q.Where(o => o.Customer!.Contact!.Phone == "222"))).Should().BeEmpty();

    [Fact]
    public async Task Owned_member_behind_a_visible_reference_matches()
        => (await OrderIds(q => q.Where(o => o.Customer!.Contact!.Phone == "333"))).Should().Equal(3);

    [Fact]
    public async Task Null_check_on_an_owned_reference_behind_a_hidden_reference_reads_as_null() // unguarded: != gives [1, 2, 3]
    {
        (await OrderIds(q => q.Where(o => o.Customer!.Contact != null))).Should().Equal(1, 3);
        (await OrderIds(q => q.Where(o => o.Customer!.Contact == null))).Should().Equal(2, 4);
    }

    [Fact]
    public async Task Owned_member_behind_a_hidden_reference_ranks_last()
    {
        var result = await Caller().Query<Order>().OrderByDescending(o => o.Customer!.Contact!.Phone).ToListAsync(Ct);

        // Visible and missing first (Cid 333, Ann 111, order 4 without customer), then the hidden Bob.
        result.Value.Select(o => o.Id).Should().Equal(3, 1, 4, 2);
    }

    [Fact]
    public async Task Owned_collection_is_refused()
    {
        var call = () => Caller().Query<Customer>().Where(c => c.Tags.Any(t => t.Label == "vip")).ToListAsync(Ct);

        await call.Should().ThrowAsync<NotSupportedException>()
            .WithMessage("'c.Tags' is not supported*the owned collection Customer.Tags cannot be used yet*");
    }

    [Fact]
    public async Task Navigation_from_an_owned_type_to_an_entity_is_refused()
    {
        var call = () => Caller().Query<Customer>().Where(c => c.Contact!.Mailing!.City == "Utrecht").ToListAsync(Ct);

        await call.Should().ThrowAsync<NotSupportedException>()
            .WithMessage("'c.Contact.Mailing' is not supported*a navigation from the owned type ContactInfo to an entity cannot be used yet*");
    }

    public void Dispose()
    {
        _provider.Dispose();
        Db.Dispose();
    }

    private ApiCaller<SalesContext> Caller()
        => _provider.GetRequiredService<IApi<SalesContext>>().For(User).With(new Tenant(1));

    private async Task<string[]> CustomerNames(Func<ApiQuery<Customer>, ApiQuery<Customer>> query)
    {
        var result = await query(Caller().Query<Customer>()).ToListAsync(Ct);
        return [.. result.Value.Select(c => c.Name)];
    }

    private async Task<int[]> OrderIds(Func<ApiQuery<Order>, ApiQuery<Order>> query)
    {
        var result = await query(Caller().Query<Order>()).ToListAsync(Ct);
        return [.. result.Value.Select(o => o.Id).Order()];
    }
}
