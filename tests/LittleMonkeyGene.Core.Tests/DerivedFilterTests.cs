using System.Linq.Expressions;
using System.Security.Claims;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.Core.Tests;

/// <summary>
/// A filter on a derived entity type must follow its rows when they surface through a base set or a base-typed navigation.
/// </summary>
public sealed class DerivedFilterTests : IDisposable
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");

    public DerivedFilterTests()
    {
        _connection.Open();
        using var context = NewContext();
        context.Database.EnsureCreated();
        var owner = new Owner();
        owner.Pets.Add(new Dog { Name = "Rex", Dangerous = true });
        owner.Pets.Add(new Dog { Name = "Fido" });
        owner.Pets.Add(new Cat { Name = "Tom" });
        context.Owners.Add(owner);
        context.SaveChanges();
    }

    public void Dispose() => _connection.Dispose();

    [Fact]
    public async Task Derived_filter_applies_through_base_set()
        => (await Names(caller => caller.Query<Animal>())).Should().Equal(["Fido", "Tom"]);

    [Fact]
    public async Task Derived_filter_applies_through_base_typed_navigation()
        => (await Names(caller => caller.Query<Owner>().SelectMany(o => o.Pets))).Should().Equal(["Fido", "Tom"]);

    [Fact]
    public async Task Derived_async_filter_applies_through_base_set()
        => (await Names(caller => caller.Query<Animal>(), async: true)).Should().Equal(["Fido", "Tom"]);

    private async Task<string[]> Names(Func<ApiCaller<ZooContext>, ApiQuery<Animal>> query, bool async = false)
    {
        var model = new ApiModelBuilder()
            .Entity<Owner>("Owners", _ => { })
            .Entity<Animal>("Animals", a => _ = async ? a.DerivedAsyncFilter<Dog, SafeDogsAsync>() : a.DerivedFilter<Dog, SafeDogs>())
            .Collection<Owner, Animal>("Pets", o => o.Pets)
            .Build();
        var services = new ServiceCollection();
        services.AddScoped<SafeDogs>();
        services.AddScoped<SafeDogsAsync>();
        services.AddScoped(_ => NewContext());
        services.AddSingleton(model);
        services.AddInProcessApi<ZooContext>();
        await using var provider = services.BuildServiceProvider();
        var result = await query(provider.GetRequiredService<IApi<ZooContext>>().For(new ClaimsPrincipal()))
            .ToListAsync(TestContext.Current.CancellationToken);
        result.Problem.Should().BeNull();
        return [.. result.Value.Select(a => a.Name).Order()];
    }

    private ZooContext NewContext()
        => new(new DbContextOptionsBuilder<ZooContext>().UseSqlite(_connection).Options);

    private sealed class Owner
    {
        public int Id { get; set; }

        public List<Animal> Pets { get; set; } = [];
    }

    private abstract class Animal
    {
        public int Id { get; set; }

        public string Name { get; set; } = string.Empty;
    }

    private sealed class Dog : Animal
    {
        public bool Dangerous { get; set; }
    }

    private sealed class Cat : Animal;

    private sealed class ZooContext(DbContextOptions<ZooContext> options) : DbContext(options)
    {
        public DbSet<Owner> Owners => Set<Owner>();

        public DbSet<Animal> Animals => Set<Animal>();

        public DbSet<Dog> Dogs => Set<Dog>();

        public DbSet<Cat> Cats => Set<Cat>();
    }

    private sealed class SafeDogs : IFilter<Dog>
    {
        public Expression<Func<Dog, bool>> Filter(ReadContext context) => d => !d.Dangerous;
    }

    private sealed class SafeDogsAsync : IAsyncFilter<Dog>
    {
        public async ValueTask<Expression<Func<Dog, bool>>> FilterAsync(ReadContext context)
        {
            await Task.Yield();
            return d => !d.Dangerous;
        }
    }
}
