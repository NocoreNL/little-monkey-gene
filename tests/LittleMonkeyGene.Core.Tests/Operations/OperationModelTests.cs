using LittleMonkeyGene.Core.Tests.Shop;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.Core.Tests.Operations;

public sealed class OperationModelTests
{
    [Fact]
    public void Registered_operations_are_found_by_name_and_binding()
    {
        var model = Builder()
            .Function<Cheap, NoArgs, int>("Cheap")
            .BoundAction<Discontinue, Product, NoArgs, NoResult>("Discontinue")
            .CollectionFunction<Count, Product, NoArgs, int>("Count")
            .Build();

        var discontinue = model.FindOperation("Discontinue", typeof(Product));
        discontinue.Should().NotBeNull();
        discontinue!.Kind.Should().Be(OperationKind.Action);
        discontinue.Binding.Should().Be(BindingKind.Entity);
        discontinue.BoundType.Should().Be(typeof(Product));
        discontinue.OperationType.Should().Be(typeof(Discontinue));
        model.FindOperation("Discontinue", null).Should().BeNull();
        model.FindOperation("Cheap", null)!.Binding.Should().Be(BindingKind.Unbound);
        model.FindOperation("Count", typeof(Product))!.Binding.Should().Be(BindingKind.Collection);
        model.Operations.Should().HaveCount(3);
    }

    [Fact]
    public void Result_shapes_are_classified()
    {
        var model = Builder()
            .Function<Op<IQueryable<Product>>, NoArgs, IQueryable<Product>>("Query")
            .Function<Op<Product>, NoArgs, Product>("Entity")
            .Function<Op<IReadOnlyList<Product>>, NoArgs, IReadOnlyList<Product>>("List")
            .Function<Op<Product[]>, NoArgs, Product[]>("Array")
            .Function<Op<int>, NoArgs, int>("Int")
            .Function<Op<string>, NoArgs, string>("String")
            .Function<Op<Summary>, NoArgs, Summary>("Record")
            .Action<ActionOp, NoArgs, NoResult>("Nothing")
            .Build();

        Shape(model, "Query").Should().Be(ResultShape.Query);
        model.FindOperation("Query", null)!.ResultEntityType.Should().Be(typeof(Product));
        Shape(model, "Entity").Should().Be(ResultShape.Entity);
        Shape(model, "List").Should().Be(ResultShape.EntityList);
        Shape(model, "Array").Should().Be(ResultShape.EntityList);
        Shape(model, "Int").Should().Be(ResultShape.Value);
        Shape(model, "String").Should().Be(ResultShape.Value);
        Shape(model, "Record").Should().Be(ResultShape.Value);
        model.FindOperation("Record", null)!.ResultEntityType.Should().BeNull();
        Shape(model, "Nothing").Should().Be(ResultShape.None);
    }

    [Fact]
    public void Classification_starts_over_each_time()
    {
        var model = Builder().Function<Op<Product>, NoArgs, Product>("Entity").Build();
        var operation = model.FindOperation("Entity", null)!;

        operation.Classify(new HashSet<Type>());

        operation.Shape.Should().Be(ResultShape.Value);
        operation.ResultEntityType.Should().BeNull();
    }

    [Fact]
    public void Value_results_that_can_carry_entities_are_refused()
    {
        Refused<ICollection<Product>>("ICollection<Product>");
        Refused<IList<Product>>("IList<Product>");
        Refused<IReadOnlyCollection<Product>>("IReadOnlyCollection<Product>");
        Refused<HashSet<Product>>("HashSet<Product>");
        Refused<Dictionary<int, Product>>("Dictionary<Int32, Product>");
        Refused<object>("Object");
        Refused<ITenantOwned>("ITenantOwned");
        Refused<SpecialProduct>("SpecialProduct");
        Refused<Holder>("Holder");
        Refused<ListHolder>("ListHolder");
        Refused<Page>("Page");
        Refused<Outer>("Outer");
        Refused<IEnumerable<Holder>>("IEnumerable<Holder>");
    }

    [Fact]
    public void Query_result_over_a_type_that_is_not_an_exposed_entity_is_refused()
    {
        QueryRefused<IQueryable<int>>("IQueryable<Int32>");
        QueryRefused<IQueryable<Summary>>("IQueryable<Summary>");
        QueryRefused<IQueryable<SpecialProduct>>("IQueryable<SpecialProduct>");
        QueryRefused<IQueryable<ITenantOwned>>("IQueryable<ITenantOwned>");
    }

    [Fact]
    public void Entity_collection_results_the_typed_method_can_return_are_accepted()
    {
        var model = Builder()
            .Function<Op<IReadOnlyList<Product>>, NoArgs, IReadOnlyList<Product>>("ReadOnlyList")
            .Function<Op<List<Product>>, NoArgs, List<Product>>("List")
            .Function<Op<IEnumerable<Product>>, NoArgs, IEnumerable<Product>>("Enumerable")
            .Function<Op<Product[]>, NoArgs, Product[]>("Array")
            .Build();

        model.Operations.Should().AllSatisfy(o => o.Shape.Should().Be(ResultShape.EntityList));
    }

    [Fact]
    public void Member_types_that_cannot_be_inspected_are_refused_with_their_own_message()
    {
        Opaque<IReadOnlyList<IDisposable>>("IReadOnlyList<IDisposable>", "IDisposable");
        Opaque<WithInterface>("WithInterface", "IDisposable");
    }

    [Fact]
    public void Result_checked_at_compile_time_skips_the_nested_scan()
    {
        var model = Builder()
            .Function<Op<WithInterface>, NoArgs, WithInterface>("Resource", o => o.ResultCheckedAtCompileTime())
            .Function<Op<IReadOnlyList<IDisposable>>, NoArgs, IReadOnlyList<IDisposable>>("Resources", o => o.ResultCheckedAtCompileTime())
            .Build();

        model.FindOperation("Resource", null)!.ResultCheckedAtCompileTime.Should().BeTrue();
        model.Operations.Should().HaveCount(2);
    }

    [Fact]
    public void Result_checked_at_compile_time_still_refuses_entity_members()
    {
        Builder().Function<Op<Holder>, NoArgs, Holder>("Leak", o => o.ResultCheckedAtCompileTime())
            .Invoking(b => b.Build()).Should().Throw<InvalidOperationException>()
            .Which.Message.Should().Contain("The operation Leak returns Holder, which can carry entities without their filters");
    }

    [Fact]
    public void Value_results_without_entities_are_accepted()
    {
        var model = Builder()
            .Function<Op<IReadOnlyList<string>>, NoArgs, IReadOnlyList<string>>("Names")
            .Function<Op<int?>, NoArgs, int?>("Maybe")
            .Function<Op<Summary[]>, NoArgs, Summary[]>("Summaries")
            .Function<Op<Dictionary<string, decimal>>, NoArgs, Dictionary<string, decimal>>("Totals")
            .Function<Op<Report>, NoArgs, Report>("Report")
            .Function<Op<List<Summary>>, NoArgs, List<Summary>>("SummaryList")
            .Build();

        model.Operations.Should().HaveCount(6);
    }

    [Fact]
    public void Two_operations_with_the_same_name_and_binding_are_refused()
    {
        var builder = Builder()
            .BoundAction<Discontinue, Product, NoArgs, NoResult>("Discontinue")
            .BoundAction<Discontinue, Product, NoArgs, NoResult>("Discontinue");

        builder.Invoking(b => b.Build()).Should().Throw<InvalidOperationException>()
            .Which.Message.Should().Contain("Discontinue").And.Contain("Product");
    }

    [Fact]
    public void Same_name_on_two_bindings_is_allowed()
    {
        var model = Builder()
            .BoundAction<Discontinue, Product, NoArgs, NoResult>("Cancel")
            .BoundAction<CancelCategory, Category, NoArgs, NoResult>("Cancel")
            .Build();

        model.FindOperation("Cancel", typeof(Product)).Should().NotBeNull();
        model.FindOperation("Cancel", typeof(Category))!.OperationType.Should().Be(typeof(CancelCategory));
    }

    [Fact]
    public void Action_returning_a_query_is_refused()
    {
        var builder = Builder().Action<QueryAction, NoArgs, IQueryable<Product>>("Browse");

        builder.Invoking(b => b.Build()).Should().Throw<InvalidOperationException>().Which.Message.Should().Contain("Browse");
    }

    [Fact]
    public void Function_returning_NoResult_is_refused()
    {
        var builder = Builder().Function<Op<NoResult>, NoArgs, NoResult>("Nothing");

        builder.Invoking(b => b.Build()).Should().Throw<InvalidOperationException>().Which.Message.Should().Contain("Nothing");
    }

    [Fact]
    public void Bound_type_without_a_set_is_refused()
    {
        var builder = Builder().BoundAction<TenantAction, ITenantOwned, NoArgs, NoResult>("Touch");

        builder.Invoking(b => b.Build()).Should().Throw<InvalidOperationException>().Which.Message.Should().Contain("Touch");
    }

    [Fact]
    public async Task Authorizer_rejection_wins_and_runs_with_the_invoke_operation()
    {
        using var db = ShopDb.CreateSeeded();
        using var context = db.NewContext();
        var model = Builder()
            .Function<Cheap, NoArgs, int>("Cheap", o => o.Authorize<Allow>().Authorize<Deny>())
            .Build();
        var binding = model.FindOperation("Cheap", null)!;
        var services = new ServiceCollection()
            .AddScoped<Allow>().AddScoped<Deny>().BuildServiceProvider();
        var scope = new OperationScope(services, context, new System.Security.Claims.ClaimsPrincipal())
        {
            Invocation = new Invocation(typeof(Cheap), "Cheap"),
        };

        var problem = await binding.AuthorizeAsync(scope, TestContext.Current.CancellationToken);

        binding.HasAuthorizers.Should().BeTrue();
        problem.Should().NotBeNull();
        problem!.Message.Should().Be("operation Invoke Cheap ok");
    }

    private static ApiModelBuilder Builder() => new ApiModelBuilder()
        .Entity<Product>("Products", _ => { })
        .Entity<Category>("Categories", _ => { });

    private static ResultShape Shape(ApiModel model, string name) => model.FindOperation(name, null)!.Shape;

    private static void Refused<TResult>(string typeName)
        => Builder().Function<Op<TResult>, NoArgs, TResult>("Leak")
            .Invoking(b => b.Build()).Should().Throw<InvalidOperationException>()
            .Which.Message.Should().Contain(
                $"The operation Leak returns {typeName}, which can carry entities without their filters; "
                + "return the entity, IQueryable<T>, IReadOnlyList<T> or T[] instead");

    private static void QueryRefused<TResult>(string typeName)
        => Builder().Function<Op<TResult>, NoArgs, TResult>("Browse")
            .Invoking(b => b.Build()).Should().Throw<InvalidOperationException>()
            .Which.Message.Should().Be(
                $"The API model is not valid: operation 'Browse' (unbound) returns {typeName}; a query result must be over an exposed entity type.");

    private static void Opaque<TResult>(string typeName, string memberType)
        => Builder().Function<Op<TResult>, NoArgs, TResult>("Opaque")
            .Invoking(b => b.Build()).Should().Throw<InvalidOperationException>()
            .Which.Message.Should().Contain(
                $"The operation Opaque returns {typeName}, whose member type {memberType} cannot be inspected in this build; "
                + "register the operation through the generated code, or return a type without nested records");

    private sealed record Summary(int Count);

    private sealed record WithInterface(int Count, IDisposable Resource);

    private sealed record Holder(int Count, Product Product);

    private sealed record ListHolder(string Name, List<Product> Products);

    private sealed class SpecialProduct : Product;

    private sealed record Outer(string Name, Holder Inner);

    private sealed record Report(string Title, Summary Summary, IReadOnlyList<int> Counts);

    private sealed class Page : IEnumerable<int>
    {
        public Product? Extra { get; init; }

        public IEnumerator<int> GetEnumerator() => Enumerable.Empty<int>().GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class Cheap : IFunction<NoArgs, int>
    {
        public int Invoke(NoArgs args, FunctionContext context) => 1;
    }

    private sealed class Op<TResult> : IFunction<NoArgs, TResult>
    {
        public TResult Invoke(NoArgs args, FunctionContext context) => throw new NotSupportedException();
    }

    private sealed class ActionOp : IAction<NoArgs, NoResult>
    {
        public ValueTask<ApiResult<NoResult>> InvokeAsync(NoArgs args, ActionContext context, CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }

    private sealed class QueryAction : IAction<NoArgs, IQueryable<Product>>
    {
        public ValueTask<ApiResult<IQueryable<Product>>> InvokeAsync(NoArgs args, ActionContext context, CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }

    private sealed class TenantAction : IBoundAction<ITenantOwned, NoArgs, NoResult>
    {
        public ValueTask<ApiResult<NoResult>> InvokeAsync(ITenantOwned entity, NoArgs args, ActionContext context, CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }

    private sealed class Discontinue : IBoundAction<Product, NoArgs, NoResult>
    {
        public ValueTask<ApiResult<NoResult>> InvokeAsync(Product entity, NoArgs args, ActionContext context, CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }

    private sealed class CancelCategory : IBoundAction<Category, NoArgs, NoResult>
    {
        public ValueTask<ApiResult<NoResult>> InvokeAsync(Category entity, NoArgs args, ActionContext context, CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }

    private sealed class Count : ICollectionFunction<Product, NoArgs, int>
    {
        public int Invoke(IQueryable<Product> entities, NoArgs args, FunctionContext context) => entities.Count();
    }

    private sealed class Allow : IAuthorize<Cheap>
    {
        public ValueTask<HookResult> Authorize(AuthorizeContext context) => ValueTask.FromResult(HookResult.Continue);
    }

    private sealed class Deny : IAuthorize<Cheap>
    {
        public ValueTask<HookResult> Authorize(AuthorizeContext context)
            => ValueTask.FromResult(HookResult.Reject(
                ProblemKind.Forbidden,
                $"operation {context.Operation} {context.Invocation!.Name} {(context.EntityType == typeof(Cheap) ? "ok" : "wrong")}"));
    }
}
