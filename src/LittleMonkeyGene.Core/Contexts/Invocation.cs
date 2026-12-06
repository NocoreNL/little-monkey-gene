namespace LittleMonkeyGene;

/// <summary>
/// The operation (function or action) that encloses a hook: what the caller invoked, as opposed to the plain read or write the hook sees.
/// </summary>
public sealed class Invocation
{
    internal Invocation(Type operationType, string name)
    {
        OperationType = operationType;
        Name = name;
    }

    /// <summary>
    /// Gets the class that implements the operation.
    /// </summary>
    public Type OperationType { get; }

    /// <summary>
    /// Gets the name under which the operation is exposed.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Tests whether the enclosing operation is implemented by <typeparamref name="TOperation"/>.
    /// </summary>
    /// <typeparam name="TOperation">The operation class to test for.</typeparam>
    /// <returns><see langword="true"/> when the operation is implemented by <typeparamref name="TOperation"/>.</returns>
    public bool Is<TOperation>()
        where TOperation : class
        => OperationType == typeof(TOperation);
}
