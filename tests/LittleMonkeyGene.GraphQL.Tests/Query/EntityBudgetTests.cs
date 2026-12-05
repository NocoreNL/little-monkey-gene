namespace LittleMonkeyGene.GraphQL.Tests.Query;

/// <summary>
/// Reserves, charges and releases entities of a request's cap: what is left, what is refused, and that parallel
/// reservations never pass the cap.
/// </summary>
public sealed class EntityBudgetTests
{
    [Fact]
    public void Reserve_gives_what_is_left()
    {
        var budget = new EntityBudget(10);

        budget.Reserve(8).Should().Be(8);
        budget.Reserve(8).Should().Be(2);
    }

    [Fact]
    public void Reserve_refuses_when_nothing_is_left()
    {
        var budget = new EntityBudget(2);
        budget.Reserve(2);

        var act = () => budget.Reserve(1);

        act.Should().Throw<GraphQLBadRequestException>();
    }

    [Fact]
    public void A_charge_that_does_not_fit_exhausts_the_budget()
    {
        var budget = new EntityBudget(10);
        budget.Reserve(5);

        var charge = () => budget.Charge(5, 20);
        charge.Should().Throw<GraphQLBadRequestException>();

        // The reservation was kept, not released, and still no later field may reserve.
        var reserve = () => budget.Reserve(1);
        reserve.Should().Throw<GraphQLBadRequestException>();
    }

    [Fact]
    public void Release_gives_back_the_reservation()
    {
        var budget = new EntityBudget(4);
        var reserved = budget.Reserve(4);

        budget.Release(reserved);

        budget.Reserve(4).Should().Be(4);
    }

    [Fact]
    public void Parallel_reservations_never_pass_the_cap()
    {
        var budget = new EntityBudget(50);
        var successes = 0;
        var refusals = 0;

        Parallel.For(0, 100, _ =>
        {
            try
            {
                budget.Reserve(1);
                Interlocked.Increment(ref successes);
            }
            catch (GraphQLBadRequestException)
            {
                Interlocked.Increment(ref refusals);
            }
        });

        successes.Should().Be(50);
        refusals.Should().Be(50);
    }
}
