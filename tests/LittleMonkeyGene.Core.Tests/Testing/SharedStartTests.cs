using LittleMonkeyGene.Testing;

namespace LittleMonkeyGene.Core.Tests.Testing;

public sealed class SharedStartTests
{
    [Fact]
    public async Task Failed_start_is_run_again_by_the_next_caller()
    {
        var starts = 0;
        var start = new SharedStart(() => ++starts == 1
            ? Task.FromException<string>(new InvalidOperationException("the container did not start"))
            : Task.FromResult("server"));

        var first = () => start.GetAsync();
        await first.Should().ThrowAsync<InvalidOperationException>();

        (await start.GetAsync()).Should().Be("server");
        (await start.GetAsync()).Should().Be("server");
        starts.Should().Be(2);
    }

    [Fact]
    public async Task Callers_during_a_start_share_it()
    {
        var starts = 0;
        var pending = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var start = new SharedStart(() =>
        {
            Interlocked.Increment(ref starts);
            return pending.Task;
        });

        var callers = new Task<string>[8];
        Parallel.For(0, callers.Length, i => callers[i] = start.GetAsync());
        callers.Should().AllSatisfy(c => c.IsCompleted.Should().BeFalse());
        pending.SetResult("server");

        (await Task.WhenAll(callers)).Should().AllBe("server");
        (await start.GetAsync()).Should().Be("server");
        starts.Should().Be(1);
    }

    [Fact]
    public async Task Canceled_start_is_run_again_by_the_next_caller()
    {
        var starts = 0;
        var start = new SharedStart(() => ++starts == 1 ? Task.FromCanceled<string>(new CancellationToken(canceled: true)) : Task.FromResult("server"));

        var first = () => start.GetAsync();
        await first.Should().ThrowAsync<OperationCanceledException>();

        (await start.GetAsync()).Should().Be("server");
        starts.Should().Be(2);
    }
}
