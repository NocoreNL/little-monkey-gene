using System.Text.Json;
using LittleMonkeyGene.GraphQL.Tests.Models;
using Microsoft.Extensions.Logging.Abstractions;

namespace LittleMonkeyGene.GraphQL.Tests.Http;

/// <summary>
/// An unbound function of the hand-built models below.
/// </summary>
public sealed class Tally : IFunction<NoArgs, int>
{
    public int Invoke(NoArgs args, FunctionContext context) => 0;
}

/// <summary>
/// A function bound to a product of the hand-built models below.
/// </summary>
public sealed class Rate : IBoundFunction<Product, NoArgs, int>
{
    public int Invoke(Product entity, NoArgs args, FunctionContext context) => 0;
}

/// <summary>
/// An action bound to a product of the hand-built models below.
/// </summary>
public sealed class Mark : IBoundAction<Product, NoArgs, NoResult>
{
    public ValueTask<ApiResult<NoResult>> InvokeAsync(Product entity, NoArgs args, ActionContext context, CancellationToken cancellationToken)
        => ValueTask.FromResult<ApiResult<NoResult>>(NoResult.Value);
}

/// <summary>
/// An action bound to an account, which has a concurrency token, of the hand-built models below.
/// </summary>
public sealed class Freeze : IBoundAction<Account, NoArgs, NoResult>
{
    public ValueTask<ApiResult<NoResult>> InvokeAsync(Account entity, NoArgs args, ActionContext context, CancellationToken cancellationToken)
        => ValueTask.FromResult<ApiResult<NoResult>>(NoResult.Value);
}

public sealed class OperationSchemaTests
{
    private const string TypeRef = "kind name ofType { kind name ofType { kind name ofType { kind name } } }";

    [Fact]
    public async Task Query_has_function_fields()
    {
        await using var host = await GraphQLTestHost.StartAsync();

        var fields = await FieldsAsync(host, "Query");

        fields["cheapProducts"].Should().Be("cheapProducts(maxPrice: Float!, where: ProductFilterInput, order: [ProductSortInput!], first: Int, after: String): ProductsConnection");
        fields["priceCount"].Should().Be("priceCount(minPrice: Float!): Int!");
        fields["categorySummaryCategory"].Should().Be("categorySummaryCategory(id: Int!): CategoryStats");
        fields.Keys.Should().NotContain(["discontinueProduct", "archiveDiscontinuedProducts", "restockAll"]);
    }

    [Fact]
    public async Task Mutation_has_action_fields()
    {
        await using var host = await GraphQLTestHost.StartAsync();

        var fields = await FieldsAsync(host, "Mutation");

        fields["discontinueProduct"].Should().Be("discontinueProduct(input: DiscontinueProductInput!): Product");
        fields["archiveDiscontinuedProducts"].Should().Be("archiveDiscontinuedProducts: Int!");
        fields["restockAll"].Should().Be("restockAll(input: RestockAllInput!): Boolean!");
        fields.Keys.Should().NotContain(["cheapProducts", "priceCount", "categorySummaryCategory"]);
    }

    [Fact]
    public async Task Input_holds_key_and_members()
    {
        await using var host = await GraphQLTestHost.StartAsync();

        var discontinue = await TypeAsync(host, "DiscontinueProductInput");
        var restock = await TypeAsync(host, "RestockAllInput");

        discontinue.Kind.Should().Be("INPUT_OBJECT");
        discontinue.Fields.Should().Equal("id: Int!", "reason: String!");
        restock.Fields.Should().Equal("quantity: Int!");
        (await TypeAsync(host, "ArchiveDiscontinuedProductsInput")).Kind.Should().BeNull("an action without parameters and key takes no input");
    }

    [Fact]
    public async Task Record_types_are_object_types()
    {
        await using var host = await GraphQLTestHost.StartAsync();

        var stats = await TypeAsync(host, "CategoryStats");

        stats.Kind.Should().Be("OBJECT");
        stats.Fields.Should().Equal("products: Int!", "averagePrice: Float!");
    }

    [Fact]
    public void Operation_field_colliding_with_a_list_field_stops_startup()
    {
        var act = () => Build(m => m.Function<Tally, NoArgs, int>("Products"), Entry("Products", typeof(Tally), null, []));

        act.Should().Throw<InvalidOperationException>().WithMessage(
            "The root field 'products' of entity set 'Products' and the root field 'products' of operation Products (Tally) have the same name; rename*");
    }

    [Fact]
    public void Operation_field_colliding_with_a_mutation_stops_startup()
    {
        var act = () => Build(m => m.BoundAction<Mark, Product, NoArgs, NoResult>("Delete"), Entry("Delete", typeof(Mark), typeof(Product), []));

        act.Should().Throw<InvalidOperationException>().WithMessage(
            "The mutation field 'deleteProduct' of entity set 'Products' and the mutation field 'deleteProduct' of operation Delete bound to Product (Mark) have the same name; rename*");
    }

    [Fact]
    public void Member_named_like_a_key_stops_startup()
    {
        var act = () => Build(
            m => m.BoundFunction<Rate, Product, NoArgs, int>("Rate"),
            Entry("Rate", typeof(Rate), typeof(Product), [new ParameterEntry("Id", typeof(int), false, false, null)]));

        act.Should().Throw<InvalidOperationException>().WithMessage(
            "The parameter 'Id' of operation Rate bound to Product has the field name 'id', which the key property 'Id' of Product takes;*");
    }

    [Fact]
    public void Member_named_like_the_concurrency_token_stops_startup()
    {
        var api = new ApiModelBuilder().Entity<Account>("Accounts", _ => { }).BoundAction<Freeze, Account, NoArgs, NoResult>("Freeze").Build();
        var entry = Entry("Freeze", typeof(Freeze), typeof(Account), [new ParameterEntry("ConcurrencyToken", typeof(string), true, false, null)]);

        var act = () => GraphQLSchemaModel.Build(
            ModelOf.Build<LedgerContext>(),
            LedgerGraphQL.Sets,
            new GraphQLOptions(),
            NullLogger.Instance,
            operations: api.Operations,
            entries: [entry]);

        act.Should().Throw<InvalidOperationException>().WithMessage(
            "The parameter 'ConcurrencyToken' of operation Freeze bound to Account has the field name 'concurrencyToken', which the concurrency token of Account takes;*");
    }

    [Fact]
    public void Parameter_without_a_GraphQL_type_stops_startup()
    {
        var act = () => Build(
            m => m.Function<Tally, NoArgs, int>("Tally"),
            Entry("Tally", typeof(Tally), null, [new ParameterEntry("Link", typeof(Uri), false, false, null)]));

        act.Should().Throw<InvalidOperationException>().WithMessage("*parameter 'Link' of operation Tally*Uri*");
    }

    [Fact]
    public void Operation_without_an_entry_is_left_out_and_a_missing_table_means_none()
    {
        var left = Build(m => m.Function<Tally, NoArgs, int>("Tally"), entry: null);
        var none = GraphQLSchemaModel.Build(
            ModelOf.Build<ShopContext>(),
            ShopGraphQL.Sets,
            new GraphQLOptions(),
            NullLogger.Instance,
            operations: Api(m => m.Function<Tally, NoArgs, int>("Tally")).Operations,
            entries: null);

        left.Operations.Should().BeEmpty();
        left.Warnings.Should().Contain("Operation Tally has no entry in the operation table; it is left out.");
        none.Operations.Should().BeEmpty();
        none.Warnings.Should().BeEmpty();
    }

    [Fact]
    public void Model_names_the_fields_by_binding()
    {
        var schema = Build(m => m.BoundFunction<Rate, Product, NoArgs, int>("Rate"), Entry("Rate", typeof(Rate), typeof(Product), []));

        var rate = schema.Operations.Single();
        rate.FieldName.Should().Be("rateProduct");
        rate.IsMutation.Should().BeFalse();
        rate.Bound.Should().BeSameAs(schema.Find(typeof(Product)));
        rate.ResultTypeName.Should().Be("Int", "a bound operation's target can be missing");
        rate.InputTypeName.Should().BeNull();
    }

    private static ApiModel Api(Action<ApiModelBuilder> operations)
    {
        var api = new ApiModelBuilder()
            .Entity<Category>("Categories", _ => { })
            .Entity<Product>("Products", _ => { })
            .Entity<StockLevel>("StockLevels", _ => { });
        operations(api);
        return api.Build();
    }

    private static GraphQLSchemaModel Build(Action<ApiModelBuilder> operations, OperationEntry? entry)
        => GraphQLSchemaModel.Build(
            ModelOf.Build<ShopContext>(),
            ShopGraphQL.Sets,
            new GraphQLOptions(),
            NullLogger.Instance,
            operations: Api(operations).Operations,
            entries: entry is null ? [] : [entry]);

    private static OperationEntry Entry(string name, Type operationType, Type? boundType, IReadOnlyList<ParameterEntry> parameters)
        => new OperationEntry<NoArgs>(name, operationType, boundType, parameters, [], false, _ => NoArgs.Value);

    private static async Task<Dictionary<string, string>> FieldsAsync(GraphQLTestHost host, string type)
    {
        var response = await host.Client().QueryAsync(
            $$"""{ __type(name: "{{type}}") { fields { name args { name type { {{TypeRef}} } } type { {{TypeRef}} } } } }""",
            cancellationToken: TestContext.Current.CancellationToken);
        response.ErrorList.Should().BeEmpty();
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var field in response.Data.GetProperty("__type").GetProperty("fields").EnumerateArray())
        {
            var args = field.GetProperty("args").EnumerateArray()
                .Select(a => $"{a.GetProperty("name").GetString()}: {Render(a.GetProperty("type"))}")
                .ToList();
            var name = field.GetProperty("name").GetString()!;
            fields[name] = $"{name}{(args.Count == 0 ? string.Empty : $"({string.Join(", ", args)})")}: {Render(field.GetProperty("type"))}";
        }

        return fields;
    }

    private static async Task<(string? Kind, IReadOnlyList<string> Fields)> TypeAsync(GraphQLTestHost host, string type)
    {
        var response = await host.Client().QueryAsync(
            $$"""{ __type(name: "{{type}}") { kind fields { name type { {{TypeRef}} } } inputFields { name type { {{TypeRef}} } } } }""",
            cancellationToken: TestContext.Current.CancellationToken);
        response.ErrorList.Should().BeEmpty();
        var found = response.Data.GetProperty("__type");
        if (found.ValueKind == JsonValueKind.Null)
        {
            return (null, []);
        }

        var members = found.GetProperty("kind").GetString() == "INPUT_OBJECT" ? found.GetProperty("inputFields") : found.GetProperty("fields");
        return (
            found.GetProperty("kind").GetString(),
            [.. members.EnumerateArray().Select(f => $"{f.GetProperty("name").GetString()}: {Render(f.GetProperty("type"))}")]);
    }

    private static string Render(JsonElement type) => type.GetProperty("kind").GetString() switch
    {
        "NON_NULL" => Render(type.GetProperty("ofType")) + "!",
        "LIST" => $"[{Render(type.GetProperty("ofType"))}]",
        _ => type.GetProperty("name").GetString()!,
    };
}
