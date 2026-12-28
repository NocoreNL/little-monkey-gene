using System.Security.Claims;
using LittleMonkeyGene.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.Core.Tests;

/// <summary>
/// A read through a base set, or through a navigation typed as the base, returns the rows of the derived types, so it
/// must pass the read authorizers of every derived type that has a registration of its own.
/// </summary>
public sealed class DerivedReadAuthorizationTests : IDisposable
{
    private const bool Refuse = true;

    private const bool Allow = false;

    private static readonly Problem NoDogs = new(ProblemKind.Forbidden, "No Dog.");

    private readonly TestDatabase _database = TestDatabase.Create();
    private readonly AuthorizeLog _log = new();

    public DerivedReadAuthorizationTests()
    {
        using var context = NewContext();
        context.Database.EnsureCreated();
        var owner = new Owner();
        owner.Pets.Add(new Dog { Name = "Rex" });
        owner.Pets.Add(new Cat { Name = "Tom" });
        context.Owners.Add(owner);
        context.SaveChanges();
        _database.ResetKeySequences(context);
    }

    public void Dispose() => _database.Dispose();

    [Fact]
    public async Task Read_of_the_derived_set_is_refused()
        => (await Read(c => c.Query<Dog>().ToListAsync(TestContext.Current.CancellationToken), dogs: Refuse)).Should().Be(NoDogs);

    [Fact]
    public async Task Read_through_the_base_set_runs_the_derived_authorizer()
        => (await Read(c => c.Query<Animal>().ToListAsync(TestContext.Current.CancellationToken), dogs: Refuse)).Should().Be(NoDogs);

    [Fact]
    public async Task Count_through_the_base_set_runs_the_derived_authorizer()
        => (await Read(c => c.Query<Animal>().CountAsync(TestContext.Current.CancellationToken), dogs: Refuse)).Should().Be(NoDogs);

    [Fact]
    public async Task Read_through_a_base_typed_navigation_runs_the_derived_authorizer()
        => (await Read(c => c.Query<Owner>().SelectMany(o => o.Pets).ToListAsync(TestContext.Current.CancellationToken), dogs: Refuse))
            .Should().Be(NoDogs);

    [Fact]
    public async Task Predicate_through_a_base_typed_navigation_runs_the_derived_authorizer()
        => (await Read(c => c.Query<Owner>().Where(o => o.Pets.Any(p => p.Name == "Rex")).ToListAsync(TestContext.Current.CancellationToken), dogs: Refuse))
            .Should().Be(NoDogs);

    [Fact]
    public async Task Read_of_a_sibling_set_is_not_affected()
        => (await Read(c => c.Query<Cat>().ToListAsync(TestContext.Current.CancellationToken), dogs: Refuse)).Should().BeNull();

    [Fact]
    public async Task Read_of_an_unrelated_set_is_not_affected()
        => (await Read(c => c.Query<Owner>().ToListAsync(TestContext.Current.CancellationToken), dogs: Refuse)).Should().BeNull();

    [Fact]
    public async Task Read_through_the_base_set_passes_when_every_authorizer_allows()
    {
        var problem = await Read(c => c.Query<Animal>().ToListAsync(TestContext.Current.CancellationToken), dogs: Allow);

        problem.Should().BeNull();
        _log.Calls.Should().Equal([(typeof(Animal), Operation.Read), (typeof(Dog), Operation.Read), (typeof(Cat), Operation.Read)]);
    }

    [Fact]
    public async Task Each_type_is_authorized_once_when_base_and_derived_are_both_read()
    {
        var problem = await Read(
            c => c.Query<Owner>().Where(o => o.Pets.Any(p => p.Name == "Rex") && o.Favourite!.Name == "Rex").ToListAsync(TestContext.Current.CancellationToken),
            dogs: Allow);

        problem.Should().BeNull();
        _log.Calls.Where(c => c.Type == typeof(Dog)).Should().ContainSingle();
    }

    [Fact]
    public async Task The_base_authorizer_runs_before_the_derived_one()
    {
        var problem = await Read(c => c.Query<Animal>().ToListAsync(TestContext.Current.CancellationToken), dogs: Refuse, animals: Refuse);

        problem.Should().Be(new Problem(ProblemKind.Forbidden, "No Animal."));
        _log.Calls.Should().Equal([(typeof(Animal), Operation.Read)]);
    }

    [Fact]
    public void A_type_is_read_authorized_with_its_registered_derived_types_in_registration_order()
    {
        var model = Model(Allow, Allow);

        model.ReadAuthorized(model.FindEntity<Animal>()!).Select(b => b.EntityType)
            .Should().Equal([typeof(Animal), typeof(Dog), typeof(Cat)]);
        model.ReadAuthorized(model.FindEntity<Dog>()!).Select(b => b.EntityType).Should().Equal([typeof(Dog)]);
        model.ReadAuthorized(model.FindEntity<Owner>()!).Select(b => b.EntityType).Should().Equal([typeof(Owner)]);
    }

    private static ApiModel Model(bool dogs, bool animals)
        => ApiModelBuilder.For<ZooContext>()
            .Entity<Owner>("Owners", _ => { })
            .Entity<Animal>("Animals", a => _ = animals ? a.Authorize<RefuseAnimals>() : a.Authorize<AllowAnimals>())
            .Entity<Dog>("Dogs", d => _ = dogs ? d.Authorize<RefuseDogs>() : d.Authorize<AllowDogs>())
            .Entity<Cat>("Cats", c => c.Authorize<AllowCats>())
            .Collection<Owner, Animal>("Pets", o => o.Pets)
            .Reference<Owner, Dog>("Favourite", o => o.Favourite!)
            .Build();

    private async Task<Problem?> Read<TResult>(Func<ApiCaller<ZooContext>, Task<ApiResult<TResult>>> read, bool dogs, bool animals = Allow)
    {
        var services = new ServiceCollection();
        services.AddSingleton(_log);
        services.AddScoped<RefuseAnimals>().AddScoped<AllowAnimals>().AddScoped<RefuseDogs>().AddScoped<AllowDogs>().AddScoped<AllowCats>();
        services.AddScoped(_ => NewContext());
        services.AddTestModel<ZooContext>(Model(dogs, animals));
        services.AddInProcessApi<ZooContext>();
        await using var provider = services.BuildServiceProvider();
        var result = await read(provider.GetRequiredService<IApi<ZooContext>>().For(new ClaimsPrincipal()));
        return result.Problem;
    }

    private ZooContext NewContext()
        => new(_database.Use(new DbContextOptionsBuilder<ZooContext>(), sharedConnection: true).Options);

    private sealed class AuthorizeLog
    {
        public List<(Type Type, Operation Operation)> Calls { get; } = [];

        public ValueTask<HookResult> Record(AuthorizeContext context, bool refuse)
        {
            Calls.Add((context.EntityType, context.Operation));
            return ValueTask.FromResult(refuse ? HookResult.Reject(ProblemKind.Forbidden, $"No {context.EntityType.Name}.") : HookResult.Continue);
        }
    }

    private sealed class RefuseAnimals(AuthorizeLog log) : IAuthorize<Animal>
    {
        public ValueTask<HookResult> Authorize(AuthorizeContext context) => log.Record(context, refuse: true);
    }

    private sealed class AllowAnimals(AuthorizeLog log) : IAuthorize<Animal>
    {
        public ValueTask<HookResult> Authorize(AuthorizeContext context) => log.Record(context, refuse: false);
    }

    private sealed class RefuseDogs(AuthorizeLog log) : IAuthorize<Dog>
    {
        public ValueTask<HookResult> Authorize(AuthorizeContext context) => log.Record(context, refuse: true);
    }

    private sealed class AllowDogs(AuthorizeLog log) : IAuthorize<Dog>
    {
        public ValueTask<HookResult> Authorize(AuthorizeContext context) => log.Record(context, refuse: false);
    }

    private sealed class AllowCats(AuthorizeLog log) : IAuthorize<Cat>
    {
        public ValueTask<HookResult> Authorize(AuthorizeContext context) => log.Record(context, refuse: false);
    }

    private sealed class Owner
    {
        public int Id { get; set; }

        public List<Animal> Pets { get; set; } = [];

        public int? FavouriteId { get; set; }

        public Dog? Favourite { get; set; }
    }

    private abstract class Animal
    {
        public int Id { get; set; }

        public string Name { get; set; } = string.Empty;
    }

    private sealed class Dog : Animal;

    private sealed class Cat : Animal;

    private sealed class ZooContext(DbContextOptions<ZooContext> options) : DbContext(options)
    {
        public DbSet<Owner> Owners => Set<Owner>();

        public DbSet<Animal> Animals => Set<Animal>();

        public DbSet<Dog> Dogs => Set<Dog>();

        public DbSet<Cat> Cats => Set<Cat>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Owner>().HasMany(o => o.Pets).WithOne().HasForeignKey("OwnerId");
            modelBuilder.Entity<Owner>().HasOne(o => o.Favourite).WithMany().HasForeignKey(o => o.FavouriteId);
        }
    }
}
