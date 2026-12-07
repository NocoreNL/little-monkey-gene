namespace LittleMonkeyGene.Generators;

/// <summary>
/// The operation interfaces, named as the <c>ApiModelBuilder</c> methods that register them.
/// </summary>
internal enum OperationInterface
{
    Function,
    AsyncFunction,
    BoundFunction,
    AsyncBoundFunction,
    CollectionFunction,
    AsyncCollectionFunction,
    Action,
    BoundAction,
    CollectionAction,
}
