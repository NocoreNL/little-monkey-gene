using HotChocolate.Language;
using LittleMonkeyGene.GraphQL.Tests.Models;
using LittleMonkeyGene.Testing;
using Microsoft.Extensions.Logging.Abstractions;

namespace LittleMonkeyGene.GraphQL.Tests;

public sealed class MutationInputsTests
{
    [Fact]
    public void Property_named_concurrencyToken_on_an_entity_without_concurrency_is_an_update_input()
    {
        var voucher = VoucherSchema().Find(typeof(Voucher))!;

        voucher.HasConcurrency.Should().BeFalse();
        voucher.UpdateInputs.Select(s => s.FieldName).Should().Equal("concurrencyToken");
        var values = MutationInputs.Values(voucher, Parse("""{ id: 1, concurrencyToken: "x" }"""));

        values.Should().ContainSingle();
        values[0].Property.Name.Should().Be("ConcurrencyToken");
        values[0].Value.Should().Be("x");
    }

    [Fact]
    public void Token_field_of_an_entity_with_concurrency_is_not_a_value()
    {
        var account = GraphQLSchemaModel.Build(ModelOf.Build<LedgerContext>(), LedgerGraphQL.Sets, new GraphQLOptions(), NullLogger.Instance)
            .Find(typeof(Account))!;

        var values = MutationInputs.Values(account, Parse("""{ id: 1, balance: 2, concurrencyToken: "x" }"""));

        values.Select(v => v.Property.Name).Should().Equal("Balance");
    }

    [Fact]
    public void Insert_values_keep_the_key_fields_of_a_key_that_is_not_generated()
    {
        var stock = ShopSchema().Find(typeof(StockLevel))!;

        var values = MutationInputs.InsertValues(stock, Parse("""{ productId: 1, warehouse: "A", quantity: 3 }"""));

        values.Select(v => v.Property.Name).Should().Equal("ProductId", "Warehouse", "Quantity");
        values.Select(v => v.Value).Should().Equal(1, "A", 3);
    }

    [Fact]
    public void Insert_values_keep_concurrencyToken_as_a_value_on_an_entity_without_concurrency()
    {
        var voucher = VoucherSchema().Find(typeof(Voucher))!;

        var values = MutationInputs.InsertValues(voucher, Parse("""{ concurrencyToken: "x" }"""));

        values.Should().ContainSingle();
        values[0].Property.Name.Should().Be("ConcurrencyToken");
        values[0].Value.Should().Be("x");
    }

    [Fact]
    public void Insert_values_refuse_a_field_of_another_input_type()
    {
        var stock = ShopSchema().Find(typeof(StockLevel))!;

        var read = () => MutationInputs.InsertValues(stock, Parse("""{ nope: 1 }"""));

        read.Should().Throw<GraphQLBadRequestException>().WithMessage("The field 'nope' is not a field of CreateStockLevelInput.");
    }

    [Fact]
    public void Key_is_read_in_key_order_and_converted()
    {
        var stock = ShopSchema().Find(typeof(StockLevel))!;
        var input = Parse("""{ warehouse: "A", productId: 1 }""");

        var key = MutationInputs.Key(stock, MutationInputs.Field(input), MutationInputs.KeyFieldRequired(stock));

        key.Select(k => k.Property.Name).Should().Equal("ProductId", "Warehouse");
        key.Select(k => k.Value).Should().Equal(1, "A");
    }

    [Theory]
    [InlineData("""{ warehouse: "A" }""")]
    [InlineData("""{ productId: null, warehouse: "A" }""")]
    public void Key_field_missing_or_null_is_refused_in_the_mutation_wording(string text)
    {
        var stock = ShopSchema().Find(typeof(StockLevel))!;
        var input = Parse(text);

        var read = () => MutationInputs.Key(stock, MutationInputs.Field(input), MutationInputs.KeyFieldRequired(stock));

        read.Should().Throw<GraphQLBadRequestException>().WithMessage("The key field 'productId' of StockLevel is required.");
    }

    [Fact]
    public void Key_argument_missing_is_refused_in_the_words_the_caller_gives()
    {
        var stock = ShopSchema().Find(typeof(StockLevel))!;

        var read = () => MutationInputs.Key(
            stock,
            name => name == "productId" ? new IntValueNode(1) : null,
            scalar => $"The key argument '{scalar.FieldName}' of stockOf is required.");

        read.Should().Throw<GraphQLBadRequestException>().WithMessage("The key argument 'warehouse' of stockOf is required.");
    }

    private static GraphQLSchemaModel ShopSchema()
        => GraphQLSchemaModel.Build(ModelOf.Build<ShopContext>(), ShopGraphQL.Sets, new GraphQLOptions(), NullLogger.Instance);

    private static GraphQLSchemaModel VoucherSchema()
        => GraphQLSchemaModel.Build(ModelOf.Build<VoucherContext>(), VoucherGraphQL.Sets, new GraphQLOptions(), NullLogger.Instance);

    private static ObjectValueNode Parse(string text) => (ObjectValueNode)Utf8GraphQLParser.Syntax.ParseValueLiteral(text, constant: true);
}
