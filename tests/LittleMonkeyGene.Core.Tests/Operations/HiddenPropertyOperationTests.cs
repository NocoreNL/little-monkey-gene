using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using LittleMonkeyGene.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.Core.Tests.Operations;

/// <summary>
/// Operations and a hidden property: <c>Item.CostPrice</c> and <c>SpecialItem.Margin</c> are hidden. The operation's
/// body is host code and sees the real values through <c>ctx.Db</c> and <c>ctx.Query</c>; what the operation returns to
/// its caller, an entity, a list of entities or the rows of a composable result, carries the default. Each test has a
/// control: the same call on a host that hides nothing returns the seeded value.
/// </summary>
public sealed class HiddenPropertyOperationTests : IDisposable
{
    // Distinctive values, so that a value that survives the reset cannot be a default or a coincidence.
    private const int Cost = 73519;
    private const int SpecialCost = 61423;
    private const int Margin = 42197;

    private static readonly ClaimsPrincipal User = new(new ClaimsIdentity([new Claim("sub", "user")], "test"));

    private readonly TestDatabase _database = TestDatabase.Create();
    private readonly Observed _observed = new();
    private readonly List<ServiceProvider> _providers = [];

    public HiddenPropertyOperationTests()
    {
        using var context = NewContext();
        context.Database.EnsureCreated();
        context.Items.AddRange(
            new Item { Id = 1, Name = "Hammer", CostPrice = Cost, Revision = 5 },
            new SpecialItem { Id = 2, Name = "Gold saw", CostPrice = SpecialCost, Margin = Margin, Grade = "A+", Revision = 8 });
        context.SaveChanges();
        _database.ResetKeySequences(context);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Entity_result_from_ctx_Db_is_returned_with_default()
    {
        var control = await Api(Plain()).InvokeOperationAsync<Item>("Touch", null, null, null, new IdArgs(1), Ct);
        control.Value.CostPrice.Should().Be(Cost);
        var controlToken = TokenTable.Find(control.Value);
        controlToken.Should().NotBeNull();

        var caller = Api(Hidden());
        var result = await caller.InvokeOperationAsync<Item>("Touch", null, null, null, new IdArgs(1), Ct);
        var derived = await caller.InvokeOperationAsync<Item>("Touch", null, null, null, new IdArgs(2), Ct);

        result.Value.CostPrice.Should().BeNull();
        result.Value.Name.Should().Be("Hammer!!!!");
        result.Value.Revision.Should().Be(5);
        var special = derived.Value.Should().BeOfType<SpecialItem>().Which;
        special.CostPrice.Should().BeNull();
        special.Margin.Should().BeNull();
        special.Grade.Should().Be("A+");

        // The reset is in place, so the token read with the entity stays attached to it, and the database keeps the value.
        TokenTable.Find(result.Value).Should().Be(controlToken);
        await using var check = NewContext();
        (await check.Items.SingleAsync(i => i.Id == 1, Ct)).CostPrice.Should().Be(Cost);
    }

    [Fact]
    public async Task List_result_is_returned_with_defaults()
    {
        var plain = Api(Plain());
        var controlList = await plain.InvokeOperationAsync<IReadOnlyList<Item>>("All", null, null, null, NoArgs.Value, Ct);
        var controlArray = await plain.InvokeOperationAsync<Item[]>("AllDirect", null, null, null, NoArgs.Value, Ct);
        controlList.Value.Select(i => i.CostPrice).Should().Equal(Cost, SpecialCost);
        controlArray.Value.Select(i => i.CostPrice).Should().Equal(Cost, SpecialCost);
        controlArray.Value.OfType<SpecialItem>().Single().Margin.Should().Be(Margin);

        var caller = Api(Hidden());
        var list = await caller.InvokeOperationAsync<IReadOnlyList<Item>>("All", null, null, null, NoArgs.Value, Ct);
        var array = await caller.InvokeOperationAsync<Item[]>("AllDirect", null, null, null, NoArgs.Value, Ct);

        foreach (var items in new IReadOnlyList<Item>[] { list.Value, array.Value })
        {
            items.Select(i => i.Id).Should().Equal(1, 2);
            items.Should().AllSatisfy(i => i.CostPrice.Should().BeNull());
            var special = items[1].Should().BeOfType<SpecialItem>().Which;
            special.Margin.Should().BeNull();
            special.Grade.Should().Be("A+");
        }
    }

    [Fact]
    public async Task Composable_result_rows_carry_the_default()
    {
        // The function filters on the hidden property through ctx.Query, as host code may.
        var control = await Api(Plain()).ComposeOperation<Item>("Costly", null, null, NoArgs.Value).OrderBy(i => i.Id).ToListAsync(Ct);
        control.Value.Select(i => i.CostPrice).Should().Equal(Cost, SpecialCost);
        var controlVersioned = await Api(Plain()).ComposeOperation<Item>("Costly", null, null, NoArgs.Value)
            .Where(i => i.Id == 1).WithConcurrencyTokens().FirstOrDefaultAsync(Ct);
        controlVersioned.Value!.Item.CostPrice.Should().Be(Cost);

        var caller = Api(Hidden());
        var rows = await caller.ComposeOperation<Item>("Costly", null, null, NoArgs.Value).OrderBy(i => i.Id).ToListAsync(Ct);
        var first = await caller.ComposeOperation<Item>("Costly", null, null, NoArgs.Value).Where(i => i.Id == 2).FirstOrDefaultAsync(Ct);
        var versioned = await caller.ComposeOperation<Item>("Costly", null, null, NoArgs.Value)
            .Where(i => i.Id == 1).WithConcurrencyTokens().FirstOrDefaultAsync(Ct);

        rows.Value.Select(i => i.Id).Should().Equal(1, 2);
        rows.Value.Should().AllSatisfy(i => i.CostPrice.Should().BeNull());
        var special = first.Value.Should().BeOfType<SpecialItem>().Which;
        special.CostPrice.Should().BeNull();
        special.Margin.Should().BeNull();
        versioned.Value!.Item.CostPrice.Should().BeNull();
        versioned.Value.Token.Should().Be(controlVersioned.Value.Token);
    }

    [Fact]
    public async Task Operation_body_sees_real_value_through_ctx_Db()
    {
        var caller = Api(Hidden());

        var touched = await caller.InvokeOperationAsync<Item>("Touch", null, null, null, new IdArgs(2), Ct);
        var listed = await caller.InvokeOperationAsync<Item[]>("AllDirect", null, null, null, NoArgs.Value, Ct);

        touched.Value.CostPrice.Should().BeNull();
        listed.Value.Should().AllSatisfy(i => i.CostPrice.Should().BeNull());
        _observed.Values.Should().Equal(
            "Touch db 61423 margin 42197",
            "Touch db after commit 61423",
            "AllDirect db 73519",
            "AllDirect db 61423");
    }

    [Fact]
    public async Task Ctx_Api_and_ctx_Query_hide_the_property()
    {
        var control = await Api(Plain()).InvokeOperationAsync<Item>("ById", null, null, null, new IdArgs(1), Ct);
        control.Value.CostPrice.Should().Be(Cost);
        _ = await Api(Plain()).InvokeOperationAsync<int>("Peek", null, null, null, NoArgs.Value, Ct);
        _observed.Values.Should().Equal("ById query 73519", "Peek api 73519", "Peek query 73519 costly 2");
        _observed.Values.Clear();

        var caller = Api(Hidden());
        var byId = await caller.InvokeOperationAsync<Item>("ById", null, null, null, new IdArgs(1), Ct);
        var peek = await caller.InvokeOperationAsync<int>("Peek", null, null, null, NoArgs.Value, Ct);

        // ctx.Api is an in-process caller: its reads carry the default. ctx.Query is the operation's own code: it reads
        // and filters on the real value, and what it returns to the caller carries the default.
        peek.IsSuccess.Should().BeTrue();
        byId.Value.CostPrice.Should().BeNull();
        byId.Value.Name.Should().Be("Hammer");
        _observed.Values.Should().Equal("ById query 73519", "Peek api ", "Peek query 73519 costly 2");
    }

    [Fact]
    public void Entity_inside_a_result_record_is_still_refused_at_model_build()
    {
        var control = () => Builder(static api => api.Hide<Item>(i => i.CostPrice))
            .Function<Summarize, NoArgs, CostSummary>("Summarize")
            .Build();
        control.Should().NotThrow();

        var build = () => Builder(static api => api.Hide<Item>(i => i.CostPrice))
            .Function<Card, NoArgs, CostCard>("Card")
            .Build();

        build.Should().Throw<InvalidOperationException>()
            .Which.Message.Should().Contain("The operation Card returns CostCard, which can carry entities without their filters");
    }

    public void Dispose()
    {
        foreach (var provider in _providers)
        {
            provider.Dispose();
        }

        _database.Dispose();
    }

    private static ApiModel Hidden()
        => Operations(Builder(static api => api.Hide<Item>(i => i.CostPrice).Hide<SpecialItem>(s => s.Margin))).Build();

    private static ApiModel Plain() => Operations(Builder(static api => api)).Build();

    private static ApiModelBuilder Builder(Func<ApiConfiguration<StoreContext>, ApiConfiguration<StoreContext>> configure)
        => ApiModelBuilder.For<StoreContext>()
            .Entity<Item>("Items", _ => { })
            .Configure(r => configure(new ApiConfiguration<StoreContext>(r)));

    private static ApiModelBuilder Operations(ApiModelBuilder builder)
        => builder
            .Action<Touch, IdArgs, Item>("Touch")
            .Action<AllDirect, NoArgs, Item[]>("AllDirect")
            .Function<All, NoArgs, IReadOnlyList<Item>>("All")
            .Function<ById, IdArgs, Item>("ById")
            .Function<Costly, NoArgs, IQueryable<Item>>("Costly")
            .AsyncFunction<Peek, NoArgs, int>("Peek");

    private StoreContext NewContext() => new(_database.Use(new DbContextOptionsBuilder<StoreContext>()).Options);

    private ApiCaller<StoreContext> Api(ApiModel model)
    {
        var services = new ServiceCollection();
        services.AddDbContext<StoreContext>(o => _database.Use(o));
        services.AddSingleton(_observed);
        services.AddScoped<Touch>();
        services.AddScoped<AllDirect>();
        services.AddScoped<All>();
        services.AddScoped<ById>();
        services.AddScoped<Costly>();
        services.AddScoped<Peek>();
        services.AddTestModel<StoreContext>(model);
        services.AddInProcessApi<StoreContext>();
        var provider = services.BuildServiceProvider();
        _providers.Add(provider);
        return provider.GetRequiredService<IApi<StoreContext>>().For(User);
    }

    public class Item
    {
        public int Id { get; set; }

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
        public DbSet<Item> Items => Set<Item>();

        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<SpecialItem>();
    }

    private sealed record IdArgs(int Id);

    private sealed record CostCard(Item Item, int Total);

    private sealed record CostSummary(int Count, int Total);

    private sealed class Observed
    {
        public List<string> Values { get; } = [];
    }

    // Reads the item through ctx.Db, renames it and returns it; it reads the real value before and after the commit.
    private sealed class Touch(Observed observed) : IAction<IdArgs, Item>
    {
        public async ValueTask<ApiResult<Item>> InvokeAsync(IdArgs args, ActionContext context, CancellationToken cancellationToken)
        {
            var item = await context.Db.Set<Item>().SingleAsync(i => i.Id == args.Id, cancellationToken);
            observed.Values.Add(item is SpecialItem special ? $"Touch db {item.CostPrice} margin {special.Margin}" : $"Touch db {item.CostPrice}");
            item.Name += "!!";
            context.AfterCommit(_ =>
            {
                // The tracked entity of the body is not the one returned, so it keeps the real value.
                observed.Values.Add($"Touch db after commit {item.CostPrice}");
                return ValueTask.CompletedTask;
            });
            return item;
        }
    }

    private sealed class AllDirect(Observed observed) : IAction<NoArgs, Item[]>
    {
        public async ValueTask<ApiResult<Item[]>> InvokeAsync(NoArgs args, ActionContext context, CancellationToken cancellationToken)
        {
            var items = await context.Db.Set<Item>().AsNoTracking().OrderBy(i => i.Id).ToArrayAsync(cancellationToken);
            observed.Values.AddRange(items.Select(i => $"AllDirect db {i.CostPrice}"));
            return items;
        }
    }

    private sealed class All : IFunction<NoArgs, IReadOnlyList<Item>>
    {
        public IReadOnlyList<Item> Invoke(NoArgs args, FunctionContext context)
            => [.. context.Query.Set<Item>().OrderBy(i => i.Id)];
    }

    private sealed class ById(Observed observed) : IFunction<IdArgs, Item>
    {
        public Item Invoke(IdArgs args, FunctionContext context)
        {
            var item = context.Query.Set<Item>().Single(i => i.Id == args.Id);
            observed.Values.Add($"ById query {item.CostPrice}");
            return item;
        }
    }

    private sealed class Costly : IFunction<NoArgs, IQueryable<Item>>
    {
        public IQueryable<Item> Invoke(NoArgs args, FunctionContext context)
            => context.Query.Set<Item>().Where(i => i.CostPrice > 1000);
    }

    private sealed class Peek(Observed observed) : IAsyncFunction<NoArgs, int>
    {
        public async ValueTask<int> InvokeAsync(NoArgs args, FunctionContext context, CancellationToken cancellationToken)
        {
            var read = await context.Api.Query<Item>().Where(i => i.Id == 1).FirstOrDefaultAsync(cancellationToken);
            observed.Values.Add($"Peek api {read.Value!.CostPrice}");
            var query = context.Query.Set<Item>();
            var item = query.Single(i => i.Id == 1);
            var costly = query.Count(i => i.CostPrice > 1000);
            observed.Values.Add($"Peek query {item.CostPrice} costly {costly}");
            return costly;
        }
    }

    private sealed class Summarize : IFunction<NoArgs, CostSummary>
    {
        public CostSummary Invoke(NoArgs args, FunctionContext context) => new(0, 0);
    }

    private sealed class Card : IFunction<NoArgs, CostCard>
    {
        public CostCard Invoke(NoArgs args, FunctionContext context) => new(new Item(), 0);
    }
}
