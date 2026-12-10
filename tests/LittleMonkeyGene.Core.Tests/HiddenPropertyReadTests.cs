using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using LittleMonkeyGene.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.Core.Tests;

/// <summary>
/// In-process reads and a hidden property: <c>Item.CostPrice</c> and <c>SpecialItem.Margin</c> are hidden. The rows
/// are read with the column, and the value is reset in place before the caller gets them; each test has a control,
/// the same read on a host that hides nothing, which returns the seeded value.
/// </summary>
public sealed class HiddenPropertyReadTests : IDisposable
{
    // Distinctive values, so that a value that survives the reset cannot be a default or a coincidence.
    private const int Cost = 73519;
    private const int SpecialCost = 61423;
    private const int Margin = 42197;

    private static readonly ClaimsPrincipal User = new(new ClaimsIdentity([new Claim("sub", "user")], "test"));

    private readonly TestDatabase _database = TestDatabase.Create();
    private readonly List<ServiceProvider> _providers = [];

    public HiddenPropertyReadTests()
    {
        using var context = NewContext();
        context.Database.EnsureCreated();
        var acme = new Supplier { Id = 1, Name = "Acme" };
        context.Suppliers.Add(acme);
        context.Items.AddRange(
            new Item { Id = 1, Supplier = acme, Name = "Hammer", CostPrice = Cost, Revision = 5 },
            new SpecialItem { Id = 2, Supplier = acme, Name = "Gold saw", CostPrice = SpecialCost, Margin = Margin, Grade = "A+", Revision = 8 });
        context.SaveChanges();
        _database.ResetKeySequences(context);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Query_returns_default_for_hidden_property()
    {
        var control = await Api(Plain()).Query<Item>().Where(i => i.Id == 1).ToListAsync(Ct);
        control.Value.Single().CostPrice.Should().Be(Cost);

        var caller = Api(Hidden());
        var list = await caller.Query<Item>().Where(i => i.Id == 1).ToListAsync(Ct);
        var first = await caller.Query<Item>().Where(i => i.Id == 1).FirstOrDefaultAsync(Ct);
        var hopped = await caller.Query<Supplier>().SelectMany(s => s.Items).Where(i => i.Id == 1).ToListAsync(Ct);

        list.Value.Single().CostPrice.Should().BeNull();
        list.Value.Single().Name.Should().Be("Hammer");
        first.Value!.CostPrice.Should().BeNull();
        first.Value.Revision.Should().Be(5);
        hopped.Value.Single().CostPrice.Should().BeNull();
    }

    [Fact]
    public async Task WithConcurrencyTokens_returns_default_and_keeps_tokens()
    {
        var control = await Api(Plain()).Query<Item>().Where(i => i.Id == 1).WithConcurrencyTokens().ToListAsync(Ct);
        control.Value.Single().Item.CostPrice.Should().Be(Cost);
        var expected = control.Value.Single().Token;
        expected.Should().NotBeNull();

        var caller = Api(Hidden());
        var list = await caller.Query<Item>().Where(i => i.Id == 1).WithConcurrencyTokens().ToListAsync(Ct);
        var first = await caller.Query<Item>().Where(i => i.Id == 1).WithConcurrencyTokens().FirstOrDefaultAsync(Ct);

        list.Value.Single().Item.CostPrice.Should().BeNull();
        list.Value.Single().Item.Revision.Should().Be(5);
        list.Value.Single().Token.Should().Be(expected);
        first.Value!.Item.CostPrice.Should().BeNull();
        first.Value.Token.Should().Be(expected);

        // The token still serves a write: the reset entity is the one read, with its token.
        var update = await caller.UpdateAsync<Item>(1, c => c.Set(i => i.Name, "Mallet"), first.Value.Token, Ct);
        update.IsSuccess.Should().BeTrue();
        await using var check = NewContext();
        (await check.Items.SingleAsync(i => i.Id == 1, Ct)).CostPrice.Should().Be(Cost);
    }

    [Fact]
    public async Task Query_source_rows_carry_the_default()
    {
        // The source is host code: it may read the hidden property, and its rows are still reset.
        var control = await Api(Plain(static i => i.Source<CostlySource>())).Query<Item>().OrderBy(i => i.Id).ToListAsync(Ct);
        control.Value.Select(i => i.CostPrice).Should().Equal(Cost, SpecialCost);

        var rows = await Api(Hidden(static i => i.Source<CostlySource>())).Query<Item>().OrderBy(i => i.Id).ToListAsync(Ct);

        rows.Value.Select(i => i.Id).Should().Equal(1, 2);
        rows.Value.Should().AllSatisfy(i => i.CostPrice.Should().BeNull());
    }

    [Fact]
    public async Task Derived_row_keeps_its_runtime_type_and_is_reset()
    {
        var control = await Api(Plain()).Query<Item>().Where(i => i.Id == 2).FirstOrDefaultAsync(Ct);
        var controlSpecial = control.Value.Should().BeOfType<SpecialItem>().Which;
        controlSpecial.CostPrice.Should().Be(SpecialCost);
        controlSpecial.Margin.Should().Be(Margin);

        var caller = Api(Hidden());
        var first = await caller.Query<Item>().Where(i => i.Id == 2).FirstOrDefaultAsync(Ct);
        var versioned = await caller.Query<Item>().Where(i => i.Id == 2).WithConcurrencyTokens().ToListAsync(Ct);

        foreach (var item in new[] { first.Value, versioned.Value.Single().Item })
        {
            var special = item.Should().BeOfType<SpecialItem>().Which;
            special.CostPrice.Should().BeNull();
            special.Margin.Should().BeNull();
            special.Grade.Should().Be("A+");
            special.Revision.Should().Be(8);
        }
    }

    [Fact]
    public async Task Types_without_hidden_properties_are_untouched()
    {
        var model = Hidden();
        await using var context = NewContext();
        model.HiddenValues.MayHide(context.Model.FindEntityType(typeof(Supplier))!).Should().BeFalse();
        model.HiddenValues.MayHide(context.Model.FindEntityType(typeof(Item))!).Should().BeTrue();
        Plain().HiddenValues.MayHide(context.Model.FindEntityType(typeof(Item))!).Should().BeFalse();

        var suppliers = await Api(model).Query<Supplier>().ToListAsync(Ct);
        suppliers.Value.Single().Name.Should().Be("Acme");

        // A model that hides nothing leaves an entity as it is, even an untracked one passed in directly.
        var item = new SpecialItem { Id = 9, CostPrice = Cost, Margin = Margin };
        Plain().HiddenValues.Reset(context, item, context.Model.FindEntityType(typeof(Item))!);
        item.CostPrice.Should().Be(Cost);
        item.Margin.Should().Be(Margin);
        context.ChangeTracker.Entries().Should().BeEmpty();
    }

    public void Dispose()
    {
        foreach (var provider in _providers)
        {
            provider.Dispose();
        }

        _database.Dispose();
    }

    private static ApiModel Hidden(Action<EntityBuilder<Item>>? item = null)
        => Build(item, static api => api.Hide<Item>(i => i.CostPrice).Hide<SpecialItem>(s => s.Margin));

    private static ApiModel Plain(Action<EntityBuilder<Item>>? item = null) => Build(item, static api => api);

    private static ApiModel Build(
        Action<EntityBuilder<Item>>? item,
        Func<ApiConfiguration<StoreContext>, ApiConfiguration<StoreContext>> configure)
        => new ApiModelBuilder()
            .Entity<Supplier>("Suppliers", _ => { })
            .Entity<Item>("Items", i => item?.Invoke(i))
            .Reference<Item, Supplier>("Supplier", i => i.Supplier!)
            .Collection<Supplier, Item>("Items", s => s.Items)
            .Configure(r => configure(new ApiConfiguration<StoreContext>(r)))
            .Build();

    private StoreContext NewContext() => new(_database.Use(new DbContextOptionsBuilder<StoreContext>()).Options);

    private ApiCaller<StoreContext> Api(ApiModel model)
    {
        var services = new ServiceCollection();
        services.AddDbContext<StoreContext>(o => _database.Use(o));
        services.AddScoped<CostlySource>();
        services.AddSingleton(model);
        services.AddInProcessApi<StoreContext>();
        var provider = services.BuildServiceProvider();
        _providers.Add(provider);
        return provider.GetRequiredService<IApi<StoreContext>>().For(User);
    }

    public class Supplier
    {
        public int Id { get; set; }

        public string Name { get; set; } = string.Empty;

        public List<Item> Items { get; set; } = [];
    }

    public class Item
    {
        public int Id { get; set; }

        public int SupplierId { get; set; }

        public Supplier? Supplier { get; set; }

        public string Name { get; set; } = string.Empty;

        public int? CostPrice { get; set; }

        [ConcurrencyCheck]
        public int Revision { get; set; }
    }

    public class SpecialItem : Item
    {
        public int? Margin { get; set; }

        public string Grade { get; set; } = string.Empty;
    }

    public sealed class StoreContext(DbContextOptions<StoreContext> options) : DbContext(options)
    {
        public DbSet<Supplier> Suppliers => Set<Supplier>();

        public DbSet<Item> Items => Set<Item>();

        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<SpecialItem>();
    }

    // A source that reads the hidden property, as host code may.
    private sealed class CostlySource : IQuerySource<Item>
    {
        public IQueryable<Item> Source(ReadContext context) => context.DbContext.Set<Item>().Where(i => i.CostPrice > 1000);
    }
}
