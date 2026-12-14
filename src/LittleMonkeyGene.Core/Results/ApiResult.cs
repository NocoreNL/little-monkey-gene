namespace LittleMonkeyGene;

/// <summary>
/// The outcome of one in-process operation: either a value, or the <see cref="LittleMonkeyGene.Problem"/> that stopped
/// the operation, such as a denial. An uninitialised result is not a success.
/// </summary>
/// <typeparam name="T">The type of the value.</typeparam>
public readonly struct ApiResult<T>
{
    private readonly bool _isSuccess;
    private readonly T _value;

    private ApiResult(bool isSuccess, T value, Problem? problem)
    {
        _isSuccess = isSuccess;
        _value = value;
        Problem = problem;
    }

    /// <summary>
    /// Gets a value indicating whether the operation succeeded and <see cref="Value"/> can be read.
    /// </summary>
    public bool IsSuccess => _isSuccess;

    /// <summary>
    /// Gets the problem that stopped the operation, or <see langword="null"/> when it succeeded or the result was
    /// never initialised.
    /// </summary>
    public Problem? Problem { get; }

    /// <summary>
    /// Gets the value of a successful operation.
    /// </summary>
    /// <exception cref="InvalidOperationException">The operation did not succeed, or the result was never initialised.</exception>
    public T Value => _isSuccess
        ? _value
        : throw new InvalidOperationException(Problem is null
            ? "The result has no value: it was never initialised."
            : $"The result has no value: the operation was stopped ({Problem.Kind}: {Problem.Message}).");

    /// <summary>
    /// Makes a value a successful result, so that an action can <c>return value;</c>.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>The result; see <see cref="Success(T)"/>.</returns>
    public static implicit operator ApiResult<T>(T value) => Success(value);

    /// <summary>
    /// Makes a problem the result of a stopped operation, so that an action can <c>return problem;</c>.
    /// </summary>
    /// <param name="problem">Why the operation was stopped.</param>
    /// <returns>The result; see <see cref="Failure(Problem)"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="problem"/> is <see langword="null"/>.</exception>
    public static implicit operator ApiResult<T>(Problem problem) => Failure(problem);

    /// <summary>
    /// Creates a successful result, as an action returns it.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>The result.</returns>
    public static ApiResult<T> Success(T value) => new(true, value, null);

    /// <summary>
    /// Creates the result of an operation that was stopped, as an action returns it.
    /// </summary>
    /// <param name="problem">Why the operation was stopped.</param>
    /// <returns>The result.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="problem"/> is <see langword="null"/>.</exception>
    public static ApiResult<T> Failure(Problem problem)
    {
        ArgumentNullException.ThrowIfNull(problem);
        return new(false, default!, problem);
    }
}

/// <summary>
/// The outcome of one in-process operation that has no value, such as a delete: either a success, or the
/// <see cref="LittleMonkeyGene.Problem"/> that stopped the operation. An uninitialised result is not a success.
/// </summary>
public readonly struct ApiResult
{
    private readonly bool _isSuccess;

    private ApiResult(bool isSuccess, Problem? problem)
    {
        _isSuccess = isSuccess;
        Problem = problem;
    }

    /// <summary>
    /// Gets a value indicating whether the operation succeeded.
    /// </summary>
    public bool IsSuccess => _isSuccess;

    /// <summary>
    /// Gets the problem that stopped the operation, or <see langword="null"/> when it succeeded or the result was
    /// never initialised.
    /// </summary>
    public Problem? Problem { get; }

    /// <summary>
    /// Creates a successful result.
    /// </summary>
    /// <returns>The result.</returns>
    public static ApiResult Success() => new(true, null);

    /// <summary>
    /// Creates the result of an operation that was stopped.
    /// </summary>
    /// <param name="problem">Why the operation was stopped.</param>
    /// <returns>The result.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="problem"/> is <see langword="null"/>.</exception>
    public static ApiResult Failure(Problem problem)
    {
        ArgumentNullException.ThrowIfNull(problem);
        return new(false, problem);
    }
}
