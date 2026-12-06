namespace LittleMonkeyGene.Testing;

/// <summary>
/// A start that every caller of a test process shares, such as a database container's: run on first use, at most one at a time, and
/// run again by the next caller after it failed or was canceled, so that one failed start does not fail every later test.
/// </summary>
/// <param name="start">Starts the thing and gives its connection string.</param>
internal sealed class SharedStart(Func<Task<string>> start)
{
    private readonly Lock _gate = new();

    private Task<string>? _current;

    /// <summary>
    /// Gets the start in progress or completed, beginning one when there is none yet or the last one failed or was canceled.
    /// </summary>
    /// <returns>The start's task, shared with every caller until it fails.</returns>
    internal Task<string> GetAsync()
    {
        lock (_gate)
        {
            if (_current is null || _current.IsFaulted || _current.IsCanceled)
            {
                // Run off the lock's thread, so that the start's synchronous part does not run while the lock is held.
                _current = Task.Run(start);
            }

            return _current;
        }
    }
}
