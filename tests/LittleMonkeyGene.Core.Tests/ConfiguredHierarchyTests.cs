using System.Security.Claims;
using LittleMonkeyGene.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.Core.Tests;

/// <summary>
/// A navigation hidden in an inheritance hierarchy, with the registrations shaped as the generator emits them: an
/// inherited navigation is registered on every entity type with a set, here <c>Owner</c> on both <see cref="Pet"/> and
/// <see cref="Hound"/>.
/// </summary>
public sealed class ConfiguredHierarchyTests : IDisposable
{
    private readonly TestDatabase _database = TestDatabase.Create();

    public ConfiguredHierarchyTests()
    {
        using var context = NewContext();
        context.Database.EnsureCreated();
        var owner = new Keeper { Name = "Ann" };
        context.Pets.Add(new Pet { Name = "Tom", Owner = owner });
        context.Pets.Add(new Hound { Name = "Rex", Owner = owner });
        context.SaveChanges();
        _database.ResetKeySequences(context);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _database.Dispose();

    [Fact]
    public void Hiding_on_the_declaring_type_drops_it_on_every_derived_registration()
    {
        var model = GeneratorShaped(static r => ApiConfiguration.Run<HidePetOwnerContext>(r)).Build();

        model.FindNavigation(typeof(Pet), "Owner").Should().BeNull();
        model.FindNavigation(typeof(Hound), "Owner").Should().BeNull();
        model.CanNavigate(typeof(Pet), "Owner", typeof(Keeper), isCollection: false).Should().BeFalse();
        model.CanNavigate(typeof(Hound), "Owner", typeof(Keeper), isCollection: false).Should().BeFalse();
        model.ConfiguredOmissions.OmitsNavigation(typeof(Pet), "Owner", typeof(Keeper)).Should().BeTrue();
        model.ConfiguredOmissions.OmitsNavigation(typeof(Hound), "Owner", typeof(Keeper)).Should().BeTrue();
        model.FindNavigation(typeof(Keeper), "Pets").Should().NotBeNull();
    }

    [Fact]
    public void Hiding_on_a_derived_type_of_the_declaring_type_stops_build()
    {
        var build = () => GeneratorShaped(static r => ApiConfiguration.Run<HideHoundOwnerContext>(r)).Build();

        build.Should().Throw<InvalidOperationException>()
            .WithMessage("*ConfigureApi hides Hound.Owner, which is registered on Pet; hide it as Hide<Pet>*");
    }

    [Fact]
    public void Hiding_on_a_type_that_does_not_register_it_drops_the_derived_registrations()
    {
        // Registered on the derived type only: the base type's hide still covers it.
        var model = new ApiModelBuilder()
            .Entity<Keeper>("Keepers", _ => { })
            .Entity<Pet>("Pets", _ => { })
            .Entity<Hound>("Hounds", _ => { })
            .Reference<Hound, Keeper>("Owner", h => h.Owner!)
            .Configure(static r => ApiConfiguration.Run<HidePetOwnerContext>(r))
            .Build();

        model.FindNavigation(typeof(Hound), "Owner").Should().BeNull();
        model.ConfiguredOmissions.OmitsNavigation(typeof(Pet), "Owner", typeof(Keeper)).Should().BeTrue();
        model.ConfiguredOmissions.OmitsNavigation(typeof(Hound), "Owner", typeof(Keeper)).Should().BeTrue();
    }

    [Fact]
    public async Task Hidden_navigation_is_refused_in_process_on_the_derived_set()
    {
        await using var provider = Services();
        var caller = provider.GetRequiredService<IApi<KennelContext>>().For(new ClaimsPrincipal());

        var derivedHop = () => caller.Query<Hound>().Select(h => h.Owner);
        var baseHop = () => caller.Query<Pet>().Select(p => p.Owner);
        var derivedLambda = () => caller.Query<Hound>().Where(h => h.Owner!.Name == "Ann").ToListAsync(Ct);
        var baseLambda = () => caller.Query<Pet>().Where(p => p.Owner!.Name == "Ann").ToListAsync(Ct);

        derivedHop.Should().Throw<NotSupportedException>()
            .WithMessage("'h => h.Owner' is not supported: the lambda must read one registered reference navigation of Hound on its parameter.");
        baseHop.Should().Throw<NotSupportedException>()
            .WithMessage("'p => p.Owner' is not supported: the lambda must read one registered reference navigation of Pet on its parameter.");
        await derivedLambda.Should().ThrowAsync<NotSupportedException>().WithMessage("*Owner is not registered in the API model*");
        await baseLambda.Should().ThrowAsync<NotSupportedException>().WithMessage("*Owner is not registered in the API model*");

        var hounds = await caller.Query<Hound>().ToListAsync(Ct);
        hounds.Problem.Should().BeNull();
        hounds.Value.Select(h => h.Name).Should().Equal("Rex");
    }

    /// <summary>
    /// Registers the kennel as the generator does: every set, and <c>Owner</c> on each entity type that has it.
    /// </summary>
    private static ApiModelBuilder GeneratorShaped(Action<ApiConfigurationRecord> configure)
        => ApiModelBuilder.For<KennelContext>()
            .Entity<Keeper>("Keepers", _ => { })
            .Entity<Pet>("Pets", _ => { })
            .Entity<Hound>("Hounds", _ => { })
            .Collection<Keeper, Pet>("Pets", k => k.Pets)
            .Reference<Pet, Keeper>("Owner", p => p.Owner!)
            .Reference<Hound, Keeper>("Owner", h => h.Owner!)
            .Configure(configure);

    private ServiceProvider Services()
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => NewContext());
        services.AddTestModel<KennelContext>(GeneratorShaped(static r => ApiConfiguration.Run<KennelContext>(r)).Build());
        services.AddInProcessApi<KennelContext>();
        return services.BuildServiceProvider();
    }

    private KennelContext NewContext()
        => new(_database.Use(new DbContextOptionsBuilder<KennelContext>(), sharedConnection: true).Options);

    public class Keeper
    {
        public int Id { get; set; }

        public string Name { get; set; } = string.Empty;

        public List<Pet> Pets { get; set; } = [];
    }

    public class Pet
    {
        public int Id { get; set; }

        public string Name { get; set; } = string.Empty;

        public Keeper? Owner { get; set; }
    }

    public class Hound : Pet
    {
        public bool Barks { get; set; }
    }

    private sealed class KennelContext(DbContextOptions<KennelContext> options) : DbContext(options), IConfigureApi<KennelContext>
    {
        public DbSet<Keeper> Keepers => Set<Keeper>();

        public DbSet<Pet> Pets => Set<Pet>();

        public DbSet<Hound> Hounds => Set<Hound>();

        public static void ConfigureApi(ApiConfiguration<KennelContext> api) => api.Hide<Pet>(p => p.Owner);

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Pet>().HasOne(p => p.Owner).WithMany(k => k.Pets);
    }

    private sealed class HidePetOwnerContext(DbContextOptions<KennelContext> options) : DbContext(options), IConfigureApi<HidePetOwnerContext>
    {
        public static void ConfigureApi(ApiConfiguration<HidePetOwnerContext> api) => api.Hide<Pet>(p => p.Owner);
    }

    private sealed class HideHoundOwnerContext(DbContextOptions<KennelContext> options) : DbContext(options), IConfigureApi<HideHoundOwnerContext>
    {
        public static void ConfigureApi(ApiConfiguration<HideHoundOwnerContext> api) => api.Hide<Hound>(h => h.Owner);
    }
}
