using System.Security.Claims;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene.Core.Tests;

public sealed class CallerValuesTests
{
    [Fact]
    public void With_refuses_a_principal()
    {
        var values = new CallerValues<DbContext>();

        var add = () => values.With(new ClaimsPrincipal());

        add.Should().Throw<InvalidOperationException>()
            .WithMessage("The user is always the request's user; it cannot be passed as a value.");
    }

    [Fact]
    public void With_refuses_a_second_value_of_one_type()
    {
        var values = new CallerValues<DbContext>().With("a");

        var add = () => values.With("b");

        add.Should().Throw<InvalidOperationException>()
            .WithMessage("A value of type System.String was already added.");
    }

    [Fact]
    public void Values_keep_their_order()
    {
        var values = new CallerValues<DbContext>().With(5).With("a").With(2.5m);

        values.Values.Should().Equal((typeof(int), 5), (typeof(string), "a"), (typeof(decimal), 2.5m));
    }
}
