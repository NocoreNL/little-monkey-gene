using System.Security.Claims;
using LittleMonkeyGene.Core.Tests.Shop;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.Core.Tests;

/// <summary>
/// Steps, wrappers and authorizers written against a base type or interface of the entity, registered through the
/// <c>Base</c> methods of <see cref="EntityBuilder{T}"/>.
/// </summary>
public sealed class BaseHookTests : IDisposable
{
    private const int Hammer = 1;

    private readonly ShopDb _db = ShopDb.CreateSeeded();
    private readonly Recorder _recorder = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task Base_before_insert_runs_for_every_implementing_entity()
    {
        var model = Model(c => c.BaseBeforeInsert<IAuditable, AuditStamp>(), p => p.BaseBeforeInsert<IAuditable, AuditStamp>());

        var category = await Run(model, typeof(Category), (b, s) => TestWrites.InsertAsync(b, new Category { Name = "Garden" }, s, null, Ct));
        var product = await Run(model, typeof(Product), (b, s) => TestWrites.InsertAsync(b, NewProduct("Nail"), s, null, Ct));

        category.Problem.Should().BeNull();
        product.Problem.Should().BeNull();
        _recorder.Events.Should().Equal(["audit:Category:Garden", "audit:Product:Nail"]);
        using var context = _db.NewContext(logged: false);
        context.Categories.Select(c => c.Name).Should().Contain("Garden*");
        context.Products.Select(p => p.Name).Should().Contain("Nail*");
    }

    [Fact]
    public async Task Base_validator_rejects()
    {
        var model = Model(c => c.BaseValidate<IAuditable, NameRequired>(), _ => { });

        var result = await Run(model, typeof(Category), (b, s) => TestWrites.InsertAsync(b, new Category { Name = " " }, s, null, Ct));

        result.Problem.Should().Be(new Problem(ProblemKind.Invalid, "A Category needs a name."));
        using var context = _db.NewContext(logged: false);
        context.Categories.Count().Should().Be(1);
    }

    [Fact]
    public async Task Base_around_delete_soft_deletes()
    {
        var model = Model(_ => { }, p => p.BaseAroundDelete<ISoftDeletable, SoftDelete>().AfterDelete<DelAfter>().AfterDeleteCommitted<DelCommitted>());

        var result = await Run(model, typeof(Product), (b, s) => TestWrites.DeleteAsync(b, Hammer, null, s, null, Ct));

        result.Problem.Should().BeNull();
        _recorder.Events.Should().Equal(["soft-delete", "after", "committed"]);
        result.Item.Should().BeOfType<Product>().Which.Discontinued.Should().BeTrue();
        using var context = _db.NewContext(logged: false);
        context.Products.Single(p => p.Id == Hammer).Discontinued.Should().BeTrue();
    }

    [Fact]
    public async Task Base_after_update_committed_runs_after_commit()
    {
        var model = Model(_ => { }, p => p.BaseAfterUpdateCommitted<IAuditable, AuditCommittedUpdate>().AfterUpdate<UpdAfter>());
        var changes = new Changes<Product>().Set(p => p.Name, "Mallet").List;

        var result = await Run(model, typeof(Product), (b, s) => TestWrites.UpdateAsync(b, Hammer, changes, null, s, null, Ct));

        result.Problem.Should().BeNull();
        _recorder.Events.Should().Equal(["after", "audit-committed:Mallet:transaction=False"]);
    }

    [Fact]
    public async Task Base_authorizer_denies_with_its_problem()
    {
        var model = Model(_ => { }, p => p.Authorize<AllowProducts>().BaseAuthorize<ITenantOwned, DenyTenantDeletes>().BeforeDelete<DelBefore>());

        var result = await Run(model, typeof(Product), (b, s) => TestWrites.DeleteAsync(b, Hammer, null, s, null, Ct));

        result.Problem.Should().Be(new Problem(ProblemKind.Forbidden, "Tenant-owned rows are never deleted."));
        _recorder.Events.Should().Equal(["allow", "deny:Product"]);
        using var context = _db.NewContext(logged: false);
        context.Products.Any(p => p.Id == Hammer).Should().BeTrue();
    }

    [Fact]
    public async Task Base_authorizer_rejection_stops_the_authorizers_registered_after_it()
    {
        var model = Model(_ => { }, p => p.BaseAuthorize<ITenantOwned, DenyTenantDeletes>().Authorize<AllowProducts>());

        var result = await Run(model, typeof(Product), (b, s) => TestWrites.DeleteAsync(b, Hammer, null, s, null, Ct));

        result.Problem!.Kind.Should().Be(ProblemKind.Forbidden);
        _recorder.Events.Should().Equal(["deny:Product"]);
    }

    [Fact]
    public async Task Context_view_shares_items_and_reports_the_entity_type()
    {
        var model = Model(_ => { }, p => p.BaseBeforeUpdate<IAuditable, ContextViewRecorder>().BeforeUpdate<DirectContextKeeper>(order: -1));
        var changes = new Changes<Product>().Set(p => p.Name, "Mallet").List;

        var result = await Run(model, typeof(Product), (b, s) => TestWrites.UpdateAsync(b, Hammer, changes, null, s, null, Ct));

        result.Problem.Should().BeNull();
        _recorder.Events.Should().Equal([
            "entity:Product",
            "operation:Update",
            "user:True",
            "db:True",
            "items:True",
            "cancellation:True",
            "invocation:True",
            "original:True:Hammer",
            "changed:True:Name",
        ]);
    }

    [Fact]
    public async Task Base_and_direct_hooks_interleave_by_order()
    {
        // All at order 0 but ZFirst: AuditStamp sorts by its own full name, between A and B.
        var model = Model(_ => { }, p => p
            .BeforeInsert<B>()
            .BaseBeforeInsert<IAuditable, AuditStamp>()
            .BeforeInsert<A>()
            .BeforeInsert<ZFirst>(order: -1));

        await Run(model, typeof(Product), (b, s) => TestWrites.InsertAsync(b, NewProduct("Nail"), s, null, Ct));

        _recorder.Events.Should().Equal(["ZFirst", "A", "audit:Product:Nail", "B"]);
    }

    [Fact]
    public async Task Base_hook_with_an_order_moves_among_the_direct_ones()
    {
        var model = Model(_ => { }, p => p
            .BeforeInsert<A>()
            .BeforeInsert<B>(order: 2)
            .BaseBeforeInsert<IAuditable, AuditStamp>(order: 1));

        await Run(model, typeof(Product), (b, s) => TestWrites.InsertAsync(b, NewProduct("Nail"), s, null, Ct));

        _recorder.Events.Should().Equal(["A", "audit:Product:Nail", "B"]);
    }

    [Fact]
    public async Task Class_registered_directly_and_through_a_base_type_runs_twice_in_registration_order()
    {
        // Same class, same order: the registrations keep the order they were made in. The generator registers the base
        // one first here, because global::...ITenantOwned sorts before global::...Product.
        var baseFirst = Model(_ => { }, p => p
            .BaseBeforeInsert<ITenantOwned, DirectAndBaseStamp>()
            .BeforeInsert<DirectAndBaseStamp>());
        var directFirst = Model(_ => { }, p => p
            .BeforeInsert<DirectAndBaseStamp>()
            .BaseBeforeInsert<ITenantOwned, DirectAndBaseStamp>());

        var first = await Run(baseFirst, typeof(Product), (b, s) => TestWrites.InsertAsync(b, NewProduct("Nail"), s, null, Ct));
        var second = await Run(directFirst, typeof(Product), (b, s) => TestWrites.InsertAsync(b, NewProduct("Screw"), s, null, Ct));

        first.Problem.Should().BeNull();
        second.Problem.Should().BeNull();
        _recorder.Events.Should().Equal(["base:Nail", "direct:Nail", "direct:Screw", "base:Screw"]);
    }

    [Fact]
    public void Base_registration_on_an_entity_outside_the_base_type_throws()
    {
        var register = () => new ApiModelBuilder().Entity<Category>("Categories", c => c.BaseBeforeInsert<ISoftDeletable, NoOpSoftDeletable>());

        register.Should().Throw<InvalidOperationException>()
            .WithMessage("NoOpSoftDeletable is written for ISoftDeletable, which Category does not derive from or implement.");
    }

    private static Product NewProduct(string name) => new() { Name = name, Price = 1, TenantId = 1, CategoryId = 1 };

    private static ApiModel Model(Action<EntityBuilder<Category>> categories, Action<EntityBuilder<Product>> products)
        => new ApiModelBuilder()
            .Entity<Category>("Categories", categories)
            .Entity<Product>("Products", products)
            .Build();

    private async Task<WriteResult> Run(ApiModel model, Type type, Func<EntityBinding, OperationScope, Task<WriteResult>> write)
    {
        var services = new ServiceCollection();
        services.AddSingleton(_recorder);
        foreach (var hook in typeof(RecBefore).Assembly.GetTypes().Where(t => t.Namespace == typeof(RecBefore).Namespace && t.IsClass && !t.IsAbstract && t.GetInterfaces().Any(i => i.IsGenericType && i.Namespace == "LittleMonkeyGene")))
        {
            if (hook != typeof(MissingService))
            {
                services.AddScoped(hook);
            }
        }

        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await using var context = _db.NewContext();
        var operation = new OperationScope(scope.ServiceProvider, context, new ClaimsPrincipal());
        return await write(model.FindEntity(type)!, operation);
    }

    private sealed class NoOpSoftDeletable : IBeforeInsert<ISoftDeletable>
    {
        public ValueTask<HookResult> BeforeInsert(ISoftDeletable item, WriteContext<ISoftDeletable> context) => HookResult.Continue;
    }
}
