using System.Net;
using System.Text.Json;
using LittleMonkeyGene.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.OData.Tests.Http;

/// <summary>
/// Operations bound to a base type, called on an entity of a derived type's set at the end of a navigation path:
/// <c>Feed</c> and <c>Describe</c> are bound to <see cref="Animal"/>, <c>FeedAll</c> to its collection, and
/// <c>Owners(1)/Dogs(2)</c> leads to the <c>Dogs</c> set of <see cref="Dog"/>.
/// </summary>
public sealed class DerivedBindingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("POST", "/odata/Owners(1)/Dogs(2)/Feed")]
    [InlineData("POST", "/odata/Owners(1)/Dogs(2)/LittleMonkeyGene.OData.Tests.Http.Feed")]
    [InlineData("GET", "/odata/Owners(1)/Dogs(2)/Describe()")]
    [InlineData("POST", "/odata/Dogs(2)/Feed")]
    [InlineData("GET", "/odata/Dogs(2)/Describe()")]
    public async Task Base_bound_operation_on_a_derived_set_is_not_found(string method, string path)
    {
        await using var host = await PetHost.StartAsync();

        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        using var response = await host.Client.SendAsync(request, Ct);

        // The EDM types are flat: Dog does not derive from Animal there, so ODataLib does not bind an operation of
        // Animal to a Dogs segment, and the request never reaches the operation.
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.NotFound, body);
        body.Should().Contain("Resource not found for the segment");
        (await host.FedAsync(2)).Should().Be(0);
    }

    [Theory]
    [InlineData("/odata/Dogs/FeedAll")]
    [InlineData("/odata/Dogs/LittleMonkeyGene.OData.Tests.Http.FeedAll")]
    [InlineData("/odata/Owners(1)/Dogs/FeedAll")]
    [InlineData("/odata/Owners(1)/Dogs/LittleMonkeyGene.OData.Tests.Http.FeedAll")]
    public async Task Base_collection_bound_operation_on_a_derived_set_is_a_syntax_error(string path)
    {
        await using var host = await PetHost.StartAsync();

        using var response = await host.Client.PostAsync(path, null, Ct);

        // ODataLib binds FeedAll to a collection of Animal only, which a Dogs segment is not in the flat EDM. Unlike
        // after an entity, it answers any segment it cannot bind after a collection (Dogs/Nothing too) as malformed
        // rather than unknown, so this is its 400, not the 404 of the entity-bound operations; the request never
        // reaches the operation.
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, body);
        body.Should().Contain("Bad Request - Error in query syntax.");
        (await host.FedAsync(1)).Should().Be(0);
        (await host.FedAsync(2)).Should().Be(0);
    }

    [Fact]
    public async Task Base_collection_bound_operation_runs_on_the_base_set()
    {
        await using var host = await PetHost.StartAsync();

        using var response = await host.Client.PostAsync("/odata/Animals/FeedAll", null, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Ct));
        (await host.FedAsync(1)).Should().Be(1);
    }

    [Fact]
    public async Task Base_bound_operation_runs_on_the_base_set()
    {
        await using var host = await PetHost.StartAsync();

        using var fed = await host.Client.PostAsync("/odata/Animals(1)/LittleMonkeyGene.OData.Tests.Http.Feed", null, Ct);
        using var described = await host.Client.GetAsync("/odata/Animals(1)/Describe()", Ct);

        fed.StatusCode.Should().Be(HttpStatusCode.NoContent, await fed.Content.ReadAsStringAsync(Ct));
        described.StatusCode.Should().Be(HttpStatusCode.OK, await described.Content.ReadAsStringAsync(Ct));
        using var json = await JsonDocument.ParseAsync(await described.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);
        json.RootElement.GetProperty("value").GetString().Should().Be("Tom");
        (await host.FedAsync(1)).Should().Be(1);
    }

    [Theory]
    [InlineData("POST", "/odata/Animals(2)/Feed")]
    [InlineData("GET", "/odata/Animals(2)/Describe()")]
    public async Task Base_bound_operation_on_a_derived_entity_through_the_base_set_is_refused(string method, string path)
    {
        // The dog's own set has hooks an operation located through Animals would bypass, so Core refuses it.
        await using var host = await PetHost.StartAsync();

        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        using var response = await host.Client.SendAsync(request, Ct);

        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, body);
        body.Should().Contain("The entity with key 2 is a Dog");
        (await host.FedAsync(2)).Should().Be(0);
    }

    /// <summary>
    /// Feeds an animal.
    /// </summary>
    [Theory]
    [InlineData("/odata/Dogs")]
    [InlineData("/odata/Animals")]
    [InlineData("/odata/Animals(1)")]
    [InlineData("/odata/Animals/$count")]
    [InlineData("/odata/Animals(1)/Describe()")]
    [InlineData("/odata/Owners?$expand=Dogs")]
    public async Task Read_that_can_return_dogs_runs_the_dog_read_authorizer(string path)
    {
        // A read through Animals returns the dogs too, so an authorizer that refuses reading dogs refuses it.
        await using var host = await PetHost.StartAsync(refuseDogReads: true);

        using var response = await host.Client.GetAsync(path, Ct);

        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, body);
        body.Should().Contain("No dogs.").And.NotContain("Rex");
    }

    [Fact]
    public async Task Read_that_cannot_return_dogs_is_not_affected_by_the_dog_read_authorizer()
    {
        await using var host = await PetHost.StartAsync(refuseDogReads: true);

        using var response = await host.Client.GetAsync("/odata/Owners", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
    }

    public sealed class NoDogReads : IAuthorize<Dog>
    {
        public ValueTask<HookResult> Authorize(AuthorizeContext context)
            => ValueTask.FromResult(context.Operation == Operation.Read ? HookResult.Reject(ProblemKind.Forbidden, "No dogs.") : HookResult.Continue);
    }

    public sealed class Feed : IBoundAction<Animal, NoArgs, NoResult>
    {
        public ValueTask<ApiResult<NoResult>> InvokeAsync(Animal entity, NoArgs args, ActionContext context, CancellationToken cancellationToken)
        {
            entity.Fed++;
            return ValueTask.FromResult<ApiResult<NoResult>>(NoResult.Value);
        }
    }

    /// <summary>
    /// Feeds every animal of the set.
    /// </summary>
    public sealed class FeedAll : ICollectionAction<Animal, NoArgs, NoResult>
    {
        public async ValueTask<ApiResult<NoResult>> InvokeAsync(IQueryable<Animal> entities, NoArgs args, ActionContext context, CancellationToken cancellationToken)
        {
            foreach (var entity in await entities.ToListAsync(cancellationToken))
            {
                entity.Fed++;
            }

            return NoResult.Value;
        }
    }

    /// <summary>
    /// Gives an animal's name.
    /// </summary>
    public sealed class Describe : IBoundFunction<Animal, NoArgs, string>
    {
        public string Invoke(Animal entity, NoArgs args, FunctionContext context) => entity.Name;
    }

    public class Owner
    {
        public int Id { get; set; }

        public string Name { get; set; } = string.Empty;

        public List<Dog> Dogs { get; set; } = [];
    }

    public class Animal
    {
        public int Id { get; set; }

        public string Name { get; set; } = string.Empty;

        public int Fed { get; set; }
    }

    public class Dog : Animal
    {
        public int? OwnerId { get; set; }

        public Owner? Owner { get; set; }
    }

    /// <summary>
    /// Owners and their dogs, which are animals: <see cref="Dog"/> is mapped as a derived type of <see cref="Animal"/>,
    /// with a set of its own.
    /// </summary>
    public class PetContext(DbContextOptions<PetContext> options) : DbContext(options)
    {
        public DbSet<Owner> Owners => Set<Owner>();

        public DbSet<Animal> Animals => Set<Animal>();

        public DbSet<Dog> Dogs => Set<Dog>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Owner>().HasMany(o => o.Dogs).WithOne(d => d.Owner).HasForeignKey(d => d.OwnerId);
    }

    private sealed class PetHost : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly TestDatabase _db;

        private PetHost(WebApplication app, TestDatabase db)
        {
            _app = app;
            _db = db;
            Client = app.GetTestClient();
        }

        public HttpClient Client { get; }

        private static IReadOnlyList<EntitySetEntry> Entries { get; } =
        [
            new EntitySetEntry<Owner>(
                "Owners",
                () => new Owner(),
                null,
                [
                    new PropertyEntry<Owner, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                    new PropertyEntry<Owner, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v),
                ],
                [
                    new CollectionEntry<Owner, Dog>("Dogs", e => e.Dogs, e => e.Dogs),
                ]),
            new EntitySetEntry<Animal>(
                "Animals",
                () => new Animal(),
                null,
                [
                    new PropertyEntry<Animal, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                    new PropertyEntry<Animal, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v),
                    new PropertyEntry<Animal, int>("Fed", e => e.Fed, e => e.Fed, (e, v) => e.Fed = v),
                ],
                []),
            new EntitySetEntry<Dog>(
                "Dogs",
                () => new Dog(),
                null,
                [
                    new PropertyEntry<Dog, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                    new PropertyEntry<Dog, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v),
                    new PropertyEntry<Dog, int>("Fed", e => e.Fed, e => e.Fed, (e, v) => e.Fed = v),
                    new PropertyEntry<Dog, int?>("OwnerId", e => e.OwnerId, e => e.OwnerId, (e, v) => e.OwnerId = v),
                ],
                [
                    new ReferenceEntry<Dog, Owner>("Owner", e => e.Owner, e => e.Owner),
                ]),
        ];

        public static async Task<PetHost> StartAsync(bool refuseDogReads = false)
        {
            var db = await TestDatabase.CreateAsync();
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseTestServer();
            builder.Services.AddSingleton(new ApiModelBuilder()
                .Entity<Owner>("Owners", _ => { })
                .Entity<Animal>("Animals", _ => { })
                .Entity<Dog>("Dogs", d => _ = refuseDogReads ? d.Authorize<NoDogReads>() : d)
                .Collection<Owner, Dog>("Dogs", o => o.Dogs)
                .Reference<Dog, Owner>("Owner", d => d.Owner!)
                .BoundAction<Feed, Animal, NoArgs, NoResult>("Feed")
                .BoundFunction<Describe, Animal, NoArgs, string>("Describe")
                .CollectionAction<FeedAll, Animal, NoArgs, NoResult>("FeedAll")
                .Build());
            builder.Services.AddDbContext<PetContext>(o => db.Use(o, sharedConnection: true));
            builder.Services.AddScoped<Feed>().AddScoped<Describe>().AddScoped<FeedAll>().AddScoped<NoDogReads>();
            builder.Services.AddSingleton(new OperationTable<PetContext>(() =>
            [
                new OperationEntry<NoArgs>("Feed", typeof(Feed), typeof(Animal), [], [], false, _ => NoArgs.Value),
                new OperationEntry<NoArgs>("Describe", typeof(Describe), typeof(Animal), [], [], false, _ => NoArgs.Value),
                new OperationEntry<NoArgs>("FeedAll", typeof(FeedAll), typeof(Animal), [], [], false, _ => NoArgs.Value),
            ]));
            builder.Services.AddOData<PetContext>(() => Entries);
            var app = builder.Build();
            app.MapOData<PetContext>("odata");
            try
            {
                await using (var scope = app.Services.CreateAsyncScope())
                {
                    var context = scope.ServiceProvider.GetRequiredService<PetContext>();
                    await context.Database.EnsureCreatedAsync();
                    context.Owners.Add(new Owner { Id = 1, Name = "Ann" });
                    context.Animals.Add(new Animal { Id = 1, Name = "Tom" });
                    context.Dogs.Add(new Dog { Id = 2, Name = "Rex", OwnerId = 1 });
                    await context.SaveChangesAsync();
                    await db.ResetKeySequencesAsync(context);
                }

                await app.StartAsync();
            }
            catch
            {
                await app.DisposeAsync();
                await db.DisposeAsync();
                throw;
            }

            return new PetHost(app, db);
        }

        public async Task<int> FedAsync(int id)
        {
            await using var scope = _app.Services.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<PetContext>();
            return (await context.Animals.AsNoTracking().SingleAsync(a => a.Id == id)).Fed;
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _app.DisposeAsync();
            await _db.DisposeAsync();
        }
    }
}
