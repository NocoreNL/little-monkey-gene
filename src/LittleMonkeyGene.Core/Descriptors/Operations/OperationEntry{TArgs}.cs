using System.ComponentModel;

namespace LittleMonkeyGene;

/// <summary>
/// One operation of the neutral descriptor table, with a typed factory for its arguments.
/// </summary>
/// <typeparam name="TArgs">The arguments record type.</typeparam>
/// <remarks>
/// For code the source generator writes; not a supported API, and it can change in any release. The generator
/// ships with the library, so the code it writes always matches this version.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class OperationEntry<TArgs> : OperationEntry
    where TArgs : notnull
{
    private readonly Func<IReadOnlyDictionary<string, object?>, TArgs> _createArgs;

    /// <summary>
    /// Initializes a new instance of the <see cref="OperationEntry{TArgs}"/> class.
    /// </summary>
    /// <param name="name">The operation name.</param>
    /// <param name="operationType">The operation class.</param>
    /// <param name="boundType">The entity type the operation is bound to, or <see langword="null"/> if it is unbound.</param>
    /// <param name="parameters">The parameters of the operation.</param>
    /// <param name="records">The record types the parameters and the result refer to.</param>
    /// <param name="resultIsNullable">Whether the result may be null (see <see cref="OperationEntry.ResultIsNullable"/>).</param>
    /// <param name="createArgs">Builds the arguments record from the values by parameter name.</param>
    public OperationEntry(
        string name,
        Type operationType,
        Type? boundType,
        IReadOnlyList<ParameterEntry> parameters,
        IReadOnlyList<RecordEntry> records,
        bool resultIsNullable,
        Func<IReadOnlyDictionary<string, object?>, TArgs> createArgs)
        : base(name, operationType, boundType, parameters, records, resultIsNullable)
    {
        ArgumentNullException.ThrowIfNull(createArgs);
        _createArgs = createArgs;
    }

    /// <inheritdoc/>
    public override object CreateArgs(IReadOnlyDictionary<string, object?> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        foreach (var parameter in Parameters)
        {
            if (!parameter.IsNullable && (!values.TryGetValue(parameter.Name, out var value) || value is null))
            {
                throw new OperationArgumentException($"The parameter {parameter.Name} of {Name} is required.");
            }
        }

        return _createArgs(values);
    }
}
