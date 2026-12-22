using System.Linq.Expressions;
using LittleMonkeyGene.OData.Tests.Models;
using LittleMonkeyGene.Testing;
using LittleMonkeyGene.Testing.Hosting;
using LittleMonkeyGene.Testing.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.OData;
using Microsoft.OData.Edm;
using Microsoft.OData.UriParser;

namespace LittleMonkeyGene.OData.Tests.Query;

/// <summary>
/// Parses <c>$filter</c> expressions against the shop schema, translates them, and runs the predicates both in memory
/// and through <see cref="ApiQuery{T}.Where"/> over the test provider, where the guard rewriter places the hooks' filters inside
/// them. <see cref="FilterDatabase"/> hides the category <c>Hidden</c> and the product <c>Secret</c>.
/// </summary>
public sealed class FilterTranslatorTests
{
    private const string Status = "LittleMonkeyGene.OData.Tests.Models.ProductStatus";

    private static readonly ODataSchema Schema = EdmModelFactory.Build(
        ModelOf.Build<ShopContext>(), ShopOData.Sets, NullLogger.Instance, "LittleMonkeyGene.OData.Tests.Models");

    public static TheoryData<EdmPrimitiveTypeKind, bool, object?, Type> PrimitiveLiterals => new()
    {
        { EdmPrimitiveTypeKind.String, true, "a", typeof(string) },
        { EdmPrimitiveTypeKind.String, true, null, typeof(string) },
        { EdmPrimitiveTypeKind.Boolean, false, true, typeof(bool) },
        { EdmPrimitiveTypeKind.Boolean, true, null, typeof(bool?) },
        { EdmPrimitiveTypeKind.Byte, false, (byte)1, typeof(byte) },
        { EdmPrimitiveTypeKind.Byte, true, (byte)1, typeof(byte?) },
        { EdmPrimitiveTypeKind.Int16, false, (short)1, typeof(short) },
        { EdmPrimitiveTypeKind.Int16, true, null, typeof(short?) },
        { EdmPrimitiveTypeKind.Int32, false, 1, typeof(int) },
        { EdmPrimitiveTypeKind.Int32, true, 1, typeof(int?) },
        { EdmPrimitiveTypeKind.Int64, false, 1L, typeof(long) },
        { EdmPrimitiveTypeKind.Int64, true, null, typeof(long?) },
        { EdmPrimitiveTypeKind.Single, false, 1.5f, typeof(float) },
        { EdmPrimitiveTypeKind.Single, true, 1.5f, typeof(float?) },
        { EdmPrimitiveTypeKind.Double, false, 1.5, typeof(double) },
        { EdmPrimitiveTypeKind.Double, true, null, typeof(double?) },
        { EdmPrimitiveTypeKind.Decimal, false, 1.5m, typeof(decimal) },
        { EdmPrimitiveTypeKind.Decimal, true, 1.5m, typeof(decimal?) },
        { EdmPrimitiveTypeKind.Guid, false, Guid.Empty, typeof(Guid) },
        { EdmPrimitiveTypeKind.Guid, true, null, typeof(Guid?) },
        { EdmPrimitiveTypeKind.DateTimeOffset, false, DateTimeOffset.UnixEpoch, typeof(DateTimeOffset) },
        { EdmPrimitiveTypeKind.DateTimeOffset, true, null, typeof(DateTimeOffset?) },
        { EdmPrimitiveTypeKind.Date, false, new DateOnly(2026, 12, 4), typeof(DateOnly) },
        { EdmPrimitiveTypeKind.Date, true, null, typeof(DateOnly?) },
        { EdmPrimitiveTypeKind.TimeOfDay, false, new TimeOnly(12, 0), typeof(TimeOnly) },
        { EdmPrimitiveTypeKind.TimeOfDay, true, null, typeof(TimeOnly?) },
        { EdmPrimitiveTypeKind.Duration, false, TimeSpan.FromHours(1), typeof(TimeSpan) },
        { EdmPrimitiveTypeKind.Duration, true, null, typeof(TimeSpan?) },
        { EdmPrimitiveTypeKind.Binary, true, null, typeof(byte[]) },
    };

    private static EntitySet<Category> Categories => (EntitySet<Category>)ShopOData.Sets[0];

    private static EntitySet<Product> Products => (EntitySet<Product>)ShopOData.Sets[1];

    [Fact]
    public void Comparison_on_double_with_int_literal()
    {
        var predicate = Translate(Products, "Price gt 5");

        InMemory(predicate).Should().BeEquivalentTo("Saw", "Hammer", "Mower", "Secret");
        var comparison = predicate.Body.Should().BeAssignableTo<BinaryExpression>().Subject;
        comparison.NodeType.Should().Be(ExpressionType.GreaterThan);
        comparison.Left.Should().BeAssignableTo<MemberExpression>().Which.Expression.Should().BeSameAs(predicate.Parameters[0]);
        var literal = comparison.Right.Should().BeAssignableTo<MemberExpression>().Subject;
        literal.Expression.Should().BeOfType<ConstantExpression>();
        literal.Type.Should().Be<double>();
    }

    [Fact]
    public async Task Literals_are_parameters_in_sql()
    {
        await using var db = await FilterDatabase.CreateAsync();

        (await db.QueryAsync(Translate(Products, "Name eq 'Saw'"))).Select(p => p.Name).Should().Equal("Saw");

        var command = db.Commands.Should().ContainSingle(c => c.Contains(SqlPatterns.Identifier("Products"), StringComparison.Ordinal)).Subject;
        command.Should().Contain("@").And.NotContain("'Saw'");
    }

    [Theory]
    [InlineData("(Price gt 5 and not (Status eq " + Status + "'Retired')) or Name eq 'Rake'", new[] { "Saw", "Mower", "Rake" })]
    [InlineData("not Discontinued and (Price lt 25 or Price gt 400)", new[] { "Saw", "Secret" })]
    [InlineData("Discontinued", new[] { "Rake" })]
    [InlineData("Price ge 30 and Price le 200", new[] { "Hammer", "Mower" })]
    [InlineData("Name ne 'Saw' and Id lt 4", new[] { "Hammer", "Rake" })]
    public async Task And_or_not_and_parentheses(string filter, string[] expected)
        => await ShouldMatch(filter, expected);

    [Theory]
    [InlineData("Stock eq null", new[] { "Hammer" })]
    [InlineData("Stock ne null and Stock gt 1", new[] { "Saw", "Secret" })]
    [InlineData("null eq Stock", new[] { "Hammer" })]
    [InlineData("Stock lt Id", new[] { "Rake", "Mower", "Secret" })]
    [InlineData("Stock lt Price", new[] { "Saw", "Rake", "Mower", "Secret" })]
    [InlineData("Id gt Stock", new[] { "Rake", "Mower", "Secret" })]
    public async Task Null_comparison_on_nullable(string filter, string[] expected)
        => await ShouldMatch(filter, expected);

    [Theory]
    [InlineData("Id eq null", new string[0])]
    [InlineData("Id ne null", new[] { "Saw", "Hammer", "Rake", "Mower", "Secret" })]
    [InlineData("Id gt null", new string[0])]
    public async Task Int_property_eq_null_is_false_not_error(string filter, string[] expected)
        => await ShouldMatch(filter, expected);

    [Theory]
    [InlineData("contains(Name,'a')", new[] { "Saw", "Hammer", "Rake" })]
    [InlineData("startswith(Name,'S')", new[] { "Saw", "Secret" })]
    [InlineData("endswith(Name,'er')", new[] { "Hammer", "Mower" })]
    [InlineData("tolower(Name) eq 'saw'", new[] { "Saw" })]
    [InlineData("toupper(Name) eq 'RAKE'", new[] { "Rake" })]
    [InlineData("length(Name) gt 4", new[] { "Hammer", "Mower", "Secret" })]
    [InlineData("contains(tolower(Name),tolower('AW'))", new[] { "Saw" })]
    [InlineData("tolower(Name) eq null", new string[0])]
    public async Task String_functions(string filter, string[] expected)
        => await ShouldMatch(filter, expected);

    [Theory]
    [InlineData("Name gt 'M'", new[] { "Saw", "Rake", "Mower", "Secret" })]
    [InlineData("Name ge 'Rake'", new[] { "Saw", "Rake", "Secret" })]
    [InlineData("Name lt 'Rake'", new[] { "Hammer", "Mower" })]
    [InlineData("'Rake' ge Name", new[] { "Hammer", "Rake", "Mower" })]
    public async Task String_ordering_comparison(string filter, string[] expected)
        => await ShouldMatch(filter, expected);

    [Theory]
    [InlineData("Status eq " + Status + "'Retired'", new[] { "Hammer", "Secret" })]
    [InlineData("Status ne " + Status + "'Retired'", new[] { "Saw", "Rake", "Mower" })]
    [InlineData("Status gt " + Status + "'Active'", new[] { "Hammer", "Secret" })]
    [InlineData("Status le " + Status + "'Active'", new[] { "Saw", "Rake", "Mower" })]
    public async Task Enum_equality_and_ordering(string filter, string[] expected)
        => await ShouldMatch(filter, expected);

    [Fact]
    public void Enum_literal_takes_the_property_type()
    {
        var predicate = Translate(Products, "Status gt " + Status + "'Active'");

        var comparison = (BinaryExpression)predicate.Body;
        comparison.Left.Should().BeAssignableTo<UnaryExpression>().Which.Operand.Type.Should().Be<ProductStatus>();
        comparison.Right.Should().BeAssignableTo<UnaryExpression>().Which.Operand.Should().BeAssignableTo<MemberExpression>()
            .Which.Expression.Should().BeOfType<ConstantExpression>();
        comparison.Left.Type.Should().Be<int>();
    }

    [Fact]
    public async Task Navigation_path()
    {
        await using var db = await FilterDatabase.CreateAsync();

        InMemory(Translate(Products, "Category/Name eq 'Tools'")).Should().BeEquivalentTo("Saw", "Hammer");
        (await db.Names(Translate(Products, "Category/Name eq 'Tools'"))).Should().BeEquivalentTo("Saw", "Hammer");

        // The guard places the category filter inside the predicate: a hidden category cannot be matched.
        InMemory(Translate(Products, "Category/Name eq 'Hidden'")).Should().Equal("Mower");
        (await db.Names(Translate(Products, "Category/Name eq 'Hidden'"))).Should().BeEmpty();
    }

    [Fact]
    public async Task Navigation_compared_with_null()
    {
        await using var db = await FilterDatabase.CreateAsync();

        var predicate = Translate(Products, "Category ne null and Category/Id eq 2");

        InMemory(predicate).Should().BeEquivalentTo("Rake", "Secret");
        (await db.Names(predicate)).Should().Equal("Rake");
        (await db.Names(Translate(Products, "Category eq null"))).Should().Equal("Mower");
    }

    [Theory]
    [InlineData("Rating gt 0.1", new[] { "Saw", "Hammer" })]
    [InlineData("Rating eq 0.1", new string[0])]
    [InlineData("Rating ne 0.1", new[] { "Saw", "Hammer", "Rake", "Mower" })]
    [InlineData("Rating ge 0.5", new[] { "Hammer" })]
    [InlineData("0.1 lt Rating", new[] { "Saw", "Hammer" })]
    public async Task Single_is_compared_as_double(string filter, string[] expected)
    {
        // OData promotes Edm.Single to Edm.Double: 0.1f is 0.100000001490116..., greater than the double 0.1.
        await using var db = await FilterDatabase.CreateAsync();

        var predicate = Translate(Products, filter);

        InMemory(predicate).Where(n => n != "Secret").Should().BeEquivalentTo(expected);
        (await db.Names(predicate)).Should().BeEquivalentTo(expected);
    }

    [Fact]
    public async Task Non_nullable_member_of_a_missing_reference_is_null()
    {
        await using var db = await FilterDatabase.CreateAsync();

        // Category/Id is an int, but it is null when the product has no category.
        (await db.Names(Translate(Products, "Category/Id eq null"))).Should().Equal("Mower");
        (await db.Names(Translate(Products, "null ne Category/Id"))).Should().NotContain("Mower").And.NotBeEmpty();
        (await db.Names(Translate(Products, "Category/Id gt null"))).Should().BeEmpty();
    }

    [Theory]
    [InlineData("Products/any(p: p/Price gt 25)", new[] { "Tools", "Garden", "Hidden" }, new[] { "Tools" })]
    [InlineData("Products/any(p: p/Price gt 300)", new[] { "Garden" }, new string[0])]
    [InlineData("Products/all(p: p/Discontinued eq false)", new[] { "Tools", "Hidden", "Empty" }, new[] { "Tools", "Empty" })]
    [InlineData("Products/all(p: p/Name ne 'Secret')", new[] { "Tools", "Hidden", "Empty" }, new[] { "Tools", "Garden", "Empty" })]
    [InlineData("Products/any()", new[] { "Tools", "Garden", "Hidden" }, new[] { "Tools", "Garden" })]
    [InlineData("Products/any(p: p/Name eq $it/Name or p/Category/Name eq 'Tools')", new[] { "Tools" }, new[] { "Tools" })]
    [InlineData("Products/any(p: p/Category/Products/any(q: q/Status eq " + Status + "'Retired' and q/Id ne p/Id))", new[] { "Tools", "Garden" }, new[] { "Tools" })]
    public async Task Any_and_all(string filter, string[] inMemory, string[] guarded)
    {
        await using var db = await FilterDatabase.CreateAsync();
        var predicate = Translate(Categories, filter);

        FilterDatabase.Categories.AsQueryable().Where(predicate).Select(c => c.Name).Should().BeEquivalentTo(inMemory);
        (await db.QueryAsync(predicate)).Select(c => c.Name).Should().BeEquivalentTo(guarded);
    }

    [Fact]
    public async Task Any_through_a_reference_navigation()
    {
        await using var db = await FilterDatabase.CreateAsync();

        var predicate = Translate(Products, "Category/Products/any(p: p/Price gt 300)");

        InMemory(predicate).Should().BeEquivalentTo("Rake", "Secret");
        (await db.Names(predicate)).Should().BeEmpty();
    }

    [Theory]
    [InlineData("year(Created) eq 2026", "year")]
    [InlineData("round(Price) eq 20", "round")]
    [InlineData("concat(Name,'x') eq 'Sawx'", "concat")]
    [InlineData("indexof(Name,'a') eq 1", "indexof")]
    public void Unsupported_function_is_named(string filter, string name)
    {
        var act = () => Translate(Products, filter);

        act.Should().Throw<ODataRequestException>().WithMessage($"$filter: *{name}* is not supported*");
    }

    [Theory]
    [InlineData("Name in ('a','b')", "In")]
    [InlineData("Price add 1 gt 5", "Add")]
    [InlineData("-Price lt 0", "Negate")]
    [InlineData("Status has " + Status + "'Retired'", "Has")]
    [InlineData("isof(Name,Edm.String)", "isof")]
    [InlineData("Category/Products/$count gt 1", "Count")]
    public void Unsupported_node_is_named(string filter, string name)
    {
        var act = () => Translate(Products, filter);

        act.Should().Throw<ODataRequestException>().WithMessage($"$filter: *{name}* is not supported*");
    }

    [Theory]
    [InlineData("Id eq 5000000000")]
    [InlineData("Id eq 1.5")]
    [InlineData("Price eq 1e400")]
    public void Long_literal_against_int_key(string filter)
        => ShouldTranslateOrRefuse(filter);

    [Theory]
    [InlineData("Status eq 'Retired'")]
    [InlineData("Status eq 'Nope'")]
    [InlineData("Status eq 1")]
    public void Enum_by_string_literal(string filter)
        => ShouldTranslateOrRefuse(filter);

    [Theory]
    [InlineData("Status eq null", new string[0])]
    [InlineData("null ne Price", new[] { "Saw", "Hammer", "Rake", "Mower", "Secret" })]
    [InlineData("Discontinued eq null", new string[0])]
    [InlineData("Created lt null", new string[0])]
    [InlineData("length(Name) ne null", new[] { "Saw", "Hammer", "Rake", "Mower", "Secret" })]
    public async Task Null_against_non_nullable(string filter, string[] expected)
        => await ShouldMatch(filter, expected);

    [Fact]
    public void Set_must_belong_to_the_schema()
    {
        Expression<Func<Product>> create = () => new Product();
        var other = new EntitySet<Product>("Products", create, create.Compile(), [], []);

        var act = () => FilterTranslator.Translate(Parse("Products", "Id eq 1"), other, Schema);

        act.Should().Throw<ArgumentException>().WithParameterName("set");
    }

    [Fact]
    public void Unexposed_members_are_refused()
    {
        // Each filter is parsed against a model that has the member, and translated against a schema that leaves it
        // out: Note.Text is ignored by EF, and no navigation of the shop is registered in the API model.
        var notes = (EntitySet<Note>)NoteOData.Sets[0];
        var mapped = EdmModelFactory.Build(ModelOf.Build<ShadowContext>(), NoteOData.Sets, NullLogger.Instance);
        var ignored = EdmModelFactory.Build(ModelOf.Build<IgnoredContext>(), NoteOData.Sets, NullLogger.Instance);
        var unregistered = EdmModelFactory.Build(
            ModelOf.Build<ShopContext>(), ShopOData.Sets, NullLogger.Instance, "LittleMonkeyGene.OData.Tests.Models", (_, _, _, _) => false);

        var property = () => FilterTranslator.Translate(Parse(mapped.Model, notes.Name, "Text eq 'a'"), notes, ignored);
        var reference = () => FilterTranslator.Translate(Parse(Schema.Model, Products.Name, "Category/Name eq 'Tools'"), Products, unregistered);
        var any = () => FilterTranslator.Translate(Parse(Schema.Model, Categories.Name, "Products/any()"), Categories, unregistered);
        var all = () => FilterTranslator.Translate(Parse(Schema.Model, Categories.Name, "Products/all(p: p/Price gt 1)"), Categories, unregistered);

        property.Should().Throw<ODataRequestException>().WithMessage("$filter: the member '*' of *").Which.Message.Should().Contain("'Text' of Notes");
        reference.Should().Throw<ODataRequestException>().WithMessage("$filter: the member '*' of *").Which.Message.Should().Contain("'Category' of Products");
        any.Should().Throw<ODataRequestException>().WithMessage("$filter: the member '*' of *").Which.Message.Should().Contain("'Products' of Categories");
        all.Should().Throw<ODataRequestException>().WithMessage("$filter: the member '*' of *").Which.Message.Should().Contain("'Products' of Categories");
    }

    [Fact]
    public void Two_literals_are_refused()
    {
        var act = () => Translate(Products, "null eq null");

        act.Should().Throw<ODataRequestException>().WithMessage("$filter: *");
    }

    [Fact]
    public void Ordering_on_booleans_is_refused()
    {
        var act = () => Translate(Products, "Discontinued gt false");

        act.Should().Throw<ODataRequestException>().WithMessage("$filter: *Boolean*");
    }

    [Fact]
    public void Ordering_on_guids_is_refused()
    {
        var act = () => Translate(Products, "Token gt 6f9619ff-8b86-d011-b42d-00c04fc964ff");

        act.Should().Throw<ODataRequestException>().WithMessage("$filter: *Guid*");
    }

    [Fact]
    public void Node_count_limit_is_enforced()
    {
        var filter = string.Join(" or ", Enumerable.Range(1, 10).Select(i => $"Id eq {i}"));

        // Ten comparisons of a property of $it and a literal, four nodes each, joined by nine operators: 49 nodes.
        var within = () => FilterTranslator.Translate(Parse("Products", filter), Products, Schema, 49);
        var over = () => FilterTranslator.Translate(Parse("Products", filter), Products, Schema, 48);

        within.Should().NotThrow();
        over.Should().Throw<ODataRequestException>().WithMessage("$filter: *48 nodes*");
    }

    [Theory]
    [InlineData("Products", "Stock lt Id")]
    [InlineData("Products", "Category/Name eq 'Tools'")]
    [InlineData("Products", "not Discontinued and tolower(Name) eq 'saw'")]
    [InlineData("Categories", "Products/any(p: p/Price gt 5 and p/Category/Id eq $it/Id)")]
    public void Node_count_counts_every_node_once(string set, string filter)
    {
        var parsed = Parse(set, filter);
        var nodes = Nodes(parsed.Expression);
        Func<int, object> translate = set == "Products"
            ? max => FilterTranslator.Translate(parsed, Products, Schema, max)
            : max => FilterTranslator.Translate(parsed, Categories, Schema, max);

        var within = () => translate(nodes);
        var over = () => translate(nodes - 1);

        within.Should().NotThrow();
        over.Should().Throw<ODataRequestException>();
    }

    [Fact]
    public void Navigation_count_limit_counts_references_and_quantifiers()
    {
        // Category, Products/any, p/Category, Products/any, q/Category: five navigations.
        var filter = "Category/Products/any(p: p/Category/Products/any(q: q/Category/Name eq 'x'))";

        var within = () => FilterTranslator.Translate(Parse("Products", filter), Products, Schema, 200, 5);
        var over = () => FilterTranslator.Translate(Parse("Products", filter), Products, Schema, 200, 4);

        within.Should().NotThrow();
        over.Should().Throw<ODataRequestException>().WithMessage("$filter: *more than 4 navigations*");
    }

    [Fact]
    public void Default_navigation_limit_is_the_option_default()
    {
        // Category and Products/any, then p/Category and Products/any once per level: well over the default.
        var limit = new ODataOptions().MaxFilterNavigations;
        var filter = "Category/Products/any(p0: "
            + string.Concat(Enumerable.Range(1, limit).Select(i => $"p{i - 1}/Category/Products/any(p{i}: "))
            + $"p{limit}/Name eq 'x'" + new string(')', limit + 1);

        var act = () => Translate(Products, filter);

        act.Should().Throw<ODataRequestException>().WithMessage($"$filter: *more than {limit} navigations*");
    }

    [Fact]
    public void Default_node_count_limit_is_the_option_default()
    {
        var filter = string.Join(" or ", Enumerable.Range(1, 60).Select(i => $"Id eq {i}"));

        var act = () => Translate(Products, filter);

        act.Should().Throw<ODataRequestException>().WithMessage($"$filter: *{new ODataOptions().MaxFilterNodes} nodes*");
    }

    [Theory]
    [MemberData(nameof(PrimitiveLiterals), DisableDiscoveryEnumeration = true)]
    public void Primitive_literals_are_closure_reads(EdmPrimitiveTypeKind kind, bool nullable, object? value, Type type)
    {
        var literal = ODataLiterals.ForPrimitive(value, EdmCoreModel.Instance.GetPrimitive(kind, nullable));

        literal.Type.Should().Be(type);
        literal.Should().BeAssignableTo<MemberExpression>().Which.Expression.Should().BeOfType<ConstantExpression>();
        Expression.Lambda<Func<object?>>(Expression.Convert(literal, typeof(object))).Compile()().Should().Be(value);
    }

    [Theory]
    [InlineData(EdmPrimitiveTypeKind.Int32, "x")]
    [InlineData(EdmPrimitiveTypeKind.Int32, null)]
    [InlineData(EdmPrimitiveTypeKind.Geography, "POINT(1 1)")]
    [InlineData(EdmPrimitiveTypeKind.Stream, "x")]
    public void Primitive_literal_that_does_not_fit_is_refused(EdmPrimitiveTypeKind kind, object? value)
    {
        var act = () => ODataLiterals.ForPrimitive(value, EdmCoreModel.Instance.GetPrimitive(kind, isNullable: false));

        act.Should().Throw<ODataRequestException>();
    }

    [Fact]
    public void Quantifiers_over_a_reference_are_refused()
    {
        var category = Schema.Navigation(Products, "Category")!;
        var instance = Expression.Parameter(typeof(Product), "p");

        var any = () => category.Any(instance, null);
        var all = () => category.All(instance, e => Expression.Constant(true));

        any.Should().Throw<ODataRequestException>().WithMessage("$filter: *Category*");
        all.Should().Throw<ODataRequestException>().WithMessage("$filter: *Category*");
    }

    private static void ShouldTranslateOrRefuse(string filter)
    {
        FilterClause parsed;
        try
        {
            parsed = Parse(Products.Name, filter);
        }
        catch (ODataException)
        {
            // Refused by the parser, which the handler turns into a 400.
            return;
        }

        try
        {
            _ = InMemory(FilterTranslator.Translate(parsed, Products, Schema));
        }
        catch (ODataRequestException)
        {
            // Refused with a message for the client: a 400.
        }
    }

    private static async Task ShouldMatch(string filter, string[] expected)
    {
        await using var db = await FilterDatabase.CreateAsync();
        var predicate = Translate(Products, filter);

        InMemory(predicate).Should().BeEquivalentTo(expected);
        (await db.Names(predicate)).Should().BeEquivalentTo(expected.Where(name => name != "Secret"));
    }

    private static List<string> InMemory(Expression<Func<Product, bool>> predicate)
        => [.. FilterDatabase.Products.AsQueryable().Where(predicate).Select(p => p.Name)];

    private static Expression<Func<T, bool>> Translate<T>(EntitySet<T> set, string filter)
        where T : class
        => FilterTranslator.Translate(Parse(set.Name, filter), set, Schema);

    private static int Nodes(QueryNode node) => 1 + node switch
    {
        BinaryOperatorNode binary => Nodes(binary.Left) + Nodes(binary.Right),
        UnaryOperatorNode unary => Nodes(unary.Operand),
        ConvertNode conversion => Nodes(conversion.Source),
        SingleValuePropertyAccessNode property => Nodes(property.Source),
        SingleNavigationNode navigation => Nodes(navigation.Source),
        CollectionNavigationNode navigation => Nodes(navigation.Source),
        SingleValueFunctionCallNode function => function.Parameters.Sum(Nodes),
        LambdaNode lambda => Nodes(lambda.Source) + Nodes(lambda.Body),
        _ => 0,
    };

    private static FilterClause Parse(string set, string filter) => Parse(Schema.Model, set, filter);

    private static FilterClause Parse(IEdmModel model, string set, string filter)
    {
        var root = new Uri("http://host/");
        return new ODataUriParser(model, root, new Uri(root, $"{set}?$filter={Uri.EscapeDataString(filter)}")).ParseFilter();
    }
}
