using System.Linq.Expressions;

namespace LittleMonkeyGene.Core.Tests;

public class LiteralsTests
{
    private static readonly DateTimeOffset AtPlusOne = new(2026, 12, 4, 10, 3, 0, TimeSpan.FromHours(1));

    [Fact]
    public void A_date_time_offset_is_given_at_offset_zero()
    {
        var value = Evaluate<DateTimeOffset>(Literals.Of(AtPlusOne));

        value.Offset.Should().Be(TimeSpan.Zero);
        value.Should().Be(AtPlusOne);
        value.UtcDateTime.Should().Be(new DateTime(2026, 12, 4, 9, 3, 0, DateTimeKind.Utc));
    }

    [Fact]
    public void A_nullable_date_time_offset_is_given_at_offset_zero()
    {
        Evaluate<DateTimeOffset?>(Literals.Of<DateTimeOffset?>(AtPlusOne))!.Value.Offset.Should().Be(TimeSpan.Zero);
        Evaluate<DateTimeOffset?>(Literals.Of<DateTimeOffset?>(null)).Should().BeNull();
    }

    [Fact]
    public void Other_values_are_given_unchanged()
    {
        var local = new DateTime(2026, 12, 4, 10, 3, 0, DateTimeKind.Local);

        Evaluate<DateTime>(Literals.Of(local)).Kind.Should().Be(DateTimeKind.Local);
        Evaluate<string?>(Literals.Of<string?>("x")).Should().Be("x");
    }

    [Fact]
    public void The_value_is_a_closure_member_not_a_constant()
    {
        Literals.Of(AtPlusOne).Should().BeAssignableTo<MemberExpression>();
    }

    private static TValue Evaluate<TValue>(Expression body) => Expression.Lambda<Func<TValue>>(body).Compile()();
}
