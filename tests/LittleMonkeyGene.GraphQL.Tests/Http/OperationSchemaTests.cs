using System.Text.Json;
using LittleMonkeyGene.GraphQL.Tests.Models;
using LittleMonkeyGene.Testing;
using LittleMonkeyGene.Testing.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace LittleMonkeyGene.GraphQL.Tests.Http;

public enum Grade
{
    Low,
    VeryHigh,
}

/// <summary>
/// A record whose object type takes an entity type's name.
/// </summary>
public static class Clash
{
    public sealed record Category(int Count);

    public sealed record MarkProduct(int Count);

    public sealed record Pair<T>(T Value);
}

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

/// <summary>
/// A composable function over products of the hand-built models below.
/// </summary>
public sealed class Cheap : IFunction<NoArgs, IQueryable<Product>>
{
    public IQueryable<Product> Invoke(NoArgs args, FunctionContext context) => Enumerable.Empty<Product>().AsQueryable();
}

/// <summary>
/// A function with a list result of a collection type other than <see cref="IReadOnlyList{T}"/>.
/// </summary>
public sealed class Counts : IFunction<NoArgs, IList<int>>
{
    public IList<int> Invoke(NoArgs args, FunctionContext context) => [];
}

/// <summary>
/// A composable function bound to the accounts, whose name ends with the set's name.
/// </summary>
public sealed class TopAccounts : ICollectionFunction<Account, NoArgs, IQueryable<Account>>
{
    public IQueryable<Account> Invoke(IQueryable<Account> entities, NoArgs args, FunctionContext context) => entities;
}

/// <summary>
/// An action bound to the accounts, whose name does not end with the set's name.
/// </summary>
public sealed class Audit : ICollectionAction<Account, NoArgs, NoResult>
{
    public ValueTask<ApiResult<NoResult>> InvokeAsync(IQueryable<Account> entities, NoArgs args, ActionContext context, CancellationToken cancellationToken)
        => ValueTask.FromResult<ApiResult<NoResult>>(NoResult.Value);
}

public sealed record Span(int Low, int High);

public sealed record Window(double From, Span? Span);

public sealed record SurveyResult(Span Best, IReadOnlyList<Span> All, Grade Grade);

/// <summary>
/// A function that takes and returns nested records, lists of records and an enum.
/// </summary>
public sealed class Survey : IFunction<NoArgs, SurveyResult>
{
    public SurveyResult Invoke(NoArgs args, FunctionContext context) => new(new Span(0, 0), [], Grade.Low);
}

/// <summary>
/// A function returning a record named like an entity type.
/// </summary>
public sealed class Named : IFunction<NoArgs, Clash.Category>
{
    public Clash.Category Invoke(NoArgs args, FunctionContext context) => new(0);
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
        fields["priceCount"].Should().Be("priceCount(minPrice: Float!): Int", "every root field is nullable");
        fields["categorySummaryCategory"].Should().Be("categorySummaryCategory(id: Int!): CategoryStats");
        fields.Keys.Should().NotContain(["discontinueProduct", "archiveDiscontinuedProducts", "restockAll"]);
    }

    [Fact]
    public async Task Mutation_has_action_fields()
    {
        await using var host = await GraphQLTestHost.StartAsync();

        var fields = await FieldsAsync(host, "Mutation");

        fields["discontinueProduct"].Should().Be("discontinueProduct(input: DiscontinueProductInput!): Product");
        fields["archiveDiscontinuedProducts"].Should().Be("archiveDiscontinuedProducts: Int");
        fields["restockAll"].Should().Be("restockAll(input: RestockAllInput!): Boolean");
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
    public void Root_fields_a_nested_only_type_does_not_have_take_no_names()
    {
        // The function's field takes the name of the root list field of stock levels, which they have only at the top level.
        var entry = Entry("StockLevels", typeof(Tally), null, []);
        var top = Api(m => m.Function<Tally, NoArgs, int>("StockLevels"));
        var nested = Api(m => m
            .Function<Tally, NoArgs, int>("StockLevels")
            .Configure(static r => new ApiConfiguration<ShopContext>(r).NestedOnly(db => db.StockLevels)));

        var clash = () => Build(top, entry);
        var schema = GraphQLSchemaModel.Build(
            ModelOf.Build<ShopContext>(),
            ShopGraphQL.Sets,
            new GraphQLOptions(),
            NullLogger.Instance,
            operations: nested.Operations,
            entries: [entry],
            configured: nested);

        clash.Should().Throw<InvalidOperationException>().WithMessage("The root field 'stockLevels' of *");
        schema.Operations.Single().FieldName.Should().Be("stockLevels");
        schema.Entities.Single(e => e.ClrType == typeof(StockLevel)).NestedOnly.Should().BeTrue();
    }

    [Fact]
    public void Model_names_the_fields_by_binding()
    {
        var schema = Build(m => m.BoundFunction<Rate, Product, NoArgs, int>("Rate"), Entry("Rate", typeof(Rate), typeof(Product), []));

        var rate = schema.Operations.Single();
        rate.FieldName.Should().Be("rateProduct");
        rate.IsMutation.Should().BeFalse();
        rate.Bound.Should().BeSameAs(schema.Find(typeof(Product)));
        rate.ResultTypeName.Should().Be("Int", "every root field is nullable");
        rate.InputTypeName.Should().BeNull();
    }

    [Fact]
    public void Operation_fields_colliding_with_each_other_stop_startup()
    {
        var api = Api(m => m.Function<Tally, NoArgs, int>("RateProduct").BoundFunction<Rate, Product, NoArgs, int>("Rate"));

        var act = () => Build(api, Entry("RateProduct", typeof(Tally), null, []), Entry("Rate", typeof(Rate), typeof(Product), []));

        act.Should().Throw<InvalidOperationException>().WithMessage(
            "The root field 'rateProduct' of operation RateProduct (Tally) and the root field 'rateProduct' of operation Rate bound to Product (Rate) have the same name; rename an operation.");
    }

    [Fact]
    public void Where_parameter_of_a_composable_function_stops_startup()
    {
        var act = () => Build(
            m => m.Function<Cheap, NoArgs, IQueryable<Product>>("Cheap"),
            Entry("Cheap", typeof(Cheap), null, [new ParameterEntry("Where", typeof(string), true, false, null)]));

        act.Should().Throw<InvalidOperationException>().WithMessage(
            "The parameter 'Where' of operation Cheap has the field name 'where', which the argument 'where' of its connection takes;*");
    }

    [Fact]
    public void Record_named_like_an_entity_type_stops_startup_naming_both()
    {
        var record = new RecordEntry<Clash.Category>([new RecordMember<Clash.Category>("Count", typeof(int), false, false, null, r => r.Count)], null);

        var act = () => Build(Api(m => m.Function<Named, NoArgs, Clash.Category>("Named")), Entry("Named", typeof(Named), null, [], [record]));

        act.Should().Throw<InvalidOperationException>().WithMessage(
            "Two types in the GraphQL schema are named Category, entity type Category and the object type of record Category; type names must be unique, so rename the entity type or the record.");
    }

    [Fact]
    public void Record_input_colliding_with_an_action_input_stops_startup_naming_both()
    {
        var record = new RecordEntry<Clash.MarkProduct>([new RecordMember<Clash.MarkProduct>("Count", typeof(int), false, false, null, r => r.Count)], v => new Clash.MarkProduct((int)v["Count"]!));

        var act = () => Build(
            Api(m => m.BoundAction<Mark, Product, NoArgs, NoResult>("Mark")),
            Entry("Mark", typeof(Mark), typeof(Product), [new ParameterEntry("Detail", typeof(Clash.MarkProduct), false, false, typeof(Clash.MarkProduct))], [record]));

        act.Should().Throw<InvalidOperationException>().WithMessage(
            "The GraphQL schema names the input type of operation Mark bound to Product MarkProductInput, which the input type of record MarkProduct already has; rename the record or the operation.");
    }

    [Fact]
    public void Generic_record_stops_startup()
    {
        var record = new RecordEntry<Clash.Pair<int>>([new RecordMember<Clash.Pair<int>>("Value", typeof(int), false, false, null, r => r.Value)], v => new Clash.Pair<int>((int)v["Value"]!));

        var act = () => Build(
            Api(m => m.Function<Tally, NoArgs, int>("Tally")),
            Entry("Tally", typeof(Tally), null, [new ParameterEntry("Pair", typeof(Clash.Pair<int>), false, false, typeof(Clash.Pair<int>))], [record]));

        act.Should().Throw<InvalidOperationException>().WithMessage("The parameter 'Pair' of operation Tally has the record type *Pair*, whose CLR name Pair`1 is not a GraphQL name;*");
    }

    [Fact]
    public void List_value_of_any_known_collection_builds()
    {
        var schema = Build(Api(m => m.Function<Counts, NoArgs, IList<int>>("Counts")), Entry("Counts", typeof(Counts), null, []));

        schema.Operations.Single().ResultTypeName.Should().Be("[Int!]");
    }

    [Fact]
    public async Task Collection_bound_name_keeps_a_set_name_it_ends_with()
    {
        await using var host = await LedgerHost.StartAsync(
            m => m.CollectionFunction<TopAccounts, Account, NoArgs, IQueryable<Account>>("TopAccounts").CollectionAction<Audit, Account, NoArgs, NoResult>("Audit"),
            [Entry("TopAccounts", typeof(TopAccounts), typeof(Account), []), Entry("Audit", typeof(Audit), typeof(Account), [])]);

        var query = await FieldsAsync(q => host.QueryAsync(q), "Query");
        var mutation = await FieldsAsync(q => host.QueryAsync(q), "Mutation");

        query["topAccounts"].Should().StartWith("topAccounts(where: AccountFilterInput").And.EndWith("): AccountsConnection");
        mutation["auditAccounts"].Should().Be("auditAccounts: Boolean");
    }

    [Fact]
    public async Task Bound_action_input_has_the_concurrency_token()
    {
        await using var host = await LedgerHost.StartAsync(
            m => m.BoundAction<Freeze, Account, NoArgs, NoResult>("Freeze"),
            [Entry("Freeze", typeof(Freeze), typeof(Account), [new ParameterEntry("Reason", typeof(string), true, false, null)])]);

        var mutation = await FieldsAsync(q => host.QueryAsync(q), "Mutation");
        var input = await TypeAsync(q => host.QueryAsync(q), "FreezeAccountInput");

        mutation["freezeAccount"].Should().Be("freezeAccount(input: FreezeAccountInput!): Boolean");
        input.Fields.Should().Equal("id: Int!", "reason: String", "concurrencyToken: String");
    }

    [Fact]
    public async Task Nested_records_lists_and_enums_in_arguments_and_results()
    {
        var span = new RecordEntry<Span>(
            [new RecordMember<Span>("Low", typeof(int), false, false, null, r => r.Low), new RecordMember<Span>("High", typeof(int), false, false, null, r => r.High)],
            v => new Span((int)v["Low"]!, (int)v["High"]!));
        var window = new RecordEntry<Window>(
            [new RecordMember<Window>("From", typeof(double), false, false, null, r => r.From), new RecordMember<Window>("Span", typeof(Span), true, false, typeof(Span), r => r.Span)],
            v => new Window((double)v["From"]!, (Span?)v["Span"]));
        var result = new RecordEntry<SurveyResult>(
            [
                new RecordMember<SurveyResult>("Best", typeof(Span), false, false, typeof(Span), r => r.Best),
                new RecordMember<SurveyResult>("All", typeof(Span), false, true, typeof(Span), r => r.All),
                new RecordMember<SurveyResult>("Grade", typeof(Grade), false, false, null, r => r.Grade),
            ],
            null);
        await using var host = await LedgerHost.StartAsync(
            m => m.Function<Survey, NoArgs, SurveyResult>("Survey"),
            [
                Entry(
                    "Survey",
                    typeof(Survey),
                    null,
                    [
                        new ParameterEntry("Window", typeof(Window), false, false, typeof(Window)),
                        new ParameterEntry("Windows", typeof(Window), true, true, typeof(Window)),
                        new ParameterEntry("Grade", typeof(Grade), false, false, null),
                    ],
                    [span, window, result]),
            ]);

        var query = await FieldsAsync(q => host.QueryAsync(q), "Query");

        query["survey"].Should().Be("survey(window: WindowInput!, windows: [WindowInput!], grade: Grade!): SurveyResult");
        (await TypeAsync(q => host.QueryAsync(q), "WindowInput")).Fields.Should().Equal("from: Float!", "span: SpanInput");
        (await TypeAsync(q => host.QueryAsync(q), "SpanInput")).Fields.Should().Equal("low: Int!", "high: Int!");
        (await TypeAsync(q => host.QueryAsync(q), "SurveyResult")).Fields.Should().Equal("best: Span!", "all: [Span!]!", "grade: Grade!");
        (await TypeAsync(q => host.QueryAsync(q), "Span")).Fields.Should().Equal("low: Int!", "high: Int!");
        (await TypeAsync(q => host.QueryAsync(q), "Grade")).Fields.Should().Equal("LOW", "VERY_HIGH");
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
        => entry is null ? Build(Api(operations)) : Build(Api(operations), entry);

    private static GraphQLSchemaModel Build(ApiModel api, params OperationEntry[] entries)
        => GraphQLSchemaModel.Build(
            ModelOf.Build<ShopContext>(),
            ShopGraphQL.Sets,
            new GraphQLOptions(),
            NullLogger.Instance,
            operations: api.Operations,
            entries: entries);

    private static OperationEntry<NoArgs> Entry(string name, Type operationType, Type? boundType, IReadOnlyList<ParameterEntry> parameters, IReadOnlyList<RecordEntry>? records = null)
        => new OperationEntry<NoArgs>(name, operationType, boundType, parameters, records ?? [], false, _ => NoArgs.Value);

    private static Task<Dictionary<string, string>> FieldsAsync(GraphQLTestHost host, string type)
        => FieldsAsync(q => host.Client().QueryAsync(q, cancellationToken: TestContext.Current.CancellationToken), type);

    private static async Task<Dictionary<string, string>> FieldsAsync(Func<string, Task<GraphQLResponse>> query, string type)
    {
        var response = await query(
            $$"""{ __type(name: "{{type}}") { fields { name args { name type { {{TypeRef}} } } type { {{TypeRef}} } } } }""");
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

    private static Task<(string? Kind, IReadOnlyList<string> Fields)> TypeAsync(GraphQLTestHost host, string type)
        => TypeAsync(q => host.Client().QueryAsync(q, cancellationToken: TestContext.Current.CancellationToken), type);

    private static async Task<(string? Kind, IReadOnlyList<string> Fields)> TypeAsync(Func<string, Task<GraphQLResponse>> query, string type)
    {
        var response = await query(
            $$"""{ __type(name: "{{type}}") { kind fields { name type { {{TypeRef}} } } inputFields { name type { {{TypeRef}} } } enumValues { name } } }""");
        response.ErrorList.Should().BeEmpty();
        var found = response.Data.GetProperty("__type");
        if (found.ValueKind == JsonValueKind.Null)
        {
            return (null, []);
        }

        if (found.GetProperty("kind").GetString() == "ENUM")
        {
            return ("ENUM", [.. found.GetProperty("enumValues").EnumerateArray().Select(v => v.GetProperty("name").GetString()!)]);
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
