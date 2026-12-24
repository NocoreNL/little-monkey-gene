using System.Linq.Expressions;
using System.Security.Claims;
using LittleMonkeyGene.Core.Tests.Ledger;
using LittleMonkeyGene.Core.Tests.Shop;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.Core.Tests.Sets;

/// <summary>
/// Core's entity set creates, inserts, updates, deletes and finds entities through <see cref="IApiCaller"/>, seen
/// without its entity type, as the adapters call it.
/// </summary>
public sealed class EntitySetFacadeTests : IDisposable
{
    private const int Hammer = 1;

    private static readonly ClaimsPrincipal User = new(new ClaimsIdentity([new Claim("sub", "user")], "test"));

    private static readonly IReadOnlyList<EntitySetEntry> Entries =
    [
        new EntitySetEntry<Category>(
            "Categories",
            () => new Category(),
            () => new Category(),
            [
                new PropertyEntry<Category, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Category, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v),
            ],
            [
                new CollectionEntry<Category, Product>("Products", e => e.Products, e => e.Products),
            ]),
        new EntitySetEntry<Product>(
            "Products",
            () => new Product(),
            () => new Product { Name = "made" },
            [
                new PropertyEntry<Product, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Product, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v),
                new PropertyEntry<Product, double>("Price", e => e.Price, e => e.Price, (e, v) => e.Price = v),
                new PropertyEntry<Product, int>("TenantId", e => e.TenantId, e => e.TenantId, (e, v) => e.TenantId = v),
                new PropertyEntry<Product, int>("CategoryId", e => e.CategoryId, e => e.CategoryId, (e, v) => e.CategoryId = v),
            ],
            [
                new ReferenceEntry<Product, Category>("Category", e => e.Category, e => e.Category),
            ]),
        new EntitySetEntry<Account>(
            "Accounts",
            () => new Account(),
            () => new Account(),
            [
                new PropertyEntry<Account, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Account, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v),
                new PropertyEntry<Account, decimal>("Balance", e => e.Balance, e => e.Balance, (e, v) => e.Balance = v),
                new PropertyEntry<Account, Guid>("Version", e => e.Version, e => e.Version, (e, v) => e.Version = v),
            ],
            []),
    ];

    private static readonly IReadOnlyList<EntitySet> Sets = EntitySets.Build(Entries, TestProtocol.Instance);

    private static readonly ConcurrencyToken First = ConcurrencyToken.From([LedgerDb.FirstVersion]);

    private static readonly Guid RenewedVersion = new("00000000-0000-0000-0000-000000000009");

    private readonly ShopDb _shop = ShopDb.CreateSeeded();
    private readonly LedgerDb _ledger = LedgerDb.CreateSeeded();
    private readonly ServiceProvider _shopProvider;
    private readonly ServiceProvider _ledgerProvider;

    public EntitySetFacadeTests()
    {
        var shop = new ServiceCollection();
        shop.AddScoped(_ => _shop.NewContext());
        shop.AddSingleton(new ApiModelBuilder()
            .Entity<Category>("Categories", _ => { })
            .Entity<Product>("Products", _ => { })
            .Build());
        shop.AddInProcessApi<ShopContext>();
        _shopProvider = shop.BuildServiceProvider();

        var ledger = new ServiceCollection();
        ledger.AddScoped(_ => _ledger.NewContext());
        ledger.AddScoped<RenewVersion>();
        ledger.AddSingleton(new ApiModelBuilder()
            .Entity<Account>("Accounts", a => a.BeforeUpdate<RenewVersion>())
            .Build());
        ledger.AddInProcessApi<LedgerContext>();
        _ledgerProvider = ledger.BuildServiceProvider();
    }

    private static EntitySet Categories => Sets[0];

    private static EntitySet Products => Sets[1];

    private static EntitySet Accounts => Sets[2];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _shopProvider.Dispose();
        _ledgerProvider.Dispose();
        _shop.Dispose();
        _ledger.Dispose();
    }

    [Fact]
    public void CreateItem_sets_the_given_values_converted_and_keeps_the_rest()
    {
        var item = Products.CreateItem([(Property(Products, "Price"), 11)]);

        var product = item.Should().BeOfType<Product>().Subject;
        product.Price.Should().Be(11d, "the int is converted to the property's double");
        product.Name.Should().Be("made", "a property not given keeps the value the factory gave it");
    }

    [Fact]
    public void CreateItem_without_a_factory_throws()
    {
        var set = new EntitySet<Product>("Products", null, null, [], []);

        var act = () => set.CreateItem([]);

        act.Should().Throw<InvalidOperationException>().WithMessage("Entity set 'Products' cannot create entities.");
    }

    [Fact]
    public void CreateItem_refuses_a_property_of_another_set()
    {
        var act = () => Products.CreateItem([(Property(Categories, "Name"), "Tools")]);

        act.Should().Throw<ArgumentException>().WithMessage("*'Name'*");
    }

    [Fact]
    public async Task Insert_through_the_set_returns_the_new_entity()
    {
        var item = Products.CreateItem(
        [
            (Property(Products, "Name"), "Wrench"),
            (Property(Products, "TenantId"), 1),
            (Property(Products, "CategoryId"), 1),
        ]);

        var result = await Products.InsertAsync(Shop(), item, Ct);

        var inserted = result.Value.Should().BeOfType<Product>().Subject;
        inserted.Id.Should().BePositive();
        await using var context = _shop.NewContext();
        (await context.Products.SingleAsync(p => p.Id == inserted.Id, Ct)).Name.Should().Be("Wrench");
    }

    [Fact]
    public async Task Update_through_the_set_applies_each_change_and_gives_the_token()
    {
        var result = await Accounts.UpdateAsync(
            Ledger(),
            1,
            [new PropertyChange(["Name"], "Renamed"), new PropertyChange(["Balance"], 7m)],
            First,
            Ct);

        var account = result.Value.Item.Should().BeOfType<Account>().Subject;
        (account.Name, account.Balance).Should().Be(("Renamed", 7m));
        result.Value.Token.Should().Be(ConcurrencyToken.From([RenewedVersion]));
        result.Value.Token.Should().NotBe(First);
        await using var context = _ledger.NewContext();
        var stored = await context.Accounts.AsNoTracking().SingleAsync(a => a.Id == 1, Ct);
        (stored.Name, stored.Balance).Should().Be(("Renamed", 7m));
    }

    [Fact]
    public async Task Update_with_no_changes_still_runs_the_update()
    {
        var result = await Accounts.UpdateAsync(Ledger(), 1, [], ConcurrencyToken.From([Guid.Empty]), Ct);

        result.Problem!.Kind.Should().Be(ProblemKind.PreconditionFailed);
    }

    [Fact]
    public async Task Delete_through_the_set_removes_the_row()
    {
        var result = await Products.DeleteAsync(Shop(), Hammer, null, Ct);

        result.IsSuccess.Should().BeTrue();
        await using var context = _shop.NewContext();
        (await context.Products.AnyAsync(p => p.Id == Hammer, Ct)).Should().BeFalse();
    }

    [Fact]
    public async Task Find_reads_the_entity_with_a_key_shaped_by_the_selection()
    {
        var selection = new EntitySelection(Create(() => new Product()), [M((Product p) => p.Id), M((Product p) => p.Name)], []);

        var result = await Products.FindAsync(Shop(), [(Property(Products, "Id"), Hammer)], selection, null, Ct);

        var product = result.Value.Should().BeOfType<Product>().Subject;
        product.Name.Should().Be("Hammer");
        product.Price.Should().Be(0, "the selection leaves the price out");
    }

    [Fact]
    public async Task Find_of_a_missing_key_is_null()
    {
        var selection = new EntitySelection(Create(() => new Product()), [M((Product p) => p.Id)], []);

        var result = await Products.FindAsync(Shop(), [(Property(Products, "Id"), 42)], selection, null, Ct);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().BeNull();
    }

    [Fact]
    public async Task Find_refuses_a_key_property_of_another_set()
    {
        var selection = new EntitySelection(Create(() => new Product()), [M((Product p) => p.Id)], []);

        var act = () => Products.FindAsync(Shop(), [(Property(Categories, "Id"), Hammer)], selection, null, Ct);

        (await act.Should().ThrowAsync<ArgumentException>()).WithMessage("'Id' is not a property of Product.*").Which.ParamName.Should().Be("key");
    }

    [Fact]
    public void WithoutNavigations_copies_scalars_and_tokens_but_no_navigations()
    {
        var row = new Product { Id = 5, Name = "Hammer", Price = 10, TenantId = 1, CategoryId = 2, Category = new Category { Id = 2 } };
        TokenTable.Attach(row, new TokenValues(7L, null));

        var copies = Products.WithoutNavigations([row]);

        var copy = copies.Should().ContainSingle().Which.Should().BeOfType<Product>().Subject;
        copy.Should().NotBeSameAs(row);
        (copy.Id, copy.Name, copy.Price, copy.TenantId, copy.CategoryId).Should().Be((5, "Hammer", 10d, 1, 2));
        copy.Category.Should().BeNull();
        TokenTable.Find(copy).Should().Be(ConcurrencyToken.From([7L]));
    }

    private static EntityProperty Property(EntitySet set, string name) => set.Descriptor(name)!;

    private static Expression<Func<T, TValue>> M<T, TValue>(Expression<Func<T, TValue>> member) => member;

    private static NewExpression Create<T>(Expression<Func<T>> create) => (NewExpression)create.Body;

    private ApiCaller<ShopContext> Shop() => _shopProvider.GetRequiredService<IApi<ShopContext>>().For(User);

    private ApiCaller<LedgerContext> Ledger() => _ledgerProvider.GetRequiredService<IApi<LedgerContext>>().For(User);

    /// <summary>
    /// Renews the client-managed token of an account on every update, so that an update gives a new token.
    /// </summary>
    private sealed class RenewVersion : IBeforeUpdate<Account>
    {
        public ValueTask<HookResult> BeforeUpdate(Account item, WriteContext<Account> context)
        {
            item.Version = RenewedVersion;
            return HookResult.Continue;
        }
    }
}
