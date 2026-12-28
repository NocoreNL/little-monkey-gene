using System.ComponentModel.DataAnnotations.Schema;
using System.Linq.Expressions;
using System.Security.Claims;
using LittleMonkeyGene.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.Core.Tests;

/// <summary>
/// The in-process guard and a hidden property: <c>Item.CostPrice</c> is hidden, <c>Item.ListPrice</c> is
/// <c>[NotMapped]</c> and has a name of the same length and the same type, so that their refusals can be compared
/// word for word. Caller lambdas cannot touch the hidden property; a filter hook can.
/// </summary>
public sealed class HiddenPropertyGuardTests : IDisposable
{
    private const string HiddenRefusal = "Item.CostPrice is not part of the API.";

    private static readonly ClaimsPrincipal User = new(new ClaimsIdentity([new Claim("sub", "user")], "test"));

    private readonly TestDatabase _database = TestDatabase.Create();
    private ServiceProvider? _provider;
    private ApiCaller<StoreContext>? _caller;

    public HiddenPropertyGuardTests()
    {
        using var context = NewContext();
        context.Database.EnsureCreated();
        var acme = new Supplier { Id = 1, Name = "Acme", Secret = "acme-secret" };
        var bolt = new Supplier { Id = 2, Name = "Bolt", Secret = "bolt-secret" };
        context.Suppliers.AddRange(acme, bolt);
        context.Items.AddRange(
            new Item { Id = 1, Supplier = acme, Name = "Hammer", Stock = 4, CostPrice = 10 },
            new Item { Id = 2, Supplier = acme, Name = "Anvil", Stock = 1, CostPrice = 90 },
            new Item { Id = 3, Supplier = bolt, Name = "Saw", Stock = 7, CostPrice = 20 });
        context.SaveChanges();
        _database.ResetKeySequences(context);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static NewExpression NewItem => (NewExpression)((Expression<Func<Item>>)(() => new Item())).Body;

    private static NewExpression NewSupplier => (NewExpression)((Expression<Func<Supplier>>)(() => new Supplier())).Body;

    private ApiCaller<StoreContext> Caller => _caller ??= Api(Hidden());

    [Fact]
    public async Task Where_on_hidden_property_is_refused()
    {
        var control = await Caller.Query<Item>().Where(i => i.Stock > 3).ToListAsync(Ct);
        control.Value.Select(i => i.Id).Should().BeEquivalentTo([1, 3]);

        var where = () => Caller.Query<Item>().Where(i => i.CostPrice > 15).ToListAsync(Ct);
        var count = () => Caller.Query<Item>().Where(i => i.CostPrice == 90).CountAsync(Ct);

        (await where.Should().ThrowAsync<NotSupportedException>()).Which.Message
            .Should().Be($"'i.CostPrice' is not supported in a lambda passed to the API: {HiddenRefusal}");
        (await count.Should().ThrowAsync<NotSupportedException>()).Which.Message.Should().EndWith(HiddenRefusal);
    }

    [Fact]
    public async Task OrderBy_on_hidden_property_is_refused()
    {
        var control = await Caller.Query<Item>().OrderBy(i => i.Stock).ThenByDescending(i => i.Name).ToListAsync(Ct);
        control.Value.Select(i => i.Id).Should().Equal(2, 1, 3);

        var orderings = new Func<Task>[]
        {
            () => Caller.Query<Item>().OrderBy(i => i.CostPrice).ToListAsync(Ct),
            () => Caller.Query<Item>().OrderByDescending(i => i.CostPrice).ToListAsync(Ct),
            () => Caller.Query<Item>().OrderBy(i => i.Stock).ThenBy(i => i.CostPrice).ToListAsync(Ct),
            () => Caller.Query<Item>().OrderBy(i => i.Stock).ThenByDescending(i => i.CostPrice).FirstOrDefaultAsync(Ct),
            () => Caller.Query<Supplier>().OrderBy(s => s.Items.Sum(i => i.CostPrice)).ToListAsync(Ct),
        };

        foreach (var ordering in orderings)
        {
            (await ordering.Should().ThrowAsync<NotSupportedException>()).Which.Message.Should().EndWith($": {HiddenRefusal}");
        }
    }

    [Fact]
    public async Task Select_or_SelectMany_through_hidden_is_refused()
    {
        var hopControl = await Caller.Query<Supplier>().SelectMany(s => s.Items).Where(i => i.Stock > 3).ToListAsync(Ct);
        hopControl.Value.Select(i => i.Id).Should().BeEquivalentTo([1, 3]);
        var nestedControl = await Caller.Query<Supplier>().Where(s => s.Items.Select(i => i.Stock).Max() > 5).ToListAsync(Ct);
        nestedControl.Value.Select(s => s.Id).Should().Equal(2);

        var refused = new Func<Task>[]
        {
            () => Caller.Query<Supplier>().SelectMany(s => s.Items).Where(i => i.CostPrice > 15).ToListAsync(Ct),
            () => Caller.Query<Item>().Select(i => i.Supplier).Where(s => s.Items.Any(i => i.CostPrice > 15)).ToListAsync(Ct),
            () => Caller.Query<Supplier>().Where(s => s.Items.Select(i => i.CostPrice).Max() > 15).ToListAsync(Ct),
            () => Caller.Query<Supplier>().Where(s => s.Items.Any(i => i.CostPrice > 15)).CountAsync(Ct),
        };

        foreach (var call in refused)
        {
            (await call.Should().ThrowAsync<NotSupportedException>()).Which.Message.Should().EndWith($": {HiddenRefusal}");
        }
    }

    [Fact]
    public async Task Hidden_and_NotMapped_refusals_read_the_same()
    {
        var hidden = new Func<Task>[]
        {
            () => Caller.Query<Item>().Where(i => i.CostPrice > 15).ToListAsync(Ct),
            () => Caller.Query<Item>().OrderBy(i => i.CostPrice).ToListAsync(Ct),
            () => Caller.Query<Supplier>().Where(s => s.Items.Any(i => i.CostPrice > 15)).ToListAsync(Ct),
        };
        var notMapped = new Func<Task>[]
        {
            () => Caller.Query<Item>().Where(i => i.ListPrice > 15).ToListAsync(Ct),
            () => Caller.Query<Item>().OrderBy(i => i.ListPrice).ToListAsync(Ct),
            () => Caller.Query<Supplier>().Where(s => s.Items.Any(i => i.ListPrice > 15)).ToListAsync(Ct),
        };

        for (var n = 0; n < hidden.Length; n++)
        {
            var hiddenMessage = (await hidden[n].Should().ThrowAsync<NotSupportedException>()).Which.Message;
            var notMappedMessage = (await notMapped[n].Should().ThrowAsync<NotSupportedException>()).Which.Message;
            hiddenMessage.Should().EndWith($": {HiddenRefusal}");
            notMappedMessage.Should().EndWith(": Item.ListPrice is not part of the API.");
            hiddenMessage.Replace("CostPrice", "ListPrice", StringComparison.Ordinal).Should().Be(notMappedMessage);
        }

        var hiddenChange = await Caller.UpdateAsync<Item>(1, c => c.Set(i => i.CostPrice, 1), cancellationToken: Ct);
        var notMappedChange = await Caller.UpdateAsync<Item>(1, c => c.Set(i => i.ListPrice, 1), cancellationToken: Ct);
        hiddenChange.Problem!.Message.Replace("CostPrice", "ListPrice", StringComparison.Ordinal).Should().Be(notMappedChange.Problem!.Message);
        notMappedChange.Problem.Should().Be(new Problem(ProblemKind.Invalid, "'ListPrice' of 'Items' cannot be changed: Item.ListPrice is not part of the API."));
    }

    [Fact]
    public async Task Update_change_to_hidden_property_is_Invalid()
    {
        var control = await Caller.UpdateAsync<Item>(1, c => c.Set(i => i.Name, "Mallet"), cancellationToken: Ct);
        control.IsSuccess.Should().BeTrue();

        var refused = await Caller.UpdateAsync<Item>(1, c => c.Set(i => i.Name, "Sledge").Set(i => i.CostPrice, 1), cancellationToken: Ct);

        refused.Problem.Should().Be(new Problem(ProblemKind.Invalid, $"'CostPrice' of 'Items' cannot be changed: {HiddenRefusal}"));
        await using var check = NewContext();
        var item = await check.Items.SingleAsync(i => i.Id == 1, Ct);
        item.Name.Should().Be("Mallet");
        item.CostPrice.Should().Be(10);

        // As an adapter names it, and as the first member of a longer path, it reads as a name the model does not map.
        var byPath = await Caller.UpdateAsync<Item>(1, c => c.Add(["CostPrice"], 1), cancellationToken: Ct);
        var throughHidden = await Caller.UpdateAsync<Item>(1, c => c.Add(["CostPrice", "Cents"], 1), cancellationToken: Ct);
        var throughUnknown = await Caller.UpdateAsync<Item>(1, c => c.Add(["CostPrize", "Cents"], 1), cancellationToken: Ct);
        var throughVisible = await Caller.UpdateAsync<Item>(1, c => c.Add(["Stock", "Cents"], 1), cancellationToken: Ct);
        byPath.Problem.Should().Be(refused.Problem);
        throughHidden.Problem.Should().Be(new Problem(ProblemKind.Invalid, $"'CostPrice.Cents' of 'Items' cannot be changed: {HiddenRefusal}"));
        throughUnknown.Problem.Should().Be(new Problem(ProblemKind.Invalid, "'CostPrize.Cents' of 'Items' cannot be changed: Item.CostPrize is not part of the API."));
        throughVisible.Problem.Should().Be(new Problem(ProblemKind.Invalid, "'Stock.Cents' of 'Items' cannot be changed: it is not an owned reference."));
    }

    [Fact]
    public async Task Replace_of_a_type_with_a_hidden_property_is_not_refused()
    {
        // The replace copies every property but the hidden one, so the update check does not refuse its own copy.
        var result = await Caller.ReplaceAsync(new Item { Id = 1, SupplierId = 1, Name = "Mallet", Stock = 5, CostPrice = 1 }, cancellationToken: Ct);

        result.IsSuccess.Should().BeTrue();
        await using var check = NewContext();
        var item = await check.Items.SingleAsync(i => i.Id == 1, Ct);
        item.Name.Should().Be("Mallet");
        item.CostPrice.Should().Be(10);
    }

    [Fact]
    public async Task Filter_predicate_on_hidden_property_still_applies()
    {
        var caller = Api(Hidden(item: static i => i.Filter<CheapItems>()));

        var items = await caller.Query<Item>().OrderBy(i => i.Id).ToListAsync(Ct);
        var hopped = await caller.Query<Supplier>().SelectMany(s => s.Items).OrderBy(i => i.Id).ToListAsync(Ct);
        var suppliers = await caller.Query<Supplier>().Where(s => s.Items.Count() == 1).ToListAsync(Ct);

        items.Value.Select(i => i.Id).Should().Equal(1, 3);
        hopped.Value.Select(i => i.Id).Should().Equal(1, 3);
        suppliers.Value.Select(s => s.Id).Should().BeEquivalentTo([1, 2]);
    }

    [Fact]
    public async Task Projection_selecting_a_hidden_or_NotMapped_property_is_refused_the_same()
    {
        var control = await Caller.Query<Item>()
            .Project(new EntitySelection(NewItem, [Member(i => i.Id), Member(i => i.Stock)], []))
            .ToListAsync(Ct);
        control.Value.Select(i => i.Stock).Should().BeEquivalentTo([4, 1, 7]);

        var project = () => Caller.Query<Item>()
            .Project(new EntitySelection(NewItem, [Member(i => i.Id), Member(i => i.CostPrice)], []))
            .ToListAsync(Ct);

        var projectNotMapped = () => Caller.Query<Item>()
            .Project(new EntitySelection(NewItem, [Member(i => i.Id), Member(i => i.ListPrice)], []))
            .ToListAsync(Ct);

        (await project.Should().ThrowAsync<NotSupportedException>()).Which.Message
            .Should().Be($"'i => i.CostPrice' is not supported: {HiddenRefusal}");
        (await projectNotMapped.Should().ThrowAsync<NotSupportedException>()).Which.Message
            .Should().Be("'i => i.ListPrice' is not supported: Item.ListPrice is not part of the API.");
    }

    [Fact]
    public async Task Hidden_property_through_a_reference_navigation_is_refused()
    {
        var control = await Caller.Query<Item>().Where(i => i.Supplier!.Name == "Acme").ToListAsync(Ct);
        control.Value.Select(i => i.Id).Should().BeEquivalentTo([1, 2]);

        var where = () => Caller.Query<Item>().Where(i => i.Supplier!.Secret == "acme-secret").ToListAsync(Ct);
        var order = () => Caller.Query<Item>().OrderBy(i => i.Supplier!.Secret).ToListAsync(Ct);
        var hop = () => Caller.Query<Item>().Select(i => i.Supplier).Where(s => s!.Secret == "acme-secret").ToListAsync(Ct);

        (await where.Should().ThrowAsync<NotSupportedException>()).Which.Message
            .Should().Be("'i.Supplier.Secret' is not supported in a lambda passed to the API: Supplier.Secret is not part of the API.");
        (await order.Should().ThrowAsync<NotSupportedException>()).Which.Message.Should().EndWith(": Supplier.Secret is not part of the API.");
        (await hop.Should().ThrowAsync<NotSupportedException>()).Which.Message.Should().EndWith(": Supplier.Secret is not part of the API.");
    }

    [Fact]
    public async Task Conversions_and_calls_on_a_hidden_property_are_refused()
    {
        var controls = new Func<Task<ApiResult<IReadOnlyList<Item>>>>[]
        {
            () => Caller.Query<Item>().Where(i => (long?)i.Stock > 3).ToListAsync(Ct),
            () => Caller.Query<Item>().Where(i => ((int?)i.Stock).GetValueOrDefault() > 3).ToListAsync(Ct),
            () => Caller.Query<Item>().Where(i => ((int?)i.Stock ?? 0) > 3).ToListAsync(Ct),
            () => Caller.Query<Item>().Where(i => (i.Stock > 3 ? 1 : 0) == 1).ToListAsync(Ct),
        };
        foreach (var control in controls)
        {
            (await control()).Value.Select(i => i.Id).Should().BeEquivalentTo([1, 3]);
        }

        var refused = new Func<Task>[]
        {
            () => Caller.Query<Item>().Where(i => (long?)i.CostPrice > 15).ToListAsync(Ct),
            () => Caller.Query<Item>().Where(i => i.CostPrice.GetValueOrDefault() > 15).ToListAsync(Ct),
            () => Caller.Query<Item>().Where(i => (i.CostPrice ?? 0) > 15).ToListAsync(Ct),
            () => Caller.Query<Item>().Where(i => (i.CostPrice > 15 ? 1 : 0) == 1).ToListAsync(Ct),
            () => Caller.Query<Item>().OrderBy(i => (long?)i.CostPrice).ToListAsync(Ct),
            () => Caller.Query<Item>().OrderBy(i => i.CostPrice ?? 0).ToListAsync(Ct),
        };
        foreach (var call in refused)
        {
            (await call.Should().ThrowAsync<NotSupportedException>()).Which.Message.Should().EndWith($": {HiddenRefusal}");
        }

        // EF.Property is refused as a method, whatever the name it reads, so a hidden name answers as a visible one does.
        var hiddenByName = () => Caller.Query<Item>().Where(i => EF.Property<int?>(i, "CostPrice") > 15).ToListAsync(Ct);
        var visibleByName = () => Caller.Query<Item>().Where(i => EF.Property<int?>(i, "Stock_____") > 15).ToListAsync(Ct);
        var hiddenMessage = (await hiddenByName.Should().ThrowAsync<NotSupportedException>()).Which.Message;
        var visibleMessage = (await visibleByName.Should().ThrowAsync<NotSupportedException>()).Which.Message;
        hiddenMessage.Should().EndWith(": the method EF.Property is not accepted.");
        hiddenMessage.Replace("CostPrice", "Stock_____", StringComparison.Ordinal).Should().Be(visibleMessage);
    }

    [Fact]
    public async Task Async_filter_on_hidden_property_still_applies()
    {
        var caller = Api(Hidden(item: static i => i.AsyncFilter<CheapItemsAsync>()));

        var items = await caller.Query<Item>().OrderBy(i => i.Id).ToListAsync(Ct);
        var suppliers = await caller.Query<Supplier>().Where(s => s.Items.Count() == 1).ToListAsync(Ct);

        items.Value.Select(i => i.Id).Should().Equal(1, 3);
        suppliers.Value.Select(s => s.Id).Should().BeEquivalentTo([1, 2]);
    }

    [Fact]
    public async Task Hidden_property_in_a_projected_navigations_options_is_refused()
    {
        // Project is internal: the adapters reach it with a client's nested filter and ordering, as here.
        EntitySelection Suppliers(NavigationSelection items)
            => new(NewSupplier, [Member((Supplier s) => s.Id)], [items]);
        EntitySelection Items() => new(NewItem, [Member(i => i.Id)], []);

        var control = await Caller.Query<Supplier>()
            .Project(Suppliers(new NavigationSelection("Items", Items()) { Filter = Member(i => i.Stock > 3), Ordering = [new(Member(i => i.Stock), false)] }))
            .ToListAsync(Ct);
        control.Value.SelectMany(s => s.Items).Select(i => i.Id).Should().BeEquivalentTo([1, 3]);

        var filter = () => Caller.Query<Supplier>()
            .Project(Suppliers(new NavigationSelection("Items", Items()) { Filter = Member(i => i.CostPrice > 15) }))
            .ToListAsync(Ct);
        var ordering = () => Caller.Query<Supplier>()
            .Project(Suppliers(new NavigationSelection("Items", Items()) { Ordering = [new(Member(i => i.CostPrice), false)] }))
            .ToListAsync(Ct);

        (await filter.Should().ThrowAsync<NotSupportedException>()).Which.Message.Should().EndWith($": {HiddenRefusal}");
        (await ordering.Should().ThrowAsync<NotSupportedException>()).Which.Message.Should().EndWith($": {HiddenRefusal}");
    }

    [Fact]
    public async Task In_process_only_host_refuses_a_hidden_foreign_key_on_first_use()
    {
        // No Validate call: the host uses only the in-process API.
        var caller = Api(Hidden(static api => api.Hide<Item>(i => i.SupplierId)));
        const string Expected = "ConfigureApi hides Item.SupplierId, which is part of a foreign key; a foreign key cannot be hidden.";

        var query = () => caller.Query<Item>().ToListAsync(Ct);
        var insert = () => caller.InsertAsync(new Item { Id = 9, SupplierId = 1, Name = "Nail" }, Ct);

        (await query.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain(Expected);
        (await insert.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain(Expected);
        await using var check = NewContext();
        (await check.Items.CountAsync(Ct)).Should().Be(3);

        var valid = await Api(Hidden()).Query<Item>().ToListAsync(Ct);
        valid.IsSuccess.Should().BeTrue();
    }

    public void Dispose()
    {
        _provider?.Dispose();
        _database.Dispose();
    }

    private static Expression<Func<Item, TValue>> Member<TValue>(Expression<Func<Item, TValue>> member) => member;

    private static Expression<Func<TEntity, TValue>> Member<TEntity, TValue>(Expression<Func<TEntity, TValue>> member) => member;

    private static ApiModel Hidden(
        Func<ApiConfiguration<StoreContext>, ApiConfiguration<StoreContext>>? configure = null,
        Action<EntityBuilder<Item>>? item = null)
        => ApiModelBuilder.For<StoreContext>()
            .Entity<Supplier>("Suppliers", _ => { })
            .Entity<Item>("Items", i => item?.Invoke(i))
            .Reference<Item, Supplier>("Supplier", i => i.Supplier!)
            .Collection<Supplier, Item>("Items", s => s.Items)
            .Configure(r => (configure ?? (static api => api.Hide<Item>(i => i.CostPrice).Hide<Supplier>(s => s.Secret)))(new ApiConfiguration<StoreContext>(r)))
            .Build();

    private StoreContext NewContext() => new(_database.Use(new DbContextOptionsBuilder<StoreContext>()).Options);

    private ApiCaller<StoreContext> Api(ApiModel model)
    {
        _provider?.Dispose();
        var services = new ServiceCollection();
        services.AddDbContext<StoreContext>(o => _database.Use(o));
        services.AddScoped<CheapItems>();
        services.AddScoped<CheapItemsAsync>();
        services.AddTestModel<StoreContext>(model);
        services.AddInProcessApi<StoreContext>();
        _provider = services.BuildServiceProvider();
        return _provider.GetRequiredService<IApi<StoreContext>>().For(User);
    }

    public class Supplier
    {
        public int Id { get; set; }

        public string Name { get; set; } = string.Empty;

        public string? Secret { get; set; }

        public List<Item> Items { get; set; } = [];
    }

    public class Item
    {
        public int Id { get; set; }

        public int SupplierId { get; set; }

        public Supplier? Supplier { get; set; }

        public string Name { get; set; } = string.Empty;

        public int Stock { get; set; }

        public int? CostPrice { get; set; }

        [NotMapped]
        public int? ListPrice { get; set; }
    }

    public sealed class StoreContext(DbContextOptions<StoreContext> options) : DbContext(options)
    {
        public DbSet<Supplier> Suppliers => Set<Supplier>();

        public DbSet<Item> Items => Set<Item>();
    }

    // A hook's predicate may read the hidden property.
    private sealed class CheapItems : IFilter<Item>
    {
        public Expression<Func<Item, bool>> Filter(ReadContext context) => i => i.CostPrice < 50;
    }

    // So may an asynchronous hook's.
    private sealed class CheapItemsAsync : IAsyncFilter<Item>
    {
        public ValueTask<Expression<Func<Item, bool>>> FilterAsync(ReadContext context)
            => ValueTask.FromResult<Expression<Func<Item, bool>>>(i => i.CostPrice < 50);
    }
}
