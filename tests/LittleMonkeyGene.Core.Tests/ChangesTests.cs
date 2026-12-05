using LittleMonkeyGene.Core.Tests.Ledger;
using LittleMonkeyGene.Core.Tests.Shop;

namespace LittleMonkeyGene.Core.Tests;

public class ChangesTests
{
    [Fact]
    public void Set_records_path_and_value()
    {
        var changes = new Changes<Product>().Set(p => p.Price, 12.5);

        var change = changes.List.Should().ContainSingle().Subject;
        change.Path.Should().Equal(["Price"]);
        change.Value.Should().Be(12.5);
    }

    [Fact]
    public void Set_on_an_owned_member_records_the_path()
    {
        var changes = new Changes<Account>().Set(a => a.Address.City, "Leiden");

        var change = changes.List.Should().ContainSingle().Subject;
        change.Path.Should().Equal(["Address", "City"]);
        change.Value.Should().Be("Leiden");
    }

    [Fact]
    public void Set_twice_throws()
    {
        var changes = new Changes<Product>().Set(p => p.Price, 1.0);

        var again = () => changes.Set(p => p.Price, 2.0);

        again.Should().Throw<ArgumentException>().WithMessage("*Price*").Which.ParamName.Should().Be("member");
    }

    [Fact]
    public void Add_refuses_a_path_set_twice()
    {
        var changes = new Changes<Product>().Set(p => p.Price, 1.0);

        var again = () => changes.Add(["Price"], 2.0);

        again.Should().Throw<ArgumentException>().WithMessage("The property 'Price' is already set.*");
        changes.Add(["Name"], "Saw").List.Should().HaveCount(2);
    }

    [Fact]
    public void Set_with_a_method_call_throws()
    {
        var set = () => new Changes<Product>().Set(p => p.Name.Trim(), "Saw");

        set.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Set_on_a_captured_variable_throws()
    {
        var other = new Product();

        var set = () => new Changes<Product>().Set(p => other.Price, 1.0);

        set.Should().Throw<ArgumentException>();
    }
}
