namespace LittleMonkeyGene;

/// <summary>
/// The outcome of a hook: either the pipeline continues, or the request is rejected with a <see cref="LittleMonkeyGene.Problem"/>.
/// </summary>
public readonly struct HookResult
{
    private HookResult(Problem problem) => Problem = problem;

    /// <summary>
    /// Gets the result that lets the pipeline continue.
    /// </summary>
    public static HookResult Continue => default;

    /// <summary>
    /// Gets a value indicating whether the hook rejected the request.
    /// </summary>
    public bool IsRejected => Problem is not null;

    /// <summary>
    /// Gets the problem the request was rejected with, or <see langword="null"/> when the pipeline continues.
    /// </summary>
    public Problem? Problem { get; }

    /// <summary>
    /// Lets a hook that completes synchronously return a result where a <see cref="ValueTask{TResult}"/> is expected.
    /// </summary>
    /// <param name="result">The result to wrap.</param>
    public static implicit operator ValueTask<HookResult>(HookResult result) => new(result);

    /// <summary>
    /// Rejects the request with the given problem.
    /// </summary>
    /// <param name="problem">The problem to report to the caller.</param>
    /// <returns>A rejecting result.</returns>
    public static HookResult Reject(Problem problem)
    {
        ArgumentNullException.ThrowIfNull(problem);
        return new HookResult(problem);
    }

    /// <summary>
    /// Rejects the request with a problem of the given kind.
    /// </summary>
    /// <param name="kind">The classification of the problem.</param>
    /// <param name="message">A message that is safe to show to the caller.</param>
    /// <returns>A rejecting result.</returns>
    public static HookResult Reject(ProblemKind kind, string message) => new(new Problem(kind, message));
}
