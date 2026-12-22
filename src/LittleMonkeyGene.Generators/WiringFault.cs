namespace LittleMonkeyGene.Generators;

/// <summary>
/// Why generated code cannot wire a type as a hook, caller context or operation class. <see cref="Wiring.Fault"/>
/// tests them in the order they are declared and returns the first that applies.
/// </summary>
internal enum WiringFault
{
    /// <summary>
    /// The type is an interface, an enum, a delegate or an error type: neither a class nor a struct.
    /// </summary>
    NotAClass,

    /// <summary>
    /// The type is a struct.
    /// </summary>
    Struct,

    /// <summary>
    /// The class is abstract.
    /// </summary>
    Abstract,

    /// <summary>
    /// The class is static.
    /// </summary>
    Static,

    /// <summary>
    /// The class, or a type it is nested in, has type parameters.
    /// </summary>
    Generic,

    /// <summary>
    /// Generated code in the same assembly cannot name the class: it, or a type it is nested in, is private, protected
    /// or file-local.
    /// </summary>
    NotNameable,
}
