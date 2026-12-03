namespace LittleMonkeyGene;

/// <summary>
/// One caller context class registered for one value type.
/// </summary>
/// <param name="ValueType">The static type of the values the class applies.</param>
/// <param name="ClassType">The caller context class.</param>
/// <param name="Optional">Whether an operation may run without the class being applied.</param>
/// <param name="Apply">Resolves the class from the operation's services and applies a value, which must be of <paramref name="ValueType"/>.</param>
internal sealed record CallerContextRegistration(
    Type ValueType,
    Type ClassType,
    bool Optional,
    Func<IServiceProvider, object, CancellationToken, ValueTask> Apply);
