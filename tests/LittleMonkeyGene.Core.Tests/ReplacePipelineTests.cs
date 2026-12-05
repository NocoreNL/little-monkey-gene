using System.Security.Claims;
using LittleMonkeyGene.Core.Tests.Ledger;
using LittleMonkeyGene.Core.Tests.Shop;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.Core.Tests;

public sealed class ReplacePipelineTests : IDisposable
{
    private const int Saw = 2;

    private readonly ShopDb _db = ShopDb.CreateSeeded();
    private readonly LedgerDb _ledger = LedgerDb.CreateSeeded();
    private readonly Recorder _recorder = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _db.Dispose();
        _ledger.Dispose();
    }

    [Fact]
    public async Task Replace_sets_every_settable_property()
    {
        var result = await Replace(_ => { }, SawWith(name: "Old saw", price: 15));

        result.Problem.Should().BeNull();
        var stored = Stored(Saw);
        stored.Discontinued.Should().BeFalse();
        stored.Name.Should().Be("Old saw");
        stored.Price.Should().Be(15);
        result.Item.Should().BeOfType<Product>().Which.Discontinued.Should().BeFalse();
    }

    [Fact]
    public async Task Replace_keeps_generated_and_token_values()
    {
        var result = await ReplaceLedger(new Account { Id = 1, Name = "Renamed", Balance = 7, Version = Guid.NewGuid(), BranchId = 1, Address = new Address { City = "Leiden" } });

        result.Problem.Should().BeNull();
        await using var context = _ledger.NewContext();
        var stored = await context.Accounts.SingleAsync(a => a.Id == 1, Ct);
        stored.Version.Should().Be(LedgerDb.FirstVersion);
        stored.Name.Should().Be("Renamed");
        stored.Balance.Should().Be(7);
        stored.Address.City.Should().Be("Leiden");
        (await context.Postings.CountAsync(p => p.AccountId == 1, Ct)).Should().Be(2);
    }

    [Fact]
    public async Task Replace_keeps_shadow_values()
    {
        var result = await ReplaceLedger(new Posting { Id = 1, AccountId = 1, Amount = 99 });

        result.Problem.Should().BeNull();
        await using var context = _ledger.NewContext();
        var stored = await context.Postings.SingleAsync(p => p.Id == 1, Ct);
        stored.Amount.Should().Be(99);
        context.Entry(stored).Property<long>("Stamp").CurrentValue.Should().Be(100);
    }

    [Fact]
    public async Task Replace_creates_missing_owned_values_and_keeps_owned_collections()
    {
        using var sales = Sales.SalesDb.CreateSeeded();
        await using (var arrange = sales.NewContext())
        {
            (await arrange.Customers.SingleAsync(c => c.Id == 1, Ct)).Tags.Add(new Sales.CustomerTag { Label = "vip" });
            await arrange.SaveChangesAsync(Ct);
        }

        var result = await ReplaceCustomer(sales, _ => { });

        result.Problem.Should().BeNull();
        await using var check = sales.NewContext();
        var stored = await check.Customers.Include(c => c.Address).SingleAsync(c => c.Id == 1, Ct);
        stored.Age.Should().Be(31);
        stored.Contact!.Phone.Should().Be("123");
        stored.Contact.Pager!.Number.Should().Be("9");
        stored.Tags.Select(t => t.Label).Should().Equal(["vip"]);
        stored.Address!.City.Should().Be("Amsterdam");
    }

    [Fact]
    public async Task Wrapper_that_skips_next_removes_created_owned_values()
    {
        using var sales = Sales.SalesDb.CreateSeeded();

        var result = await ReplaceCustomer(sales, p => p.AroundUpdate<SkipAroundCustomer>());

        result.Problem.Should().BeNull();
        result.Item.Should().BeOfType<Sales.Customer>().Which.Contact.Should().BeNull();
        await using var check = sales.NewContext();
        var stored = await check.Customers.SingleAsync(c => c.Id == 1, Ct);
        stored.Age.Should().Be(30);
        stored.Contact.Should().BeNull();
    }

    [Fact]
    public async Task Replace_without_an_owned_value_keeps_the_stored_one()
    {
        using var sales = Sales.SalesDb.CreateSeeded();
        await using (var arrange = sales.NewContext())
        {
            (await arrange.Customers.SingleAsync(c => c.Id == 1, Ct)).Contact = new Sales.ContactInfo { Phone = "123" };
            await arrange.SaveChangesAsync(Ct);
        }

        var result = await ReplaceCustomer(sales, _ => { }, new Sales.Customer { Id = 1, Name = "Ann", Age = 31, TenantId = 1, Contact = null });

        result.Problem.Should().BeNull();
        await using var check = sales.NewContext();
        var stored = await check.Customers.SingleAsync(c => c.Id == 1, Ct);
        stored.Age.Should().Be(31);
        stored.Contact!.Phone.Should().Be("123");
    }

    [Fact]
    public async Task Replace_through_a_base_set_copies_the_derived_properties()
    {
        var result = await ReplaceThroughAccounts(new SavingsAccount { Id = 3, Name = "Saver", Balance = 1000, Rate = 0.05m, BranchId = 1, Address = new Address { City = "Rotterdam" } });

        result.Problem.Should().BeNull();
        await using var context = _ledger.NewContext();
        (await context.Savings.SingleAsync(a => a.Id == 3, Ct)).Rate.Should().Be(0.05m);
    }

    [Fact]
    public async Task Replace_with_an_item_of_another_type_than_the_entity_is_invalid()
    {
        var tracked = -1;

        var result = await ReplaceThroughAccounts(
            new SavingsAccount { Id = 1, Name = "Renamed", Balance = 1, Rate = 0.05m, BranchId = 1, Address = new Address { City = "Leiden" } },
            inspect: c => tracked = c.ChangeTracker.Entries().Count());

        result.Problem.Should().Be(new Problem(
            ProblemKind.Invalid,
            "The entity with key 1 is a Account, not a SavingsAccount; replace it with an item of its own type."));
        tracked.Should().Be(0);
        await using var context = _ledger.NewContext();
        var stored = await context.Accounts.SingleAsync(a => a.Id == 1, Ct);
        stored.Should().BeOfType<Account>();
        stored.Name.Should().Be("First");
    }

    [Fact]
    public async Task Replace_runs_the_update_hooks()
    {
        await Replace(
            p => p
                .AfterUpdateCommitted<UpdCommitted>()
                .AfterUpdate<UpdAfter>()
                .AroundUpdate<UpdAround>()
                .Validate<RecValidate>()
                .BeforeUpdate<UpdBefore>()
                .BeforeUpdate<OperationRecordingBefore>(),
            SawWith());

        _recorder.Events.Should().Equal(["before", "validate", "around-in", "around-out", "after", "committed"]);
        _recorder.Operations.Should().Equal([Operation.Update]);
    }

    [Fact]
    public async Task Replace_gives_hooks_the_changed_properties()
    {
        await Replace(p => p.BeforeUpdate<OriginalRecordingBefore>(), SawWith(price: 25));

        _recorder.Events.Should().Equal(["original:20", "changed:Discontinued,Price"]);
    }

    [Fact]
    public async Task Replace_of_a_missing_key_is_not_found()
    {
        var result = await Replace(_ => { }, new Product { Id = 99, Name = "Nothing", TenantId = 1, CategoryId = 1 });

        result.Problem.Should().Be(new Problem(ProblemKind.NotFound, "There is no Products with key 99."));
    }

    [Fact]
    public async Task Replace_with_a_related_entity_is_invalid()
    {
        var item = SawWith();
        item.Category = new Category { Name = "Other" };

        var result = await Replace(p => p.BeforeUpdate<UpdBefore>(), item);

        result.Problem.Should().Be(new Problem(
            ProblemKind.Invalid,
            "An item for 'Products' must not carry related entities; set the foreign key instead (navigation 'Category')."));
        _recorder.Events.Should().BeEmpty();
        Stored(Saw).Discontinued.Should().BeTrue();
    }

    [Fact]
    public async Task Replace_does_not_attach_the_item()
    {
        var item = SawWith();
        var state = EntityState.Added;

        var result = await Replace(_ => { }, item, inspect: c => state = c.Entry(item).State);

        result.Problem.Should().BeNull();
        state.Should().Be(EntityState.Detached);
        result.Item.Should().NotBeSameAs(item);
    }

    [Fact]
    public async Task Replace_with_an_item_of_another_type_is_invalid()
    {
        var result = await Replace(_ => { }, new Category { Id = 1, Name = "Tools" });

        result.Problem.Should().Be(new Problem(ProblemKind.Invalid, "An item for 'Products' must be a Product."));
    }

    private static Product SawWith(string name = "Saw", double price = 20)
        => new() { Id = Saw, Name = name, Price = price, Discontinued = false, TenantId = 1, CategoryId = 1 };

    private static async Task<WriteResult> ReplaceCustomer(Sales.SalesDb sales, Action<EntityBuilder<Sales.Customer>> configure, Sales.Customer? item = null)
    {
        item ??= new Sales.Customer { Id = 1, Name = "Ann", Age = 31, TenantId = 1, Contact = new Sales.ContactInfo { Phone = "123", Pager = new Sales.PagerInfo { Number = "9" } } };
        var model = new ApiModelBuilder().Entity<Sales.Customer>("Customers", configure).Build();
        var services = new ServiceCollection();
        services.AddScoped<SkipAroundCustomer>();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await using var context = sales.NewContext();
        var operation = new OperationScope(scope.ServiceProvider, context, new ClaimsPrincipal());
        return await model.FindEntity(typeof(Sales.Customer))!.ReplaceAsync(item, null, operation, null, Ct);
    }

    private Product Stored(int id)
    {
        using var context = _db.NewContext(logged: false);
        return context.Products.Single(p => p.Id == id);
    }

    private async Task<WriteResult> Replace(Action<EntityBuilder<Product>> configure, object item, Action<ShopContext>? inspect = null)
    {
        var model = new ApiModelBuilder()
            .Entity<Category>("Categories", _ => { })
            .Entity<Product>("Products", configure)
            .Build();
        await using var provider = Services().BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await using var context = _db.NewContext();
        var operation = new OperationScope(scope.ServiceProvider, context, new ClaimsPrincipal());
        var result = await model.FindEntity(typeof(Product))!.ReplaceAsync(item, null, operation, null, Ct);
        inspect?.Invoke(context);
        return result;
    }

    private async Task<WriteResult> ReplaceLedger(object item)
    {
        var model = new ApiModelBuilder()
            .Entity<Account>("Accounts", _ => { })
            .Entity<SavingsAccount>("Savings", _ => { })
            .Entity<Posting>("Postings", _ => { })
            .Build();
        await using var provider = new ServiceCollection().BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await using var context = _ledger.NewContext();
        var operation = new OperationScope(scope.ServiceProvider, context, new ClaimsPrincipal());
        return await model.FindEntity(item.GetType())!.ReplaceAsync(item, null, operation, null, Ct);
    }

    /// <summary>
    /// Replaces through a model that registers Accounts but not Savings; the EF model still maps SavingsAccount.
    /// </summary>
    private async Task<WriteResult> ReplaceThroughAccounts(Account item, Action<LedgerContext>? inspect = null)
    {
        var model = new ApiModelBuilder().Entity<Account>("Accounts", _ => { }).Build();
        await using var provider = new ServiceCollection().BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await using var context = _ledger.NewContext();
        var operation = new OperationScope(scope.ServiceProvider, context, new ClaimsPrincipal());
        var result = await model.FindEntity(typeof(Account))!.ReplaceAsync(item, null, operation, null, Ct);
        inspect?.Invoke(context);
        return result;
    }

    private ServiceCollection Services()
    {
        var services = new ServiceCollection();
        services.AddSingleton(_recorder);
        services.AddSingleton<ICurrentTenant>(new FixedTenant(1));
        foreach (var hook in typeof(RecBefore).Assembly.GetTypes().Where(t => t.Namespace == typeof(RecBefore).Namespace && t.IsClass && !t.IsAbstract && t.GetInterfaces().Any(i => i.IsGenericType && i.Namespace == "LittleMonkeyGene")))
        {
            if (hook != typeof(MissingService))
            {
                services.AddScoped(hook);
            }
        }

        return services;
    }

    private sealed class SkipAroundCustomer : IAroundUpdate<Sales.Customer>
    {
        public ValueTask<HookResult> AroundUpdate(Sales.Customer item, WriteContext<Sales.Customer> context, WriteStep next)
            => HookResult.Continue;
    }
}
