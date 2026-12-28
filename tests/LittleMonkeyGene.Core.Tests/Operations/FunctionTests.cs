using System.Linq.Expressions;
using System.Security.Claims;
using LittleMonkeyGene.Core.Tests.Ledger;
using LittleMonkeyGene.Core.Tests.Shop;
using LittleMonkeyGene.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene.Core.Tests.Operations;

public sealed class FunctionTests : IDisposable
{
    private const int Hammer = 1;
    private const int Saw = 2;
    private const int Drill = 3;

    private static readonly ClaimsPrincipal User = new(new ClaimsIdentity([new Claim("sub", "user")], "test"));

    private readonly ShopDb _shop = ShopDb.CreateSeeded();
    private readonly Recorder _recorder = new();
    private readonly RecordingLoggerProvider _logs = new("LittleMonkeyGene");
    private readonly List<ServiceProvider> _providers = [];

    private interface IMarker;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        foreach (var provider in _providers)
        {
            provider.Dispose();
        }

        _shop.Dispose();
    }

    [Fact]
    public async Task Unbound_scalar_function_returns_its_value()
    {
        var caller = Caller(b => b.AsyncFunction<CheapFunction, PriceArgs, int>("Cheap"));

        var result = await Invoke(caller, "Cheap", null, new PriceArgs(100));

        result.IsSuccess.Should().BeTrue();
        result.Value.Value.Should().Be(1);
        result.Value.Token.Should().BeNull();
    }

    [Fact]
    public async Task Query_set_is_prefiltered_and_authorized()
    {
        var allowed = await Invoke(Caller(b => b.Function<SetCount, NoArgs, int>("SetCount")), "SetCount", null, NoArgs.Value);
        allowed.Value.Value.Should().Be(2);

        _recorder.Events.Clear();
        var denied = await Invoke(
            Caller(b => b.Function<SetCount, NoArgs, int>("SetCount"), p => p.Authorize<DenyProducts>()),
            "SetCount",
            null,
            NoArgs.Value);

        denied.IsSuccess.Should().BeFalse();
        denied.Problem!.Message.Should().Be("No products for you");
        _recorder.Events.Should().Equal("SetCount ran");
    }

    [Fact]
    public async Task A_set_whose_source_throws_is_authorized_when_the_body_catches_the_failure()
    {
        var caller = Caller(
            b => b
                .Function<CatchesFailedSet, NoArgs, int>("CatchesFailedSet")
                .AsyncFunction<CatchesFailedSetAsync, NoArgs, int>("CatchesFailedSetAsync"),
            p => p.Source<ThrowingSource>().Authorize<DenyProducts>());

        var sync = await Invoke(caller, "CatchesFailedSet", null, NoArgs.Value);
        var async = await Invoke(caller, "CatchesFailedSetAsync", null, NoArgs.Value);

        // The set was handed out before its source failed, so its read authorization still decides the call.
        sync.IsSuccess.Should().BeFalse();
        async.IsSuccess.Should().BeFalse();
        sync.Problem!.Message.Should().Be("No products for you");
        async.Problem!.Message.Should().Be("No products for you");
        _recorder.Events.Should().Equal("caught", "caught");
    }

    [Fact]
    public async Task Query_set_with_async_filter_throws_and_SetAsync_works()
    {
        var caller = Caller(
            b => b.Function<SetCount, NoArgs, int>("SetCount").AsyncFunction<AsyncSetCount, NoArgs, int>("AsyncSetCount"),
            p => p.AsyncFilter<CheapAsyncFilter>());

        var sync = () => Invoke(caller, "SetCount", null, NoArgs.Value);
        var async = await Invoke(caller, "AsyncSetCount", null, NoArgs.Value);

        await sync.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("Product has asynchronous filters; use SetAsync<Product>().");
        async.Value.Value.Should().Be(2);
    }

    [Fact]
    public async Task Entity_result_is_reread_through_filters()
    {
        var caller = Caller(b => b.Function<ById, IdArgs, Product>("ById"));

        var hidden = await Invoke(caller, "ById", null, new IdArgs(Drill));
        var visible = await Invoke(caller, "ById", null, new IdArgs(Hammer));

        hidden.IsSuccess.Should().BeTrue();
        hidden.Value.Value.Should().BeNull();
        var hammer = visible.Value.Value.Should().BeOfType<Product>().Subject;
        hammer.Name.Should().Be("Hammer");
        hammer.Price.Should().Be(10);
    }

    [Fact]
    public async Task Entity_list_result_keeps_order_and_drops_hidden()
    {
        var caller = Caller(b => b.Function<ByIds, IdsArgs, IReadOnlyList<Product>>("ByIds"));

        var result = await Invoke(caller, "ByIds", null, new IdsArgs([Saw, Drill, Hammer]));

        result.Value.Value.Should().BeAssignableTo<IReadOnlyList<Product>>()
            .Which.Select(p => p.Name).Should().Equal("Saw", "Hammer");
    }

    [Fact]
    public async Task Entity_result_carries_its_concurrency_token()
    {
        using var ledger = LedgerDb.CreateSeeded();
        var services = new ServiceCollection();
        services.AddScoped(_ => ledger.NewContext());
        services.AddScoped<FirstAccount>();
        services.AddTestModel<LedgerContext>(b => b
            .Entity<Account>("Accounts", _ => { })
            .Function<FirstAccount, NoArgs, IReadOnlyList<Account>>("FirstAccount"));
        services.AddInProcessApi<LedgerContext>();
        await using var provider = services.BuildServiceProvider();
        var api = (IOperationCaller)provider.GetRequiredService<IApi<LedgerContext>>().For(User);

        var result = await api.InvokeAsync(new OperationCall(api.Model.FindOperation("FirstAccount", null)!, NoArgs.Value), Ct);

        var account = result.Value.Value.Should().BeAssignableTo<IReadOnlyList<Account>>().Which.Single();
        account.Name.Should().NotBe("In memory");
        TokenTable.Find(account).Should().Be(ConcurrencyToken.From([LedgerDb.FirstVersion]));
    }

    [Fact]
    public async Task Selected_list_result_is_projected_in_the_order_of_the_body()
    {
        var caller = Caller(b => b.Function<ByIds, IdsArgs, IReadOnlyList<Product>>("ByIds"));

        var result = await Invoke(caller, "ByIds", null, new IdsArgs([Saw, Drill, Hammer]), c => c with { Selection = WithCategory() });

        var products = result.Value.Value.Should().BeAssignableTo<IReadOnlyList<Product>>().Subject;
        products.Select(p => p.Name).Should().Equal("Saw", "Hammer");
        products.Should().OnlyContain(p => p.Category.Name == "Tools" && p.Price == 0);
    }

    [Fact]
    public async Task Selected_list_result_keeps_an_entity_returned_twice()
    {
        var caller = Caller(b => b.Function<ByIds, IdsArgs, IReadOnlyList<Product>>("ByIds"));

        var result = await Invoke(caller, "ByIds", null, new IdsArgs([Hammer, Hammer]), c => c with { Selection = WithCategory() });

        result.Value.Value.Should().BeAssignableTo<IReadOnlyList<Product>>()
            .Which.Select(p => p.Name).Should().Equal("Hammer", "Hammer");
    }

    [Fact]
    public async Task Selected_entity_result_hidden_by_the_filters_is_null()
    {
        var caller = Caller(b => b.Function<ById, IdArgs, Product>("ById"));

        var hidden = await Invoke(caller, "ById", null, new IdArgs(Drill), c => c with { Selection = WithCategory() });
        var visible = await Invoke(caller, "ById", null, new IdArgs(Hammer), c => c with { Selection = WithCategory() });

        hidden.IsSuccess.Should().BeTrue();
        hidden.Value.Value.Should().BeNull();
        visible.Value.Value.Should().BeOfType<Product>().Which.Category.Name.Should().Be("Tools");
    }

    [Fact]
    public async Task Selected_list_over_one_chunk_comes_back_complete_and_in_order()
    {
        var sql = new List<string>();
        using var shop = ShopDb.CreateSeeded(sql.Add);
        using (var context = shop.NewContext(logged: false))
        {
            // With the Hammer and the Saw, tenant 1 sees 250 products: three chunks of keys.
            context.Products.AddRange(Enumerable.Range(1, 248).Select(i => new Product { Name = $"P{i}", TenantId = 1, Price = i, CategoryId = 1 }));
            await context.SaveChangesAsync(Ct);
        }

        var caller = Caller(b => b.Function<Descending, NoArgs, IReadOnlyList<Product>>("Descending"), shop: shop);
        int[] expected;
        using (var context = shop.NewContext(logged: false))
        {
            expected = [.. context.Products.Where(p => p.TenantId == 1).Select(p => p.Id).OrderByDescending(id => id)];
        }

        sql.Clear();
        var result = await Invoke(
            caller,
            "Descending",
            null,
            NoArgs.Value,
            c => c with { Selection = ProductSelection([SalesSelections.M((Product p) => p.Id), SalesSelections.M((Product p) => p.Name)]) });

        expected.Should().HaveCount(250);
        result.Value.Value.Should().BeAssignableTo<IReadOnlyList<Product>>().Which.Select(p => p.Id).Should().Equal(expected);
        sql.Count(s => s.Contains("Products", StringComparison.Ordinal)).Should().Be(4, "the body reads once and the result is read in three chunks");
    }

    [Fact]
    public async Task Selected_result_limits_its_collections()
    {
        var caller = Caller(b => b.Function<ToolsCategory, NoArgs, Category>("Tools"));
        var selection = CategorySelection(
            [SalesSelections.M((Category c) => c.Id), SalesSelections.M((Category c) => c.Name)],
            new NavigationSelection("Products", ProductSelection([SalesSelections.M((Product p) => p.Id)])));

        var limited = await Invoke(caller, "Tools", null, NoArgs.Value, c => c with { Selection = selection, CollectionLimit = 1 });
        var whole = await Invoke(caller, "Tools", null, NoArgs.Value, c => c with { Selection = selection });

        limited.Value.Value.Should().BeOfType<Category>().Which.Products.Should().ContainSingle();
        whole.Value.Value.Should().BeOfType<Category>().Which.Products.Should().HaveCount(2);
    }

    [Fact]
    public async Task Selected_result_of_a_type_the_caller_may_not_read_fails_the_function()
    {
        var caller = Caller(b => b.Function<ByIds, IdsArgs, IReadOnlyList<Product>>("ByIds"), category: c => c.Authorize<DenyCategories>());

        var selected = await Invoke(caller, "ByIds", null, new IdsArgs([Hammer]), c => c with { Selection = WithCategory() });
        var unselected = await Invoke(caller, "ByIds", null, new IdsArgs([Hammer]));

        selected.IsSuccess.Should().BeFalse();
        selected.Problem!.Message.Should().Be("No categories for you");
        unselected.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Selected_result_without_entities_reads_nothing_and_authorizes_no_navigated_type()
    {
        var caller = Caller(
            b => b
                .Function<NoProduct, NoArgs, Product>("NoProduct")
                .Function<NoProducts, NoArgs, IReadOnlyList<Product>>("NoProducts"),
            category: c => c.Authorize<DenyCategories>());

        var none = await Invoke(caller, "NoProduct", null, NoArgs.Value, c => c with { Selection = WithCategory() });
        var empty = await Invoke(caller, "NoProducts", null, NoArgs.Value, c => c with { Selection = WithCategory() });

        none.IsSuccess.Should().BeTrue();
        none.Value.Value.Should().BeNull();
        empty.IsSuccess.Should().BeTrue();
        empty.Value.Value.Should().BeAssignableTo<IReadOnlyList<Product>>().Which.Should().BeEmpty();
    }

    [Fact]
    public async Task Negative_collection_limit_is_refused()
    {
        var caller = Caller(b => b.Function<ByIds, IdsArgs, IReadOnlyList<Product>>("ByIds"));

        var call = () => Invoke(caller, "ByIds", null, new IdsArgs([Hammer]), c => c with { Selection = WithCategory(), CollectionLimit = -1 });

        await call.Should().ThrowAsync<ArgumentOutOfRangeException>();
    }

    [Fact]
    public async Task Selected_result_reads_tokens_only_when_the_selection_does()
    {
        using var ledger = LedgerDb.CreateSeeded();
        var services = new ServiceCollection();
        services.AddScoped(_ => ledger.NewContext());
        services.AddScoped<FirstAccount>();
        services.AddTestModel<LedgerContext>(b => b
            .Entity<Account>("Accounts", _ => { })
            .Function<FirstAccount, NoArgs, IReadOnlyList<Account>>("FirstAccount"));
        services.AddInProcessApi<LedgerContext>();
        await using var provider = services.BuildServiceProvider();
        var api = (IOperationCaller)provider.GetRequiredService<IApi<LedgerContext>>().For(User);
        var call = new OperationCall(api.Model.FindOperation("FirstAccount", null)!, NoArgs.Value);

        var withTokens = await api.InvokeAsync(call with { Selection = AccountSelection(readsTokens: true) }, Ct);
        var withoutTokens = await api.InvokeAsync(call with { Selection = AccountSelection(readsTokens: false) }, Ct);

        var read = withTokens.Value.Value.Should().BeAssignableTo<IReadOnlyList<Account>>().Which.Single();
        read.Name.Should().Be("First");
        TokenTable.Find(read).Should().Be(ConcurrencyToken.From([LedgerDb.FirstVersion]));
        TokenTable.Find(withoutTokens.Value.Value.Should().BeAssignableTo<IReadOnlyList<Account>>().Which.Single()).Should().BeNull();
    }

    [Fact]
    public async Task Selection_for_a_result_that_is_not_entities_is_refused()
    {
        var caller = Caller(b => b
            .AsyncFunction<CheapFunction, PriceArgs, int>("Cheap")
            .Function<ByIds, IdsArgs, IReadOnlyList<Product>>("ByIds"));

        var onValue = () => Invoke(caller, "Cheap", null, new PriceArgs(100), c => c with { Selection = WithCategory() });
        var ofAnotherType = () => Invoke(
            caller,
            "ByIds",
            null,
            new IdsArgs([Hammer]),
            c => c with { Selection = CategorySelection([SalesSelections.M((Category c) => c.Id)]) });

        await onValue.Should().ThrowAsync<ArgumentException>();
        await ofAnotherType.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task Entity_list_over_the_cap_throws()
    {
        var caller = Caller(b => b.Function<ByIds, IdsArgs, IReadOnlyList<Product>>("ByIds"));

        var call = () => Invoke(caller, "ByIds", null, new IdsArgs([Saw, Drill, Hammer]), c => c with { ResultCap = 1 });

        await call.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("The operation ByIds returned 3 entities; at most 1 can be returned.");
    }

    [Fact]
    public async Task Lazy_list_result_is_read_no_further_than_past_the_cap()
    {
        var caller = Caller(b => b.Function<Endless, NoArgs, IEnumerable<Product>>("Endless"));

        var call = () => Invoke(caller, "Endless", null, NoArgs.Value, c => c with { ResultCap = 1 });

        await call.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("The operation Endless returned 2 entities; at most 1 can be returned.");
    }

    [Fact]
    public async Task Value_result_carrying_an_entity_is_refused_at_run_time()
    {
        // A list of IMarker is refused at build: an interface element type cannot be shown to hold no entity.
        var caller = Caller(b => b.Function<Marked, NoArgs, IMarker>("Marked"));

        var one = () => Invoke(caller, "Marked", null, NoArgs.Value);

        await one.Should().ThrowAsync<InvalidOperationException>().WithMessage(
            "The operation Marked returns IMarker, which can carry entities without their filters; "
            + "return the entity, IQueryable<T>, IReadOnlyList<T> or T[] instead.");
    }

    [Fact]
    public async Task Entity_result_is_filtered_without_the_invocation()
    {
        var caller = Caller(
            b => b.Function<ReadById, IdArgs, Product>("ReadById"),
            p => p.Filter<RelaxedInsideOperation>(),
            tenantFilter: false);

        var result = await Invoke(caller, "ReadById", null, new IdArgs(Drill));

        result.IsSuccess.Should().BeTrue();
        result.Value.Value.Should().BeNull();
        _recorder.Events.Should().Equal("relaxed ReadById", "read Drill", "relaxed none");
    }

    [Fact]
    public async Task Entity_list_result_is_filtered_without_the_invocation()
    {
        var caller = Caller(
            b => b.Function<ReadAll, NoArgs, IReadOnlyList<Product>>("ReadAll"),
            p => p.Filter<RelaxedInsideOperation>(),
            tenantFilter: false);

        var result = await Invoke(caller, "ReadAll", null, NoArgs.Value);

        result.Value.Value.Should().BeAssignableTo<IReadOnlyList<Product>>()
            .Which.Select(p => p.Name).Should().Equal("Hammer", "Saw");
        _recorder.Events.Should().Equal("relaxed ReadAll", "read 3", "relaxed none");
    }

    [Fact]
    public async Task Collection_function_reads_its_collection_untracked()
    {
        var caller = Caller(b => b.AsyncCollectionFunction<TrackedAfterReading, Product, NoArgs, int>("Tracked"));

        var root = await Invoke(caller, "Tracked", typeof(Product), NoArgs.Value);
        var queried = await Invoke(
            caller,
            "Tracked",
            typeof(Product),
            NoArgs.Value,
            c => c with { Collection = caller.Query<Product>().Where(p => p.Price > 0) });

        root.Value.Value.Should().Be(0);
        queried.Value.Value.Should().Be(0);
    }

    [Fact]
    public async Task Collection_call_with_a_path_and_no_collection_is_refused()
    {
        var caller = Caller(b => b.CollectionFunction<CountProducts, Product, NoArgs, int>("Count"));

        var call = () => Invoke(
            caller,
            "Count",
            typeof(Product),
            NoArgs.Value,
            c => c with { Path = [new NavigationHop(typeof(Category), "Products")] });

        await call.Should().ThrowAsync<ArgumentException>()
            .WithMessage("A collection-bound call addresses its collection through Collection, not Path.");
    }

    [Fact]
    public async Task Bound_function_locates_through_filters_with_Read()
    {
        var caller = Caller(
            b => b.BoundFunction<ProductName, Product, NoArgs, string>("Name"),
            p => p.Filter<InvocationRecordingFilter>());

        var hidden = await Invoke(caller, "Name", typeof(Product), NoArgs.Value, c => c with { Key = Drill });
        _recorder.Events.Clear();
        var visible = await Invoke(caller, "Name", typeof(Product), NoArgs.Value, c => c with { Key = Hammer });

        hidden.Problem!.Kind.Should().Be(ProblemKind.NotFound);
        hidden.Problem.Message.Should().Be($"There is no Products with key {Drill}.");
        visible.Value.Value.Should().Be("Hammer");
        _recorder.Events.Should().Contain("filter Read Name");
    }

    [Fact]
    public async Task Async_bound_function_gets_the_located_entity_untracked()
    {
        var caller = Caller(b => b.AsyncBoundFunction<AsyncProductName, Product, NoArgs, string>("Name"));

        var result = await Invoke(caller, "Name", typeof(Product), NoArgs.Value, c => c with { Key = Hammer });

        result.Value.Value.Should().Be("Hammer untracked");
    }

    [Fact]
    public async Task Bound_type_authorizers_run_with_Read()
    {
        var caller = Caller(
            b => b.BoundFunction<ProductName, Product, NoArgs, string>("Name"),
            p => p.Authorize<DenyProducts>());

        var result = await Invoke(caller, "Name", typeof(Product), NoArgs.Value, c => c with { Key = Hammer });

        result.Problem!.Message.Should().Be("No products for you");
        _recorder.Events.Should().NotContain("Name ran");
    }

    [Fact]
    public async Task Failed_read_through_Api_fails_the_function_when_the_body_reads_its_value()
    {
        var caller = Caller(b => b.AsyncFunction<CheapFunction, PriceArgs, int>("Cheap"), p => p.Authorize<DenyProducts>());

        var result = await Invoke(caller, "Cheap", null, new PriceArgs(100));

        result.IsSuccess.Should().BeFalse();
        result.Problem!.Message.Should().Be("No products for you");
        _recorder.Events.Should().Equal("Cheap ran");
    }

    [Fact]
    public async Task Failed_read_through_Api_fails_the_function_when_the_body_ignores_it()
    {
        var caller = Caller(b => b.AsyncFunction<IgnoresFailedRead, NoArgs, int>("Ignores"), p => p.Authorize<DenyProducts>());

        var result = await Invoke(caller, "Ignores", null, NoArgs.Value);

        result.IsSuccess.Should().BeFalse();
        result.Problem!.Message.Should().Be("No products for you");
        _recorder.Events.Should().Equal("Ignores returned -1");
    }

    [Fact]
    public async Task Swallowed_exception_is_logged_at_debug()
    {
        var caller = Caller(b => b.AsyncFunction<ThrowsOnFailedRead, NoArgs, int>("Throws"), p => p.Authorize<DenyProducts>());

        var result = await Invoke(caller, "Throws", null, NoArgs.Value);

        result.Problem!.Message.Should().Be("No products for you", "the failed read is the function's answer");
        var entry = _logs.Entries.Should().ContainSingle(e => e.EventId.Id == 5).Which;
        entry.Level.Should().Be(LogLevel.Debug);
        entry.Message.Should().Be("An exception after a failed read in function Throws was replaced by the read's problem.");
        entry.Exception.Should().BeOfType<InvalidOperationException>();
    }

    [Fact]
    public async Task Operation_authorizer_runs_with_Invoke()
    {
        var allowed = await Invoke(
            Caller(b => b.AsyncFunction<CheapFunction, PriceArgs, int>("Cheap", o => o.Authorize<RecordingCheapAuthorizer>())),
            "Cheap",
            null,
            new PriceArgs(100));
        var denied = await Invoke(
            Caller(b => b.AsyncFunction<CheapFunction, PriceArgs, int>("Cheap", o => o.Authorize<DenyCheap>())),
            "Cheap",
            null,
            new PriceArgs(100));

        allowed.Value.Value.Should().Be(1);
        _recorder.Operations.Should().Equal(Operation.Invoke);
        _recorder.Events.Should().Equal("authorize CheapFunction Cheap", "Cheap ran");
        denied.Problem!.Message.Should().Be("Not cheap");
        _recorder.Events.Should().HaveCount(2);
    }

    [Fact]
    public async Task Collection_function_gets_the_filtered_set()
    {
        var caller = Caller(b => b
            .CollectionFunction<CountProducts, Product, NoArgs, int>("Count")
            .AsyncCollectionFunction<AsyncCountProducts, Product, NoArgs, int>("CountAsync"));

        var whole = await Invoke(caller, "Count", typeof(Product), NoArgs.Value);
        var narrowed = await Invoke(
            caller,
            "CountAsync",
            typeof(Product),
            NoArgs.Value,
            c => c with { Collection = caller.Query<Product>().Where(p => p.Price > 15) });

        whole.Value.Value.Should().Be(2);
        narrowed.Value.Value.Should().Be(1);
    }

    [Fact]
    public async Task Context_used_after_return_throws()
    {
        var caller = Caller(b => b.Function<Leaky, NoArgs, int>("Leaky"));
        await Invoke(caller, "Leaky", null, NoArgs.Value);
        var context = Leaky.Captured!;

        const string Message = "The context of operation Leaky can no longer be used: the operation has returned.";
        context.Invoking(c => c.Api).Should().Throw<InvalidOperationException>().WithMessage(Message);
        context.Invoking(c => c.Query).Should().Throw<InvalidOperationException>().WithMessage(Message);
        context.Invoking(c => c.User).Should().Throw<InvalidOperationException>().WithMessage(Message);
        context.Invoking(c => c.Invocation).Should().Throw<InvalidOperationException>().WithMessage(Message);
        Leaky.CapturedQuery!.Invoking(q => q.Set<Product>()).Should().Throw<InvalidOperationException>().WithMessage(Message);
        await Leaky.CapturedApi!.Invoking(a => a.Query<Product>().CountAsync(Ct)).Should().ThrowAsync<InvalidOperationException>()
            .WithMessage(Message);
    }

    [Fact]
    public async Task Function_runs_in_one_outer_operation()
    {
        var caller = Caller(b => b.AsyncFunction<CheapFunction, PriceArgs, int>("Cheap"));
        CountingTenantContext.Applied = 0;

        await Invoke(caller, "Cheap", null, new PriceArgs(100));

        CountingTenantContext.Applied.Should().Be(1);
    }

    [Fact]
    public void Function_context_has_no_db() => typeof(FunctionContext).GetProperty("Db").Should().BeNull();

    [Fact]
    public void Action_context_api_is_the_same_object_through_the_function_context()
    {
        var api = new FakeActionApi();
        var context = new ActionContext(new OperationState(User, new Invocation(typeof(Leaky), "Leaky")) { Api = api });

        ((FunctionContext)context).Api.Should().BeSameAs(api);
        context.Api.Should().BeSameAs(api);
    }

    private static Task<ApiResult<OperationOutcome>> Invoke(
        ApiCaller<ShopContext> caller,
        string name,
        Type? boundType,
        object args,
        Func<OperationCall, OperationCall>? configure = null)
    {
        var api = (IOperationCaller)caller;
        var call = new OperationCall(api.Model.FindOperation(name, boundType)!, args);
        return api.InvokeAsync(configure is null ? call : configure(call), Ct);
    }

    private static EntitySelection ProductSelection(LambdaExpression[] members, params NavigationSelection[] navigations)
        => new(SalesSelections.Create(() => new Product()), members, navigations);

    private static EntitySelection CategorySelection(LambdaExpression[] members, params NavigationSelection[] navigations)
        => new(SalesSelections.Create(() => new Category()), members, navigations);

    private static EntitySelection AccountSelection(bool readsTokens)
        => new(
            SalesSelections.Create(() => new Account()),
            [SalesSelections.M((Account a) => a.Id), SalesSelections.M((Account a) => a.Name)],
            [],
            readsTokens);

    // Id, Name and Category { Id, Name } of a product.
    private static EntitySelection WithCategory()
        => ProductSelection(
            [SalesSelections.M((Product p) => p.Id), SalesSelections.M((Product p) => p.Name)],
            new NavigationSelection(
                "Category",
                CategorySelection([SalesSelections.M((Category c) => c.Id), SalesSelections.M((Category c) => c.Name)])));

    private ApiCaller<ShopContext> Caller(
        Action<ApiModelBuilder> operations,
        Action<EntityBuilder<Product>>? product = null,
        bool tenantFilter = true,
        Action<EntityBuilder<Category>>? category = null,
        ShopDb? shop = null)
    {
        var builder = ApiModelBuilder.For<ShopContext>()
            .Entity<Category>("Categories", c => category?.Invoke(c))
            .Entity<Product>("Products", p =>
            {
                if (tenantFilter)
                {
                    p.BaseFilter<ITenantOwned, TenantFilter>();
                }

                product?.Invoke(p);
            })
            .Reference<Product, Category>("Category", p => p.Category)
            .Collection<Category, Product>("Products", c => c.Products)
            .CallerContext<ShopTenant, CountingTenantContext>();
        operations(builder);
        var model = builder.Build();

        var services = new ServiceCollection();
        services.AddLogging(b => b.AddProvider(_logs).SetMinimumLevel(LogLevel.Debug));
        services.AddScoped(_ => (shop ?? _shop).NewContext());
        services.AddScoped<MutableTenant>();
        services.AddScoped<ICurrentTenant>(sp => sp.GetRequiredService<MutableTenant>());
        services.AddScoped<CountingTenantContext>();
        services.AddScoped<TenantFilter>();
        services.AddScoped<CheapAsyncFilter>();
        services.AddScoped<DenyProducts>();
        services.AddScoped<InvocationRecordingFilter>();
        services.AddScoped<RecordingCheapAuthorizer>();
        services.AddScoped<DenyCheap>();
        services.AddScoped<CheapFunction>();
        services.AddScoped<IgnoresFailedRead>();
        services.AddScoped<ThrowsOnFailedRead>();
        services.AddScoped<SetCount>();
        services.AddScoped<AsyncSetCount>();
        services.AddScoped<ThrowingSource>();
        services.AddScoped<CatchesFailedSet>();
        services.AddScoped<CatchesFailedSetAsync>();
        services.AddScoped<ById>();
        services.AddScoped<ByIds>();
        services.AddScoped<ProductName>();
        services.AddScoped<AsyncProductName>();
        services.AddScoped<CountProducts>();
        services.AddScoped<AsyncCountProducts>();
        services.AddScoped<TrackedAfterReading>();
        services.AddScoped<Leaky>();
        services.AddScoped<Endless>();
        services.AddScoped<Marked>();
        services.AddScoped<ReadById>();
        services.AddScoped<ReadAll>();
        services.AddScoped<RelaxedInsideOperation>();
        services.AddScoped<Descending>();
        services.AddScoped<NoProduct>();
        services.AddScoped<NoProducts>();
        services.AddScoped<ToolsCategory>();
        services.AddScoped<DenyCategories>();
        services.AddSingleton(_recorder);
        services.AddTestModel<ShopContext>(model);
        services.AddInProcessApi<ShopContext>();
        var provider = services.BuildServiceProvider();
        _providers.Add(provider);
        return provider.GetRequiredService<IApi<ShopContext>>().For(User).With(new ShopTenant(1));
    }

    private sealed record ShopTenant(int Id);

    private sealed record PriceArgs(double MaxPrice);

    private sealed record IdArgs(int Id);

    private sealed record IdsArgs(IReadOnlyList<int> Ids);

    private sealed class MutableTenant : ICurrentTenant
    {
        public int Id { get; set; }
    }

    private sealed class CountingTenantContext(MutableTenant tenant) : ICallerContext<ShopTenant>
    {
        public static int Applied { get; set; }

        public ValueTask Apply(ShopTenant value, CancellationToken cancellationToken)
        {
            Applied++;
            tenant.Id = value.Id;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class CheapFunction(Recorder recorder) : IAsyncFunction<PriceArgs, int>
    {
        public async ValueTask<int> InvokeAsync(PriceArgs args, FunctionContext context, CancellationToken cancellationToken)
        {
            recorder.Events.Add("Cheap ran");
            var count = await context.Api.Query<Product>()
                .Where(p => !p.Discontinued && p.Price <= args.MaxPrice)
                .CountAsync(cancellationToken);
            return count.Value;
        }
    }

    private sealed class IgnoresFailedRead(Recorder recorder) : IAsyncFunction<NoArgs, int>
    {
        public async ValueTask<int> InvokeAsync(NoArgs args, FunctionContext context, CancellationToken cancellationToken)
        {
            var count = await context.Api.Query<Product>().CountAsync(cancellationToken);
            var value = count.IsSuccess ? count.Value : -1;
            recorder.Events.Add($"Ignores returned {value}");
            return value;
        }
    }

    private sealed class ThrowsOnFailedRead : IAsyncFunction<NoArgs, int>
    {
        public async ValueTask<int> InvokeAsync(NoArgs args, FunctionContext context, CancellationToken cancellationToken)
        {
            var count = await context.Api.Query<Product>().CountAsync(cancellationToken);
            return count.Value;
        }
    }

    private sealed class SetCount(Recorder recorder) : IFunction<NoArgs, int>
    {
        public int Invoke(NoArgs args, FunctionContext context)
        {
            recorder.Events.Add("SetCount ran");
            return context.Query.Set<Product>().Count();
        }
    }

    private sealed class ThrowingSource : IQuerySource<Product>
    {
        public IQueryable<Product> Source(ReadContext context) => throw new InvalidOperationException("The source failed.");
    }

    private sealed class CatchesFailedSet(Recorder recorder) : IFunction<NoArgs, int>
    {
        public int Invoke(NoArgs args, FunctionContext context)
        {
            try
            {
                return context.Query.Set<Product>().Count();
            }
            catch (InvalidOperationException)
            {
                recorder.Events.Add("caught");
                return -1;
            }
        }
    }

    private sealed class CatchesFailedSetAsync(Recorder recorder) : IAsyncFunction<NoArgs, int>
    {
        public async ValueTask<int> InvokeAsync(NoArgs args, FunctionContext context, CancellationToken cancellationToken)
        {
            try
            {
                return await (await context.Query.SetAsync<Product>(cancellationToken)).CountAsync(cancellationToken);
            }
            catch (InvalidOperationException)
            {
                recorder.Events.Add("caught");
                return -1;
            }
        }
    }

    private sealed class AsyncSetCount : IAsyncFunction<NoArgs, int>
    {
        public async ValueTask<int> InvokeAsync(NoArgs args, FunctionContext context, CancellationToken cancellationToken)
            => await (await context.Query.SetAsync<Product>(cancellationToken)).CountAsync(cancellationToken);
    }

    private sealed class ById : IFunction<IdArgs, Product>
    {
        public Product Invoke(IdArgs args, FunctionContext context) => new() { Id = args.Id, Name = "In memory", Price = 99 };
    }

    private sealed class ByIds : IFunction<IdsArgs, IReadOnlyList<Product>>
    {
        public IReadOnlyList<Product> Invoke(IdsArgs args, FunctionContext context)
            => [.. args.Ids.Select(id => new Product { Id = id, Name = "In memory" })];
    }

    private sealed class ProductName(Recorder recorder) : IBoundFunction<Product, NoArgs, string>
    {
        public string Invoke(Product entity, NoArgs args, FunctionContext context)
        {
            recorder.Events.Add("Name ran");
            return entity.Name;
        }
    }

    private sealed class AsyncProductName(ShopContext db) : IAsyncBoundFunction<Product, NoArgs, string>
    {
        public async ValueTask<string> InvokeAsync(Product entity, NoArgs args, FunctionContext context, CancellationToken cancellationToken)
        {
            await Task.Yield();
            return entity.Name + (db.Entry(entity).State == EntityState.Detached ? " untracked" : " tracked");
        }
    }

    private sealed class CountProducts : ICollectionFunction<Product, NoArgs, int>
    {
        public int Invoke(IQueryable<Product> entities, NoArgs args, FunctionContext context) => entities.Count();
    }

    private sealed class AsyncCountProducts : IAsyncCollectionFunction<Product, NoArgs, int>
    {
        public async ValueTask<int> InvokeAsync(
            IQueryable<Product> entities,
            NoArgs args,
            FunctionContext context,
            CancellationToken cancellationToken)
            => await entities.CountAsync(cancellationToken);
    }

    /// <summary>
    /// Reads its collection and counts what the operation's context tracks afterwards.
    /// </summary>
    private sealed class TrackedAfterReading(ShopContext db) : IAsyncCollectionFunction<Product, NoArgs, int>
    {
        public async ValueTask<int> InvokeAsync(
            IQueryable<Product> entities,
            NoArgs args,
            FunctionContext context,
            CancellationToken cancellationToken)
        {
            await entities.ToListAsync(cancellationToken);
            return db.ChangeTracker.Entries().Count();
        }
    }

    private sealed class MarkedProduct : Product, IMarker;

    private sealed class Endless : IFunction<NoArgs, IEnumerable<Product>>
    {
        public IEnumerable<Product> Invoke(NoArgs args, FunctionContext context)
        {
            for (var id = 1; ; id++)
            {
                yield return new Product { Id = id };
            }
        }
    }

    private sealed class Marked : IFunction<NoArgs, IMarker>
    {
        public IMarker Invoke(NoArgs args, FunctionContext context) => new MarkedProduct { Id = Hammer };
    }

    private sealed class ReadById(Recorder recorder) : IFunction<IdArgs, Product>
    {
        public Product Invoke(IdArgs args, FunctionContext context)
        {
            var product = context.Query.Set<Product>().Single(p => p.Id == args.Id);
            recorder.Events.Add($"read {product.Name}");
            return product;
        }
    }

    private sealed class ReadAll(Recorder recorder) : IFunction<NoArgs, IReadOnlyList<Product>>
    {
        public IReadOnlyList<Product> Invoke(NoArgs args, FunctionContext context)
        {
            var products = context.Query.Set<Product>().OrderBy(p => p.Id).ToList();
            recorder.Events.Add($"read {products.Count}");
            return products;
        }
    }

    private sealed class RelaxedInsideOperation(Recorder recorder) : IFilter<Product>
    {
        public Expression<Func<Product, bool>> Filter(ReadContext context)
        {
            recorder.Events.Add($"relaxed {context.Invocation?.Name ?? "none"}");
            return context.Invocation is not null ? p => true : p => p.Id != Drill;
        }
    }

    private sealed class Descending : IFunction<NoArgs, IReadOnlyList<Product>>
    {
        public IReadOnlyList<Product> Invoke(NoArgs args, FunctionContext context)
            => [.. context.Query.Set<Product>().OrderByDescending(p => p.Id)];
    }

    private sealed class NoProduct : IFunction<NoArgs, Product>
    {
        public Product Invoke(NoArgs args, FunctionContext context) => null!;
    }

    private sealed class NoProducts : IFunction<NoArgs, IReadOnlyList<Product>>
    {
        public IReadOnlyList<Product> Invoke(NoArgs args, FunctionContext context) => [];
    }

    private sealed class ToolsCategory : IFunction<NoArgs, Category>
    {
        public Category Invoke(NoArgs args, FunctionContext context) => new() { Id = 1, Name = "In memory" };
    }

    private sealed class DenyCategories : IAuthorize<Category>
    {
        public ValueTask<HookResult> Authorize(AuthorizeContext context)
            => context.Operation == Operation.Read
                ? HookResult.Reject(ProblemKind.Forbidden, "No categories for you")
                : HookResult.Continue;
    }

    private sealed class FirstAccount : IFunction<NoArgs, IReadOnlyList<Account>>
    {
        public IReadOnlyList<Account> Invoke(NoArgs args, FunctionContext context) => [new Account { Id = 1, Name = "In memory" }];
    }

    private sealed class Leaky : IFunction<NoArgs, int>
    {
        public static FunctionContext? Captured { get; private set; }

        public static IApiQuery? CapturedQuery { get; private set; }

        public static IFunctionApi? CapturedApi { get; private set; }

        public int Invoke(NoArgs args, FunctionContext context)
        {
            Captured = context;
            CapturedQuery = context.Query;
            CapturedApi = context.Api;
            return 0;
        }
    }

    private sealed class InvocationRecordingFilter(Recorder recorder) : IFilter<Product>
    {
        public Expression<Func<Product, bool>> Filter(ReadContext context)
        {
            recorder.Events.Add($"filter {context.Operation} {context.Invocation?.Name}");
            return p => true;
        }
    }

    private sealed class RecordingCheapAuthorizer(Recorder recorder) : IAuthorize<CheapFunction>
    {
        public ValueTask<HookResult> Authorize(AuthorizeContext context)
        {
            recorder.Operations.Add(context.Operation);
            recorder.Events.Add($"authorize {context.EntityType.Name} {context.Invocation?.Name}");
            return HookResult.Continue;
        }
    }

    private sealed class DenyCheap : IAuthorize<CheapFunction>
    {
        public ValueTask<HookResult> Authorize(AuthorizeContext context) => HookResult.Reject(ProblemKind.Forbidden, "Not cheap");
    }

    private sealed class FakeActionApi : IActionApi
    {
        public ApiQuery<T> Query<T>()
            where T : class
            => throw new NotSupportedException();

        public Task<ApiResult<T>> InsertAsync<T>(T item, CancellationToken cancellationToken = default)
            where T : class
            => throw new NotSupportedException();

        public Task<ApiResult<Versioned<T>>> UpdateAsync<T>(
            object key,
            Action<Changes<T>> changes,
            ConcurrencyToken? expected = null,
            CancellationToken cancellationToken = default)
            where T : class
            => throw new NotSupportedException();

        public Task<ApiResult<Versioned<T>>> ReplaceAsync<T>(T item, ConcurrencyToken? expected = null, CancellationToken cancellationToken = default)
            where T : class
            => throw new NotSupportedException();

        public Task<ApiResult> DeleteAsync<T>(object key, ConcurrencyToken? expected = null, CancellationToken cancellationToken = default)
            where T : class
            => throw new NotSupportedException();
    }
}
