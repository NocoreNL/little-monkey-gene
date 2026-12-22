using System.Linq.Expressions;
using HotChocolate.Language;
using LittleMonkeyGene.GraphQL.Tests.Models;
using LittleMonkeyGene.Testing;
using Microsoft.Extensions.Logging.Abstractions;

namespace LittleMonkeyGene.GraphQL.Tests.Query;

/// <summary>
/// Translates <c>where</c> values over the test shop's schema model and checks the shapes of the predicates: what the
/// guard rewriter accepts, literals as closure reads, a new parameter for every lambda, and the limits.
/// </summary>
public sealed class WhereTranslatorTests
{
    // The ToString of a literal: a field read on a closure constant.
    private const string Value = "value(*).value";

    private static readonly GraphQLSchemaModel Schema = GraphQLSchemaModel.Build(
        ModelOf.Build<ShopContext>(), ShopGraphQL.Sets, new GraphQLOptions(), NullLogger.Instance);

    private static GraphQLSchemaModel.Entity Products => Schema.Find(typeof(Product))!;

    private static GraphQLSchemaModel.Entity Categories => Schema.Find(typeof(Category))!;

    [Theory]
    [InlineData("{ id: { eq: 1 } }", "(e.Id == " + Value + ")")]
    [InlineData("{ id: { neq: 1 } }", "(e.Id != " + Value + ")")]
    [InlineData("{ price: { gt: 1.5 } }", "(e.Price > " + Value + ")")]
    [InlineData("{ price: { gte: 1 } }", "(e.Price >= " + Value + ")")]
    [InlineData("{ price: { lt: 2 } }", "(e.Price < " + Value + ")")]
    [InlineData("{ price: { lte: 2 } }", "(e.Price <= " + Value + ")")]
    [InlineData("{ name: { eq: \"Saw\" } }", "(e.Name == " + Value + ")")]
    [InlineData("{ name: { gt: \"M\" } }", "(Compare(e.Name, " + Value + ") > 0)")]
    [InlineData("{ name: { lte: \"M\" } }", "(Compare(e.Name, " + Value + ") <= 0)")]
    [InlineData("{ name: { contains: \"a\" } }", "e.Name.Contains(" + Value + ")")]
    [InlineData("{ name: { startsWith: \"S\" } }", "e.Name.StartsWith(" + Value + ")")]
    [InlineData("{ name: { endsWith: \"w\" } }", "e.Name.EndsWith(" + Value + ")")]
    [InlineData("{ status: { eq: OUT_OF_STOCK } }", "(e.Status == " + Value + ")")]
    [InlineData("{ status: { gt: ACTIVE } }", "(Convert(e.Status, Int32) > Convert(" + Value + ", Int32))")]
    [InlineData("{ stock: { eq: null } }", "(e.Stock == " + Value + ")")]
    [InlineData("{ stock: { neq: null } }", "(e.Stock != " + Value + ")")]
    [InlineData("{ stock: { gt: 3 } }", "(e.Stock > " + Value + ")")]
    [InlineData("{ price: { gt: 1, lt: 5 } }", "((e.Price > " + Value + ") AndAlso (e.Price < " + Value + "))")]
    [InlineData("{ id: { eq: 1 }, name: { eq: \"Saw\" } }", "((e.Id == " + Value + ") AndAlso (e.Name == " + Value + "))")]
    public void Operation_has_the_expected_shape(string where, string body)
        => Translate<Product>(Products, where).Body.ToString().Should().Match(body);

    [Fact]
    public void Every_offered_operator_translates()
    {
        var sample = GraphQLSchemaModel.Build(ModelOf.Build<SampleContext>(), SampleGraphQL.Sets, new GraphQLOptions(), NullLogger.Instance);
        var samples = sample.Find(typeof(Sample))!;

        // A valid literal per scalar type, from the sample's property of every supported type.
        var literals = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (field, literal) in new[]
        {
            ("id", "1"), ("long", "5000000000"), ("short", "2"), ("byte", "3"), ("decimal", "1.25"), ("double", "2.5"),
            ("single", "0.5"), ("bool", "true"), ("text", "\"t\""), ("guid", "\"d1b2c3a4-0000-0000-0000-000000000001\""),
            ("when", "\"2026-12-04T10:00:00+01:00\""), ("day", "\"2026-12-04\""), ("time", "\"10:30:00\""),
            ("span", "\"PT1H30M\""), ("bytes", "\"AQI=\""),
        })
        {
            literals.TryAdd(samples.ScalarByField(field)!.TypeName, literal);
        }

        var entities = new[] { Products, Categories, samples };
        var scalars = entities.SelectMany(e => e.Scalars.Select(s => (Entity: e, Scalar: s))).ToList();
        scalars.Select(s => s.Scalar.TypeName).Distinct().Should().HaveCountGreaterThan(5);

        foreach (var (entity, scalar) in scalars)
        {
            var literal = scalar.Enum is { } enumModel ? enumModel.Values[0].Name : literals.GetValueOrDefault(scalar.TypeName);
            literal.Should().NotBeNull($"the test has a literal of {scalar.TypeName}");
            foreach (var (name, _) in FilterOperators.For(scalar.TypeName))
            {
                var where = $"{{ {scalar.FieldName}: {{ {name}: {literal} }} }}";
                LambdaExpression? predicate = null;
                var act = () => predicate = Translate(entity, where);

                act.Should().NotThrow($"{name} is offered on {scalar.TypeName} ({entity.TypeName}.{scalar.FieldName})");
                predicate.Should().NotBeNull();
                predicate!.Body.NodeType.Should().Be(NodeType(name), where);
            }
        }
    }

    [Fact]
    public void Literals_are_closure_reads_of_the_property_type()
    {
        var predicate = Translate<Product>(Products, "{ id: { eq: 7 }, price: { gt: 1.5 }, status: { eq: OUT_OF_STOCK }, stock: { eq: null } }");

        var literals = Constants(predicate).Should().AllSatisfy(c => c.Type.IsValueType.Should().BeFalse("a value is never a constant")).And.Subject;
        literals.Should().NotBeEmpty();
        var reads = Members(predicate).Where(m => m.Expression is ConstantExpression).ToList();
        reads.Select(r => r.Type).Should().Equal(typeof(int), typeof(decimal), typeof(ProductStatus), typeof(int?));
        reads.Select(Evaluate).Should().Equal(7, 1.5m, ProductStatus.OutOfStock, null);
    }

    [Fact]
    public void Literal_of_every_scalar_is_read_as_its_property_type()
    {
        var schema = GraphQLSchemaModel.Build(ModelOf.Build<SampleContext>(), SampleGraphQL.Sets, new GraphQLOptions(), NullLogger.Instance);
        var where = """
            { id: { eq: 1 }, long: { eq: 5000000000 }, short: { eq: 2 }, byte: { eq: 3 }, decimal: { eq: 1.25 },
              double: { eq: 2.5 }, single: { eq: 0.5 }, bool: { eq: true }, text: { eq: "t" },
              guid: { eq: "d1b2c3a4-0000-0000-0000-000000000001" }, when: { eq: "2026-12-04T10:00:00+01:00" },
              day: { eq: "2026-12-04" }, time: { eq: "10:30:00" }, span: { eq: "PT1H30M" }, bytes: { eq: "AQI=" },
              status: { eq: OUT_OF_STOCK }, maybeInt: { eq: null } }
            """;

        var predicate = WhereTranslator.Translate<Sample>(schema.Find(typeof(Sample))!, Parse(where), new GraphQLOptions());

        // Arrays compare by reference; the bytes are compared as base64.
        Members(predicate).Where(m => m.Expression is ConstantExpression).Select(Evaluate)
            .Select(v => v is byte[] bytes ? Convert.ToBase64String(bytes) : v).Should().Equal(
            1,
            5000000000L,
            (short)2,
            (byte)3,
            1.25m,
            2.5,
            0.5f,
            true,
            "t",
            Guid.Parse("d1b2c3a4-0000-0000-0000-000000000001"),
            new DateTimeOffset(2026, 12, 4, 10, 0, 0, TimeSpan.FromHours(1)),
            new DateOnly(2026, 12, 4),
            new TimeOnly(10, 30),
            TimeSpan.FromMinutes(90),
            "AQI=",
            ProductStatus.OutOfStock,
            null);
    }

    [Theory]
    [InlineData("{ bool: { gt: false } }", "gt", "bool")]
    [InlineData("{ guid: { lte: \"d1b2c3a4-0000-0000-0000-000000000001\" } }", "lte", "guid")]
    [InlineData("{ bytes: { gte: \"AQI=\" } }", "gte", "bytes")]
    [InlineData("{ id: { contains: 1 } }", "contains", "id")]
    public void Operation_the_type_does_not_offer_is_refused(string where, string operation, string property)
    {
        var schema = GraphQLSchemaModel.Build(ModelOf.Build<SampleContext>(), SampleGraphQL.Sets, new GraphQLOptions(), NullLogger.Instance);

        var act = () => WhereTranslator.Translate<Sample>(schema.Find(typeof(Sample))!, Parse(where), new GraphQLOptions());

        act.Should().Throw<GraphQLBadRequestException>().WithMessage($"*'{operation}'*OperationFilterInput*", property);
    }

    [Fact]
    public void Enum_value_from_a_variable_arrives_as_a_string()
    {
        var where = new ObjectValueNode(new ObjectFieldNode("status", new ObjectValueNode(new ObjectFieldNode("eq", "OUT_OF_STOCK"))));

        var predicate = WhereTranslator.Translate<Product>(Products, where, new GraphQLOptions());

        Evaluate((MemberExpression)((BinaryExpression)predicate.Body).Right).Should().Be(ProductStatus.OutOfStock);
    }

    [Theory]
    [InlineData("{ status: { eq: OutOfStock } }")] // the CLR name is not a GraphQL value name
    [InlineData("{ status: { eq: NOPE } }")]
    [InlineData("{ id: { eq: 5000000000 } }")]
    [InlineData("{ id: { eq: \"one\" } }")]
    public void Value_that_does_not_fit_is_refused(string where)
    {
        var act = () => Translate<Product>(Products, where);

        act.Should().Throw<GraphQLBadRequestException>().WithMessage("*not*");
    }

    [Theory]
    [InlineData("{ id: { eq: null } }", "*'id' of Product cannot be null*")] // Review Focus 3
    [InlineData("{ id: { neq: null } }", "*'id' of Product cannot be null*")]
    [InlineData("{ name: { eq: null } }", "*'name' of Product cannot be null*")]
    [InlineData("{ stock: { gt: null } }", "*'gt' on property 'stock'*cannot take null*")]
    [InlineData("{ name: { contains: null } }", "*'contains' on property 'name'*cannot take null*")]
    public void Null_without_a_meaning_is_refused(string where, string message)
    {
        var act = () => Translate<Product>(Products, where);

        act.Should().Throw<GraphQLBadRequestException>().WithMessage(message);
    }

    [Theory]
    [InlineData("{ name: null }")]
    [InlineData("{ and: null, category: null, stockLevels: null }")]
    [InlineData("{ stockLevels: { some: null } }")]
    [InlineData("{}")]
    public void Null_fields_and_empty_objects_are_no_condition(string where)
        => Translate<Product>(Products, where).Body.ToString().Should().Be("True");

    [Fact]
    public void Reference_member_is_a_member_chain()
        => Translate<Product>(Products, "{ category: { name: { eq: \"Tools\" } } }").Body.ToString()
            .Should().Match("(e.Category.Name == " + Value + ")");

    [Theory]
    [InlineData("{ category: { eq: null } }", "(e.Category == null)")]
    [InlineData("{ category: { neq: null } }", "Not((e.Category == null))")]
    [InlineData("{ category: { eq: { name: { eq: \"x\" } } } }", "((e.Category != null) AndAlso (e.Category.Name == " + Value + "))")]
    [InlineData("{ category: { neq: { name: { eq: \"x\" } } } }", "Not(((e.Category != null) AndAlso (e.Category.Name == " + Value + ")))")]
    public void Reference_compared_with_null_or_a_filter(string where, string body)
    {
        var predicate = Translate<Product>(Products, where);

        predicate.Body.ToString().Should().Match(body);

        // The guard accepts an entity only in a comparison with the null constant itself.
        Constants(predicate).Where(c => c.Type == typeof(Category)).Should().AllSatisfy(c => c.Value.Should().BeNull());
    }

    [Theory]
    [InlineData("{ products: { some: { price: { gt: 5 } } } }", "e.Products.Any(element => (element.Price > " + Value + "))")]
    [InlineData("{ products: { all: { price: { gt: 5 } } } }", "e.Products.All(element => (element.Price > " + Value + "))")]
    [InlineData("{ products: { none: { price: { gt: 5 } } } }", "Not(e.Products.Any(element => (element.Price > " + Value + ")))")]
    [InlineData("{ products: { some: {} } }", "e.Products.Any()")]
    [InlineData("{ products: { none: {} } }", "Not(e.Products.Any())")]
    [InlineData("{ products: { all: {} } }", "True")]
    [InlineData("{ products: { some: { category: { name: { eq: \"x\" } } } } }", "e.Products.Any(element => (element.Category.Name == " + Value + "))")]
    [InlineData("{ products: { some: { stockLevels: { some: { quantity: { gt: 0 } } } } } }", "e.Products.Any(element => element.StockLevels.Any(element => (element.Quantity > " + Value + ")))")]
    public void Quantifiers_over_a_collection(string where, string body)
        => Translate<Category>(Categories, where).Body.ToString().Should().Match(body);

    [Fact]
    public void Every_lambda_has_a_parameter_of_its_own()
    {
        // Rewriter rule 9: a parameter object is bound once in the whole tree, even by sibling lambdas.
        const string where = "{ products: { some: { id: { eq: 1 } }, all: { id: { gt: 0 } }, none: { stockLevels: { some: { quantity: { eq: 0 } } } } }, "
            + "or: [{ products: { some: { name: { eq: \"a\" } } } }, { products: { some: { name: { eq: \"b\" } } } }] }";
        var predicate = Translate<Category>(Categories, where);

        var lambdas = Lambdas(predicate);
        lambdas.Should().HaveCount(7);
        lambdas.SelectMany(l => l.Parameters).Should().OnlyHaveUniqueItems();
    }

    [Theory]
    [InlineData("{ and: [{ id: { eq: 1 } }, { name: { eq: \"a\" } }] }", "((e.Id == " + Value + ") AndAlso (e.Name == " + Value + "))")]
    [InlineData("{ or: [{ id: { eq: 1 } }, { name: { eq: \"a\" } }] }", "((e.Id == " + Value + ") OrElse (e.Name == " + Value + "))")]
    [InlineData("{ or: [{ id: { eq: 1 } }, { and: [{ name: { startsWith: \"S\" } }, { price: { lt: 3 } }] }] }", "((e.Id == " + Value + ") OrElse (e.Name.StartsWith(" + Value + ") AndAlso (e.Price < " + Value + ")))")]
    [InlineData("{ or: { id: { eq: 1 } } }", "(e.Id == " + Value + ")")] // a single object stands for a list of one
    [InlineData("{ and: [] }", "True")]
    [InlineData("{ or: [] }", "False")]
    [InlineData("{ or: [{ id: { eq: 1 } }], name: { eq: \"a\" } }", "((e.Id == " + Value + ") AndAlso (e.Name == " + Value + "))")]
    public void And_and_or_nest(string where, string body)
        => Translate<Product>(Products, where).Body.ToString().Should().Match(body);

    [Fact]
    public void And_or_and_quantifiers_select_what_they_say_in_memory()
    {
        var tools = new Category { Id = 1, Name = "Tools" };
        var saw = new Product { Id = 1, Name = "Saw", Price = 20, Category = tools, Status = ProductStatus.Active };
        var drill = new Product { Id = 2, Name = "Drill", Price = 30, Category = tools, Status = ProductStatus.OutOfStock, Stock = 4 };
        tools.Products.AddRange([saw, drill]);
        var garden = new Category { Id = 2, Name = "Garden" };
        var rake = new Product { Id = 3, Name = "Rake", Price = 5, Category = garden, Stock = 0 };
        garden.Products.Add(rake);
        Product[] products = [saw, drill, rake];

        Names(products, "{ or: [{ price: { gte: 30 } }, { name: { startsWith: \"R\" } }] }").Should().Equal("Drill", "Rake");
        Names(products, "{ status: { gt: ACTIVE } }").Should().Equal("Drill");
        Names(products, "{ stock: { eq: null } }").Should().Equal("Saw");
        Names(products, "{ name: { lt: \"Rake\" } }").Should().Equal("Drill");
        Names(products, "{ category: { name: { eq: \"Tools\" } }, name: { endsWith: \"w\" } }").Should().Equal("Saw");
        new[] { tools, garden }.AsQueryable().Where(Translate<Category>(Categories, "{ products: { all: { price: { gt: 10 } } } }"))
            .Select(c => c.Name).Should().Equal("Tools");
        new[] { tools, garden }.AsQueryable().Where(Translate<Category>(Categories, "{ products: { none: { stock: { neq: null } } } }"))
            .Select(c => c.Name).Should().BeEmpty();
    }

    [Fact]
    public void Depth_at_the_limit_is_accepted_and_one_deeper_is_refused()
    {
        var options = new GraphQLOptions { MaxFilterDepth = 3 };

        // The operation is on level 3: inside two elements of and.
        var within = () => WhereTranslator.Translate<Product>(Products, Parse("{ and: [{ and: [{ id: { eq: 1 } }] }] }"), options);
        var over = () => WhereTranslator.Translate<Product>(Products, Parse("{ and: [{ and: [{ or: [{ id: { eq: 1 } }] }] }] }"), options);
        var navigating = () => WhereTranslator.Translate<Product>(
            Products, Parse("{ category: { products: { some: { category: { name: { eq: \"x\" } } } } } }"), options);

        within.Should().NotThrow();
        over.Should().Throw<GraphQLBadRequestException>().WithMessage("*nested more than 3 levels*");
        navigating.Should().Throw<GraphQLBadRequestException>().WithMessage("*nested more than 3 levels*");
    }

    [Fact]
    public void Default_depth_limit_is_the_option_default()
    {
        var limit = new GraphQLOptions().MaxFilterDepth;

        var within = () => Translate<Product>(Products, Nested(limit - 1));
        var over = () => Translate<Product>(Products, Nested(limit));

        within.Should().NotThrow();
        over.Should().Throw<GraphQLBadRequestException>().WithMessage($"*nested more than {limit} levels*");

        static string Nested(int ands) => string.Concat(Enumerable.Repeat("{ and: [", ands)) + "{ id: { eq: 1 } }" + string.Concat(Enumerable.Repeat("] }", ands));
    }

    [Fact]
    public void Node_count_at_the_limit_is_accepted_and_one_more_is_refused()
    {
        var options = new GraphQLOptions { MaxFilterNodes = 9 };

        // or, its three elements, four operations and a navigation: nine nodes.
        var within = () => WhereTranslator.Translate<Product>(
            Products, Parse("{ or: [{ id: { eq: 1 } }, { id: { eq: 2, neq: 3 } }, { category: { name: { eq: \"x\" } } }] }"), options);
        var over = () => WhereTranslator.Translate<Product>(
            Products, Parse("{ or: [{ id: { eq: 1 } }, { id: { eq: 2, neq: 3 } }, { category: { name: { eq: \"x\" }, id: { eq: 1 } } }] }"), options);

        within.Should().NotThrow();
        over.Should().Throw<GraphQLBadRequestException>().WithMessage("*more than 9 nodes*");
    }

    [Fact]
    public void Default_node_limit_is_the_option_default()
    {
        var limit = new GraphQLOptions().MaxFilterNodes;

        // or, then an element and an operation each: 1 + 2n nodes.
        var within = () => Translate<Product>(Products, Or((limit - 1) / 2));
        var over = () => Translate<Product>(Products, Or(((limit - 1) / 2) + 1));

        within.Should().NotThrow();
        over.Should().Throw<GraphQLBadRequestException>().WithMessage($"*more than {limit} nodes*");

        static string Or(int operations) => "{ or: [" + string.Join(", ", Enumerable.Range(1, operations).Select(i => $"{{ id: {{ eq: {i} }} }}")) + "] }";
    }

    [Theory]
    [InlineData("and", "{}")]
    [InlineData("or", "{}")]
    [InlineData("and", "{ name: {} }")]
    public void Empty_elements_and_operation_objects_count_as_nodes(string logical, string element)
    {
        var limit = new GraphQLOptions().MaxFilterNodes;

        // The logical node and one node per element (and per empty operation object): more than the limit.
        var where = $"{{ {logical}: [" + string.Join(", ", Enumerable.Repeat(element, limit)) + "] }";
        var act = () => Translate<Product>(Products, where);

        act.Should().Throw<GraphQLBadRequestException>().WithMessage($"*more than {limit} nodes*");
    }

    [Fact]
    public void Empty_operation_objects_count_as_nodes()
    {
        var options = new GraphQLOptions { MaxFilterNodes = 2 };

        var within = () => WhereTranslator.Translate<Product>(Products, Parse("{ name: {}, id: {} }"), options);
        var over = () => WhereTranslator.Translate<Product>(Products, Parse("{ name: {}, id: {}, price: {} }"), options);

        within.Should().NotThrow();
        over.Should().Throw<GraphQLBadRequestException>().WithMessage("*more than 2 nodes*");
    }

    [Fact]
    public void Navigation_count_at_the_limit_is_accepted_and_one_more_is_refused()
    {
        var options = new GraphQLOptions { MaxFilterNavigations = 3 };

        // category, some and the second category: three navigations.
        var within = () => WhereTranslator.Translate<Product>(
            Products, Parse("{ category: { products: { some: { category: { id: { eq: 1 } } } } } }"), options);
        var over = () => WhereTranslator.Translate<Product>(
            Products, Parse("{ category: { products: { some: { category: { id: { eq: 1 } } } } }, stockLevels: { none: {} } }"), options);

        within.Should().NotThrow();
        over.Should().Throw<GraphQLBadRequestException>().WithMessage("*more than 3 navigations*");
    }

    [Fact]
    public void Default_navigation_limit_is_the_option_default()
    {
        var limit = new GraphQLOptions().MaxFilterNavigations;

        var within = () => Translate<Product>(Products, Chain(limit));
        var over = () => Translate<Product>(Products, Chain(limit + 1));

        within.Should().NotThrow();
        over.Should().Throw<GraphQLBadRequestException>().WithMessage($"*more than {limit} navigations*");

        // One navigation per element of and, so that depth stays low.
        static string Chain(int count) => "{ and: [" + string.Join(", ", Enumerable.Range(1, count).Select(_ => "{ category: { id: { eq: 1 } } }")) + "] }";
    }

    [Fact]
    public void Limits_are_checked_before_anything_is_built()
    {
        // The null on a non-nullable property comes first, but the argument is refused for its depth.
        var options = new GraphQLOptions { MaxFilterDepth = 1 };

        var act = () => WhereTranslator.Translate<Product>(Products, Parse("{ id: { eq: null }, and: [{ id: { eq: 1 } }] }"), options);

        act.Should().Throw<GraphQLBadRequestException>().WithMessage("*nested more than 1 levels*");
    }

    [Fact]
    public void Argument_must_be_an_object_of_the_entity_type()
    {
        var notObject = () => WhereTranslator.Translate<Product>(Products, new IntValueNode(1), new GraphQLOptions());
        var otherType = () => WhereTranslator.Translate<Category>(Products, Parse("{}"), new GraphQLOptions());
        var unknown = () => Translate<Product>(Products, "{ nope: { eq: 1 } }");

        notObject.Should().Throw<GraphQLBadRequestException>().WithMessage("*'where' must be an object of ProductFilterInput*");
        otherType.Should().Throw<ArgumentException>().WithParameterName("entity");
        unknown.Should().Throw<GraphQLBadRequestException>().WithMessage("*'nope'*ProductFilterInput*");
    }

    private static LambdaExpression Translate(GraphQLSchemaModel.Entity entity, string where)
        => entity.ClrType == typeof(Product)
            ? Translate<Product>(entity, where)
            : entity.ClrType == typeof(Category)
                ? Translate<Category>(entity, where)
                : Translate<Sample>(entity, where);

    private static ExpressionType NodeType(string operation) => operation switch
    {
        "eq" => ExpressionType.Equal,
        "neq" => ExpressionType.NotEqual,
        "gt" => ExpressionType.GreaterThan,
        "gte" => ExpressionType.GreaterThanOrEqual,
        "lt" => ExpressionType.LessThan,
        "lte" => ExpressionType.LessThanOrEqual,
        _ => ExpressionType.Call,
    };

    private static Expression<Func<T, bool>> Translate<T>(GraphQLSchemaModel.Entity entity, string where)
        where T : class
        => WhereTranslator.Translate<T>(entity, Parse(where), new GraphQLOptions());

    private static IValueNode Parse(string value) => Utf8GraphQLParser.Syntax.ParseField($"f(where: {value})").Arguments[0].Value;

    private static string[] Names(Product[] products, string where)
        => [.. products.AsQueryable().Where(Translate<Product>(Products, where)).Select(p => p.Name)];

    private static object? Evaluate(MemberExpression read)
        => Expression.Lambda<Func<object?>>(Expression.Convert(read, typeof(object))).Compile()();

    private static List<ConstantExpression> Constants(Expression expression) => Collect<ConstantExpression>(expression);

    private static List<MemberExpression> Members(Expression expression) => Collect<MemberExpression>(expression);

    private static List<LambdaExpression> Lambdas(Expression expression) => Collect<LambdaExpression>(expression);

    private static List<TNode> Collect<TNode>(Expression expression)
        where TNode : Expression
    {
        var collector = new Collector<TNode>();
        collector.Visit(expression);
        return collector.Found;
    }

    private sealed class Collector<TNode> : ExpressionVisitor
        where TNode : Expression
    {
        public List<TNode> Found { get; } = [];

        public override Expression? Visit(Expression? node)
        {
            if (node is TNode found)
            {
                Found.Add(found);
            }

            return base.Visit(node);
        }
    }
}
