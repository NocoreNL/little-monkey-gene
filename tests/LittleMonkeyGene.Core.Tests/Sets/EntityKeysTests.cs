using LittleMonkeyGene.Core.Tests.Ledger;
using LittleMonkeyGene.Core.Tests.Shop;

namespace LittleMonkeyGene.Core.Tests.Sets;

/// <summary>
/// <see cref="EntityKeys"/> packs the parts of a key as the core takes a key.
/// </summary>
public sealed class EntityKeysTests
{
    private static readonly EntityProperty<Product, int> ProductId =
        new("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v, TestProtocol.Instance);

    private static readonly EntityProperty<LineItem, int> OrderNo =
        new("OrderNo", e => e.OrderNo, e => e.OrderNo, (e, v) => e.OrderNo = v, TestProtocol.Instance);

    private static readonly EntityProperty<LineItem, int> LineNo =
        new("LineNo", e => e.LineNo, e => e.LineNo, (e, v) => e.LineNo = v, TestProtocol.Instance);

    [Fact]
    public void Single_key_is_one_value()
    {
        EntityKeys.Pack([(ProductId, 3)], "Products").Should().Be(3);
    }

    [Fact]
    public void Composite_key_is_an_array_in_the_given_order()
    {
        EntityKeys.Pack([(OrderNo, 1), (LineNo, 2)], "LineItems").Should().BeOfType<object[]>().Which.Should().Equal(1, 2);
    }

    [Fact]
    public void Parts_are_converted_by_their_property()
    {
        EntityKeys.Pack([(ProductId, 1L)], "Products").Should().BeOfType<int>().Which.Should().Be(1);
    }

    [Fact]
    public void Part_without_a_value_is_refused()
    {
        var act = () => EntityKeys.Pack([(OrderNo, 1), (LineNo, null)], "LineItems");

        act.Should().Throw<InvalidOperationException>().WithMessage("The key of 'LineItems' has no value for 'LineNo'.");
    }
}
