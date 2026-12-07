namespace LittleMonkeyGene;

/// <summary>
/// Carries a problem out of the part of an operation that can only return a query, such as the body of a composable
/// function run while its query is built, to the runner of the operation, which turns it into the operation's failure.
/// It never leaves the runner.
/// </summary>
/// <param name="problem">The problem that stopped the operation.</param>
internal sealed class OperationProblemException(Problem problem)
    : Exception(problem.Message)
{
    /// <summary>
    /// Gets the problem that stopped the operation.
    /// </summary>
    internal Problem Problem { get; } = problem;
}
