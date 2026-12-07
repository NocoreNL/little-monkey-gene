namespace LittleMonkeyGene.Generators;

/// <summary>
/// An operation class: what the generator registers, describes in the operation table and writes a typed in-process
/// method for.
/// </summary>
/// <param name="Type">The fully qualified name of the operation class.</param>
/// <param name="Name">The name the operation is exposed under: <c>[OperationName]</c>'s argument, or the class name.</param>
/// <param name="Interface">The operation interface the class implements.</param>
/// <param name="BoundType">The fully qualified name of the bound entity type, or <see langword="null"/> for an unbound operation.</param>
/// <param name="ArgsType">The fully qualified name of the arguments type.</param>
/// <param name="ResultType">The fully qualified name of the result type, as the interface declares it.</param>
/// <param name="Parameters">The members of the arguments record, in construction order; empty for <c>NoArgs</c>.</param>
/// <param name="Records">The record types the parameters and the result refer to, with the types they refer to in turn.</param>
/// <param name="IsPublic">Whether the operation class, its bound, argument and result types are all public.</param>
internal sealed record OperationModel(
    string Type,
    string Name,
    OperationInterface Interface,
    string? BoundType,
    string ArgsType,
    string ResultType,
    EquatableArray<ParameterModel> Parameters,
    EquatableArray<RecordModel> Records,
    bool IsPublic)
{
    /// <summary>
    /// Gets the simple name of the operation class.
    /// </summary>
    internal string ClassName => Type.Substring(Type.LastIndexOf('.') + 1);

    /// <summary>
    /// Gets a value indicating whether the operation is a function.
    /// </summary>
    internal bool IsFunction => Interface is not (OperationInterface.Action or OperationInterface.BoundAction or OperationInterface.CollectionAction);

    /// <summary>
    /// Gets a value indicating whether the operation is bound to one entity.
    /// </summary>
    internal bool IsEntityBound => Interface is OperationInterface.BoundFunction or OperationInterface.AsyncBoundFunction or OperationInterface.BoundAction;

    /// <summary>
    /// Gets a value indicating whether the operation is bound to an entity set.
    /// </summary>
    internal bool IsCollectionBound => Interface is OperationInterface.CollectionFunction or OperationInterface.AsyncCollectionFunction or OperationInterface.CollectionAction;
}
