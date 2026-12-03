namespace LittleMonkeyGene.Core.Tests;

public class HookResultTests
{
    [Fact]
    public void Continue_is_not_rejected()
        => HookResult.Continue.IsRejected.Should().BeFalse();

    [Fact]
    public void Reject_carries_the_problem()
    {
        var r = HookResult.Reject(ProblemKind.Invalid, "Price must be positive");
        r.IsRejected.Should().BeTrue();
        r.Problem!.Kind.Should().Be(ProblemKind.Invalid);
        r.Problem.Message.Should().Be("Price must be positive");
    }

    [Fact]
    public void Default_value_is_continue()
        => default(HookResult).IsRejected.Should().BeFalse();

    [Fact]
    public async Task Converts_implicitly_to_ValueTask()
    {
        static ValueTask<HookResult> Hook(bool bad)
            => bad ? HookResult.Reject(ProblemKind.Invalid, "x") : HookResult.Continue;
        (await Hook(true)).IsRejected.Should().BeTrue();
        (await Hook(false)).IsRejected.Should().BeFalse();
    }
}
