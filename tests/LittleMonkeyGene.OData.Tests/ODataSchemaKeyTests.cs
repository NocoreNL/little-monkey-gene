using LittleMonkeyGene.OData.Tests.Models;
using LittleMonkeyGene.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.OData.UriParser;

namespace LittleMonkeyGene.OData.Tests;

/// <summary>
/// Pins that the schema takes the parts of a key in primary-key order, whatever the order of the URL.
/// </summary>
public sealed class ODataSchemaKeyTests
{
    private static readonly ODataSchema Schema = EdmModelFactory.Build(
        ModelOf.Build<LedgerContext>(),
        LedgerOData.Sets,
        NullLogger.Instance,
        "LittleMonkeyGene.OData.Tests.Models");

    private static EntitySet LineItems => Schema.FindSet(typeof(LineItem))!;

    [Fact]
    public void Key_parts_written_out_of_order_come_in_primary_key_order()
    {
        var parts = Schema.KeyParts(LineItems, Key(("LineNo", 2), ("OrderNo", 1)));

        parts.Select(p => p.Property.Name).Should().Equal("OrderNo", "LineNo");
        parts.Select(p => p.Value).Should().Equal(1, 2);
    }

    [Fact]
    public void Key_written_out_of_order_is_packed_in_primary_key_order()
    {
        var key = Schema.KeyOf(LineItems, Key(("LineNo", 2), ("OrderNo", 1)));

        key.Should().BeOfType<object[]>().Which.Should().Equal(1, 2);
    }

    [Fact]
    public void Two_bad_parts_are_refused_naming_the_first_in_primary_key_order()
    {
        var act = () => Schema.KeyOf(LineItems, Key(("LineNo", "two"), ("OrderNo", "one")));

        act.Should().Throw<ODataRequestException>().WithMessage("The value 'one' is not valid for property 'OrderNo' of type Int32.");
    }

    private static KeySegment Key(params (string Name, object Value)[] parts)
    {
        var edmSet = Schema.EdmSet(LineItems);
        return new KeySegment([.. parts.Select(p => KeyValuePair.Create(p.Name, p.Value))], edmSet.EntityType, edmSet);
    }
}
