using System.Security.Claims;
using LittleMonkeyGene.Samples.Shop;
using LittleMonkeyGene.Samples.Tenancy;
using LittleMonkeyGene.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.Core.Tests;

/// <summary>
/// The sample's <see cref="SupplierSource"/>, registered by the sample's generator, through the in-process API on the
/// provider the test run selects: reads start from the <c>SupplierList</c> view with the filters on top, and writes
/// go through the table.
/// </summary>
public sealed class SampleQuerySourceTests : IAsyncLifetime
{
    private static readonly ClaimsPrincipal Alice = new(new ClaimsIdentity([new Claim(ClaimTypes.Name, "alice")], "test"));

    private readonly List<string> _commands = [];
    private TestDatabase _db = null!;
    private ServiceProvider _services = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _db = await TestDatabase.CreateAsync(Ct);
        var services = new ServiceCollection();
        services.AddDbContext<ShopContext>(o => _db.Use(o, sharedConnection: true).LogTo(Record, [RelationalEventId.CommandExecuted]));
        services.AddScoped<CurrentTenant>();
        services.AddShopContextApi();
        _services = services.BuildServiceProvider(validateScopes: true);

        await using var scope = _services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<ShopContext>();
        await ShopDatabase.EnsureCreatedAsync(context, Ct);
        ShopSeed.Add(context, bulkProducts: 0);
        await context.SaveChangesAsync(Ct);
        await _db.ResetKeySequencesAsync(context, Ct);
        lock (_commands)
        {
            _commands.Clear();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await (_services?.DisposeAsync() ?? ValueTask.CompletedTask);
        await (_db?.DisposeAsync() ?? ValueTask.CompletedTask);
    }

    [Fact]
    public async Task An_existing_database_without_the_view_gets_it_on_the_next_start()
    {
        // Creating the view once failed, say: the tables exist and the view does not.
        await using var scope = _services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<ShopContext>();
        await context.Database.ExecuteSqlRawAsync("""DROP VIEW "SupplierList";""", Ct);

        var createdAsync = await ShopDatabase.EnsureCreatedAsync(context, Ct);
        var afterAsync = await SuppliersInViewAsync(context);
        var createdAgain = await ShopDatabase.EnsureCreatedAsync(context, Ct);
        await context.Database.ExecuteSqlRawAsync("""DROP VIEW "SupplierList";""", Ct);
        var createdSync = ShopDatabase.EnsureCreated(context);
        var afterSync = await SuppliersInViewAsync(context);

        createdAsync.Should().BeFalse();
        createdAgain.Should().BeFalse();
        createdSync.Should().BeFalse();
        afterAsync.Should().Be(2);
        afterSync.Should().Be(2);
    }

    [Fact]
    public async Task Instances_starting_at_once_all_create_the_view()
    {
        // Each instance has a connection of its own, as separate processes would; the view is missing at every round, so
        // all of them try to create it together, and none of them may lose.
        await using var scope = _services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<ShopContext>();
        var results = new List<bool>();
        for (var round = 0; round < 5; round++)
        {
            await context.Database.ExecuteSqlRawAsync("""DROP VIEW "SupplierList";""", Ct);
            results.AddRange(await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Run(() => StartAsync(i % 2 == 0)))));
        }

        results.Should().HaveCount(40).And.AllSatisfy(created => created.Should().BeFalse());
        (await SuppliersInViewAsync(context)).Should().Be(2);

        async Task<bool> StartAsync(bool sync)
        {
            var options = _db.Use(new DbContextOptionsBuilder<ShopContext>()).Options;
            await using var instance = new ShopContext(options);
            return sync ? ShopDatabase.EnsureCreated(instance) : await ShopDatabase.EnsureCreatedAsync(instance, Ct);
        }
    }

    [Fact]
    public async Task Query_starts_from_the_source()
    {
        await using var scope = _services.CreateAsyncScope();
        var tenantOne = scope.ServiceProvider.GetRequiredService<IApi<ShopContext>>().For(Alice).For(new Tenant(1));
        await using var otherScope = _services.CreateAsyncScope();
        var tenantTwo = otherScope.ServiceProvider.GetRequiredService<IApi<ShopContext>>().For(Alice).For(new Tenant(2));

        var list = await tenantOne.Query<Supplier>().OrderBy(s => s.Code).ToListAsync(Ct);
        var count = await tenantOne.Query<Supplier>().CountAsync(Ct);
        var lookup = await tenantOne.Query<Supplier>().Where(s => s.Code == "O'Brien").ToListAsync(Ct);
        var otherTenant = await tenantTwo.Query<Supplier>().CountAsync(Ct);
        var reads = Commands();

        // The view holds every row of every tenant; the tenant filter applies on top of it.
        list.Value.Select(s => s.Name).Should().Equal("Slash Supplies", "O'Brien and Sons");
        count.Value.Should().Be(2);
        lookup.Value.Select(s => s.Name).Should().Equal("O'Brien and Sons");
        otherTenant.Value.Should().Be(0);
        reads.Should().HaveCount(4).And.OnlyContain(c => c.Contains("\"SupplierList\"", StringComparison.Ordinal))
            .And.NotContain(c => c.Contains("Suppliers", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Delete_goes_through_the_table_and_the_archived_filter_applies_over_the_source()
    {
        await using (var scope = _services.CreateAsyncScope())
        {
            var deleted = await Caller(scope).DeleteAsync<Supplier>("A/B", cancellationToken: Ct);

            deleted.IsSuccess.Should().BeTrue();
        }

        var write = Commands();
        await using (var scope = _services.CreateAsyncScope())
        {
            var suppliers = await Caller(scope).Query<Supplier>().ToListAsync(Ct);

            // SupplierArchive keeps the row and archives it; ArchivedSupplierFilter hides it from the view's rows.
            suppliers.Value.Select(s => s.Code).Should().Equal("O'Brien");
        }

        write.Should().Contain(c => c.Contains("Suppliers", StringComparison.Ordinal)).And.NotContain(c => c.Contains("SupplierList", StringComparison.Ordinal));
        await using (var scope = _services.CreateAsyncScope())
        {
            var stored = await scope.ServiceProvider.GetRequiredService<ShopContext>().Suppliers.AsNoTracking().SingleAsync(s => s.Code == "A/B", Ct);
            stored.Archived.Should().BeTrue();
        }
    }

    private static ApiCaller<ShopContext> Caller(AsyncServiceScope scope)
        => scope.ServiceProvider.GetRequiredService<IApi<ShopContext>>().For(Alice).For(new Tenant(1));

    private static Task<int> SuppliersInViewAsync(ShopContext context)
        => context.Database.SqlQueryRaw<int>("""SELECT COUNT(*) AS "Value" FROM "SupplierList" """).SingleAsync(Ct);

    private void Record(string command)
    {
        lock (_commands)
        {
            _commands.Add(command);
        }
    }

    private List<string> Commands()
    {
        lock (_commands)
        {
            var taken = _commands.ToList();
            _commands.Clear();
            return taken;
        }
    }
}
