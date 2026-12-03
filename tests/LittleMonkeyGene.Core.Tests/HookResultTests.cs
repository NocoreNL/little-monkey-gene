namespace LittleMonkeyGene.Core.Tests;

public class HookResultTests
{
    [Fact]
    public void Continue_is_not_rejected()
        => Assert.False(HookResult.Continue.IsRejected);

    [Fact]
    public void Reject_carries_the_problem()
    {
        var r = HookResult.Reject(ProblemKind.Invalid, "Price must be positive");
        Assert.True(r.IsRejected);
        Assert.Equal(ProblemKind.Invalid, r.Problem!.Kind);
        Assert.Equal("Price must be positive", r.Problem.Message);
    }

    [Fact]
    public void Default_value_is_continue()
        => Assert.False(default(HookResult).IsRejected);

    [Fact]
    public async Task Converts_implicitly_to_ValueTask()
    {
        static ValueTask<HookResult> Hook(bool bad)
            => bad ? HookResult.Reject(ProblemKind.Invalid, "x") : HookResult.Continue;
        Assert.True((await Hook(true)).IsRejected);
        Assert.False((await Hook(false)).IsRejected);
    }
}
