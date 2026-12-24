using System.Linq.Expressions;
using System.Text;
using LittleMonkeyGene.GraphQL.Tests.Models;

namespace LittleMonkeyGene.GraphQL.Tests.Query;

/// <summary>
/// Encodes and decodes cursors, and builds keyset predicates over the test shop's descriptors: their shapes, and what
/// they select from rows ordered the way SQLite orders them (NULL first ascending, last descending).
/// </summary>
public sealed class CursorTests
{
    private const string Signature = "price:DESC|id:ASC";

    // The ToString of a literal: a field read on a closure constant.
    private const string Value = "value(*).value";

    public static TheoryData<Type, object?> Values => new()
    {
        { typeof(int), 42 },
        { typeof(int), int.MinValue },
        { typeof(long), 5_000_000_000L },
        { typeof(short), (short)-7 },
        { typeof(byte), (byte)200 },
        { typeof(decimal), 12345678901234567.8901m },
        { typeof(decimal), -0.0000001m },
        { typeof(double), 0.1 },
        { typeof(double), -1.5e300 },
        { typeof(float), 1.1f },
        { typeof(bool), true },
        { typeof(string), "Saw \"quoted\" é \U0001F600" },
        { typeof(string), string.Empty },
        { typeof(string), null },
        { typeof(Guid), Guid.Parse("d1b2c3a4-1111-2222-3333-444455556666") },
        { typeof(DateTimeOffset), new DateTimeOffset(2026, 12, 4, 10, 30, 15, 123, TimeSpan.FromHours(-5)).AddTicks(4567) },
        { typeof(DateOnly), new DateOnly(2026, 12, 4) },
        { typeof(TimeOnly), new TimeOnly(23, 59, 58, 999).Add(TimeSpan.FromTicks(1234)) },
        { typeof(TimeSpan), new TimeSpan(3, 4, 5, 6, 789).Add(TimeSpan.FromTicks(1234)) },
        { typeof(TimeSpan), TimeSpan.FromMinutes(-90) },
        { typeof(ProductStatus), ProductStatus.OutOfStock },
        { typeof(ProductStatus?), ProductStatus.OutOfStock },
        { typeof(ProductStatus?), null },
        { typeof(int?), 3 },
        { typeof(int?), null },
        { typeof(Guid?), null },
    };

    private static EntityProperty<Product> Id => ShopGraphQL.Products.FindProperty("Id")!;

    private static EntityProperty<Product> Name => ShopGraphQL.Products.FindProperty("Name")!;

    private static EntityProperty<Product> Price => ShopGraphQL.Products.FindProperty("Price")!;

    private static EntityProperty<Product> Status => ShopGraphQL.Products.FindProperty("Status")!;

    private static EntityProperty<Product> Stock => ShopGraphQL.Products.FindProperty("Stock")!;

    [Theory]
    [MemberData(nameof(Values), DisableDiscoveryEnumeration = true)]
    public void Value_round_trips(Type type, object? value)
    {
        var cursor = CursorCodec.Encode(Signature, [value, 7]);

        var decoded = CursorCodec.Decode(cursor, Signature, [type, typeof(int)]);

        decoded.Should().HaveCount(2);
        decoded[0].Should().Be(value);
        decoded[0]?.GetType().Should().Be(Nullable.GetUnderlyingType(type) ?? type);
        decoded[1].Should().Be(7);
    }

    [Fact]
    public void Cursor_is_base64url_of_a_json_array_led_by_the_signature()
    {
        var cursor = CursorCodec.Encode(Signature, [1.5m, 3]);

        cursor.Should().MatchRegex("^[A-Za-z0-9_-]+$");
        Encoding.UTF8.GetString(System.Buffers.Text.Base64Url.DecodeFromChars(cursor)).Should().StartWith($"[\"{Signature}\",");
    }

    [Fact]
    public void Signature_names_each_column_and_its_direction()
        => CursorCodec.Signature([("price", true), ("id", false)]).Should().Be(Signature);

    [Theory]
    [InlineData("not a cursor!")]
    [InlineData("")]
    [InlineData("eyJh")] // {"a
    [InlineData("e30")] // {}
    [InlineData("W10")] // []
    [InlineData("WzFd")] // [1]
    public void Malformed_cursor_is_refused(string cursor)
    {
        var act = () => CursorCodec.Decode(cursor, Signature, [typeof(decimal), typeof(int)]);

        act.Should().Throw<GraphQLBadRequestException>().WithMessage("The cursor does not belong to this ordering.");
    }

    [Fact]
    public void Tampered_cursor_is_refused()
    {
        var cursor = CursorCodec.Encode(Signature, [1.5m, 3]);
        var tampered = cursor[..^2] + (cursor[^2] == 'A' ? 'B' : 'A') + cursor[^1];

        var act = () => CursorCodec.Decode(tampered, Signature, [typeof(decimal), typeof(int)]);

        act.Should().Throw<GraphQLBadRequestException>().WithMessage("The cursor does not belong to this ordering.");
    }

    [Fact]
    public void Cursor_of_another_ordering_is_refused()
    {
        var cursor = CursorCodec.Encode("id:ASC", [3]);

        var act = () => CursorCodec.Decode(cursor, "name:ASC|id:ASC", [typeof(string), typeof(int)]);

        act.Should().Throw<GraphQLBadRequestException>().WithMessage("The cursor does not belong to this ordering.");
    }

    [Fact]
    public void Cursor_of_the_same_columns_in_another_direction_is_refused()
    {
        var cursor = CursorCodec.Encode("price:ASC|id:ASC", [1.5m, 3]);

        var act = () => CursorCodec.Decode(cursor, Signature, [typeof(decimal), typeof(int)]);

        act.Should().Throw<GraphQLBadRequestException>().WithMessage("The cursor does not belong to this ordering.");
    }

    [Theory]
    [InlineData("\"x\"", typeof(int))]
    [InlineData("1.5", typeof(int))]
    [InlineData("5000000000", typeof(int))]
    [InlineData("300", typeof(byte))]
    [InlineData("null", typeof(int))]
    [InlineData("true", typeof(string))]
    [InlineData("1", typeof(string))]
    [InlineData("\"not a guid\"", typeof(Guid))]
    [InlineData("\"Retired\"", typeof(ProductStatus))]
    [InlineData("\"1\"", typeof(ProductStatus))]
    [InlineData("1", typeof(ProductStatus))]
    [InlineData("\"2026-13-01\"", typeof(DateOnly))]
    [InlineData("[1]", typeof(int))]
    [InlineData("{}", typeof(int))]
    [InlineData("\"\\uD800\"", typeof(string))]
    [InlineData("1e400", typeof(decimal))]
    [InlineData("1e400", typeof(double))]
    [InlineData("99999999999999999999", typeof(long))]
    public void Value_of_the_wrong_type_is_refused(string json, Type type)
    {
        var cursor = Raw($"[\"{Signature}\",{json},3]");

        var act = () => CursorCodec.Decode(cursor, Signature, [type, typeof(int)]);

        act.Should().Throw<GraphQLBadRequestException>().WithMessage("The cursor does not belong to this ordering.");
    }

    [Theory]
    [InlineData("[\"price:DESC|id:ASC\",1.5]")]
    [InlineData("[\"price:DESC|id:ASC\",1.5,3,4]")]
    [InlineData("[1.5,3]")]
    [InlineData("[null,1.5,3]")]
    [InlineData("[\"\\uD800\",1.5,3]")]
    public void Wrong_number_of_values_or_no_signature_is_refused(string json)
    {
        var act = () => CursorCodec.Decode(Raw(json), Signature, [typeof(decimal), typeof(int)]);

        act.Should().Throw<GraphQLBadRequestException>().WithMessage("The cursor does not belong to this ordering.");
    }

    [Fact]
    public void Ascending_key_alone()
        => Keyset((Id, false), 5).Body.ToString().Should().Match($"(e.Id > {Value})");

    [Fact]
    public void Descending_column_then_key()
        => Keyset((Price, true), 1.5m, (Id, false), 5).Body.ToString().Should().Match(
            $"((e.Price < {Value}) OrElse ((e.Price == {Value}) AndAlso (e.Id > {Value})))");

    [Fact]
    public void Strings_compare_through_string_Compare_and_enums_through_their_numbers()
    {
        Keyset((Name, false), "Saw", (Id, false), 5).Body.ToString().Should().Match(
            $"((Compare(e.Name, {Value}) > 0) OrElse ((e.Name == {Value}) AndAlso (e.Id > {Value})))");
        Keyset((Status, true), ProductStatus.OutOfStock, (Id, false), 5).Body.ToString().Should().Match(
            $"((Convert(e.Status, Int32) < Convert({Value}, Int32)) OrElse ((e.Status == {Value}) AndAlso (e.Id > {Value})))");
    }

    [Fact]
    public void Nullable_ascending_with_a_value_leaves_the_nulls_before_it()
        => Keyset((Stock, false), 3, (Id, false), 5).Body.ToString().Should().Match(
            $"((e.Stock > {Value}) OrElse ((e.Stock == {Value}) AndAlso (e.Id > {Value})))");

    [Fact]
    public void Nullable_ascending_after_a_null_takes_every_value()
        => Keyset((Stock, false), null, (Id, false), 5).Body.ToString().Should().Match(
            $"((e.Stock != null) OrElse ((e.Stock == null) AndAlso (e.Id > {Value})))");

    [Fact]
    public void Nullable_descending_with_a_value_takes_the_nulls_after_it()
        => Keyset((Stock, true), 3, (Id, false), 5).Body.ToString().Should().Match(
            $"(((e.Stock < {Value}) OrElse (e.Stock == null)) OrElse ((e.Stock == {Value}) AndAlso (e.Id > {Value})))");

    [Fact]
    public void Nullable_descending_after_a_null_takes_only_nulls()
        => Keyset((Stock, true), null, (Id, false), 5).Body.ToString().Should().Match(
            $"((e.Stock == null) AndAlso (e.Id > {Value}))");

    [Fact]
    public void Composite_key()
    {
        var properties = ShopGraphQL.StockLevels;
        var predicate = KeysetPredicate.Build<StockLevel>(
            [(properties.FindProperty("ProductId")!, false), (properties.FindProperty("Warehouse")!, false)],
            [3, "B"]);

        predicate.Body.ToString().Should().Match(
            $"((e.ProductId > {Value}) OrElse ((e.ProductId == {Value}) AndAlso (Compare(e.Warehouse, {Value}) > 0)))");
    }

    [Fact]
    public void Values_are_closure_reads_never_constants()
    {
        var predicate = Keyset((Price, true), 1.5m, (Name, false), "Saw", (Id, false), 5);

        // The only value constants are string.Compare's 0, from the compiler.
        Collect<ConstantExpression>(predicate.Body).Where(c => c.Type.IsValueType).Select(c => c.Value).Should().Equal(0);
        Collect<MemberExpression>(predicate.Body).Where(m => m.Expression is ConstantExpression).Should().HaveCount(5);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Keyset_after_each_row_selects_exactly_the_rows_that_follow_it(bool descending)
    {
        // Stock has nulls and ties, Name ties too; the key breaks every tie.
        Product[] rows =
        [
            new() { Id = 1, Name = "b", Stock = null, Price = 2m },
            new() { Id = 2, Name = "a", Stock = 1, Price = 1m },
            new() { Id = 3, Name = "b", Stock = 1, Price = 1m },
            new() { Id = 4, Name = "c", Stock = 2, Price = 3m },
            new() { Id = 5, Name = "a", Stock = null, Price = 2m },
            new() { Id = 6, Name = "c", Stock = 3, Price = 1m },
        ];

        // SQLite: NULL sorts first ascending and last descending.
        var byStock = descending
            ? rows.OrderBy(r => r.Stock is null).ThenByDescending(r => r.Stock).ThenBy(r => r.Name, StringComparer.Ordinal).ThenBy(r => r.Id)
            : rows.OrderBy(r => r.Stock is not null).ThenBy(r => r.Stock).ThenBy(r => r.Name, StringComparer.Ordinal).ThenBy(r => r.Id);
        var ordered = byStock.ToList();
        IReadOnlyList<(EntityProperty<Product>, bool)> columns = [(Stock, descending), (Name, false), (Id, false)];

        for (var i = 0; i < ordered.Count; i++)
        {
            var row = ordered[i];
            var predicate = KeysetPredicate.Build(columns, [row.Stock, row.Name, row.Id]).Compile();

            rows.Where(predicate).Select(r => r.Id).Should().BeEquivalentTo(
                ordered.Skip(i + 1).Select(r => r.Id),
                $"after row {row.Id} at position {i}");
        }
    }

    [Fact]
    public void Value_that_does_not_fit_its_column_is_refused()
    {
        var act = () => KeysetPredicate.Build<Product>([(Id, false)], ["x"]);

        act.Should().Throw<GraphQLBadRequestException>();
    }

    private static Expression<Func<Product, bool>> Keyset(params object?[] pairs)
    {
        var columns = new List<(EntityProperty<Product>, bool)>();
        var values = new List<object?>();
        for (var i = 0; i < pairs.Length; i += 2)
        {
            columns.Add(((EntityProperty<Product>, bool))pairs[i]!);
            values.Add(pairs[i + 1]);
        }

        return KeysetPredicate.Build(columns, values);
    }

    private static string Raw(string json) => System.Buffers.Text.Base64Url.EncodeToString(Encoding.UTF8.GetBytes(json));

    private static List<TNode> Collect<TNode>(Expression expression)
        where TNode : Expression
    {
        var found = new List<TNode>();
        new Collector<TNode>(found).Visit(expression);
        return found;
    }

    private sealed class Collector<TNode>(List<TNode> found) : ExpressionVisitor
        where TNode : Expression
    {
        public override Expression? Visit(Expression? node)
        {
            if (node is TNode typed)
            {
                found.Add(typed);
            }

            return base.Visit(node);
        }
    }
}
