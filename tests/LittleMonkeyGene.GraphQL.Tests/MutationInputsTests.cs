using HotChocolate.Language;
using LittleMonkeyGene.GraphQL.Tests.Models;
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

    private static GraphQLSchemaModel VoucherSchema()
        => GraphQLSchemaModel.Build(ModelOf.Build<VoucherContext>(), VoucherGraphQL.Sets, new GraphQLOptions(), NullLogger.Instance);

    private static ObjectValueNode Parse(string text) => (ObjectValueNode)Utf8GraphQLParser.Syntax.ParseValueLiteral(text, constant: true);
}
