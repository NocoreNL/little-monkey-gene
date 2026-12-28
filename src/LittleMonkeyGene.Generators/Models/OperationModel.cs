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
/// <param name="ResultElementType">
/// The fully qualified type of one result value: the element type of a collection or query result, without
/// <c>Nullable</c>. The emitter compares it with the entity types of the marked contexts.
/// </param>
/// <param name="ResultIsNullable">
/// Whether the result may be null: a <c>Nullable</c> value type or a reference type annotated as nullable. For a
/// collection, whether the collection itself may be null.
/// </param>
/// <param name="Parameters">The members of the arguments record, in construction order; empty for <c>NoArgs</c>.</param>
/// <param name="Records">The record types the parameters and the result refer to, with the types they refer to in turn.</param>
/// <param name="IsPublic">Whether the operation class, its bound, argument and result types are all public.</param>
/// <param name="TypesChecked">
/// Whether the argument and result types pass the compile-time check of LMG023 and LMG024, so that the core may skip
/// its own scan of the result; a suppressed diagnostic leaves the scan on.
/// </param>
/// <param name="Contexts">
/// The contexts the operation class is limited to with <c>IForContext&lt;TContext&gt;</c>, as
/// <see cref="ModelReader.Contexts"/> writes them; empty when it names none.
/// </param>
internal sealed record OperationModel(
    string Type,
    string Name,
    OperationInterface Interface,
    string? BoundType,
    string ArgsType,
    string ResultType,
    string ResultElementType,
    bool ResultIsNullable,
    EquatableArray<ParameterModel> Parameters,
    EquatableArray<RecordModel> Records,
    bool IsPublic,
    bool TypesChecked,
    EquatableArray<string> Contexts)
{
    /// <summary>
    /// Gets the simple name of the operation class.
    /// </summary>
    internal string ClassName => SimpleName(Type);

    /// <summary>
    /// Gets a value indicating whether the operation is a function.
    /// </summary>
    internal bool IsFunction => OperationReader.IsFunction(Interface);

    /// <summary>
    /// Gets a value indicating whether the operation is bound to one entity.
    /// </summary>
    internal bool IsEntityBound => Interface is OperationInterface.BoundFunction or OperationInterface.AsyncBoundFunction or OperationInterface.BoundAction;

    /// <summary>
    /// Gets a value indicating whether the operation is bound to an entity set.
    /// </summary>
    internal bool IsCollectionBound => Interface is OperationInterface.CollectionFunction or OperationInterface.AsyncCollectionFunction or OperationInterface.CollectionAction;

    /// <summary>
    /// Returns the simple name of a fully qualified, non-generic type name.
    /// </summary>
    /// <param name="type">The fully qualified name, such as <c>global::Shop.Product</c>.</param>
    /// <returns>The simple name, such as <c>Product</c>.</returns>
    internal static string SimpleName(string type)
    {
        var start = Math.Max(type.LastIndexOf('.'), type.LastIndexOf(':'));
        return type.Substring(start + 1);
    }
}
