using System.ComponentModel;

namespace LittleMonkeyGene;

/// <summary>
/// One operation of the neutral descriptor table, seen without its arguments type.
/// </summary>
/// <remarks>
/// For code the source generator writes; not a supported API, and it can change in any release. The generator
/// ships with the library, so the code it writes always matches this version.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public abstract class OperationEntry
{
    /// <summary>
    /// Initializes a new instance of the <see cref="OperationEntry"/> class.
    /// </summary>
    /// <param name="name">The operation name.</param>
    /// <param name="operationType">The operation class.</param>
    /// <param name="boundType">The entity type the operation is bound to, or <see langword="null"/> if it is unbound.</param>
    /// <param name="parameters">The parameters of the operation.</param>
    /// <param name="records">The record types the parameters and the result refer to.</param>
    /// <param name="resultIsNullable">Whether the result may be null.</param>
    private protected OperationEntry(
        string name,
        Type operationType,
        Type? boundType,
        IReadOnlyList<ParameterEntry> parameters,
        IReadOnlyList<RecordEntry> records,
        bool resultIsNullable)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(operationType);
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentNullException.ThrowIfNull(records);
        Name = name;
        OperationType = operationType;
        BoundType = boundType;
        Parameters = parameters;
        Records = records;
        ResultIsNullable = resultIsNullable;
    }

    /// <summary>
    /// Gets the operation name.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Gets the operation class.
    /// </summary>
    public Type OperationType { get; }

    /// <summary>
    /// Gets the entity type the operation is bound to, or <see langword="null"/> if it is unbound.
    /// </summary>
    public Type? BoundType { get; }

    /// <summary>
    /// Gets the parameters of the operation.
    /// </summary>
    public IReadOnlyList<ParameterEntry> Parameters { get; }

    /// <summary>
    /// Gets the record types the parameters and the result refer to.
    /// </summary>
    public IReadOnlyList<RecordEntry> Records { get; }

    /// <summary>
    /// Gets a value indicating whether the result may be null: <see langword="true"/> for a <see cref="Nullable{T}"/>
    /// value type and for a reference type annotated as nullable (<c>string?</c>, <c>Stats?</c>); for a collection,
    /// whether the collection itself may be null. The adapters declare an entity result nullable whatever this says,
    /// since the entity's filters can hide it.
    /// </summary>
    public bool ResultIsNullable { get; }

    /// <summary>
    /// Builds the arguments record from the values by parameter name.
    /// </summary>
    /// <param name="values">The values by parameter name.</param>
    /// <returns>The arguments record.</returns>
    /// <exception cref="OperationArgumentException">A non-nullable parameter has no value, or the record of a generated table refuses one with an <see cref="ArgumentException"/>.</exception>
    public abstract object CreateArgs(IReadOnlyDictionary<string, object?> values);
}
