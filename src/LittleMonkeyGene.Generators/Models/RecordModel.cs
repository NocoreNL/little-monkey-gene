namespace LittleMonkeyGene.Generators;

/// <summary>
/// A record type an operation refers to.
/// </summary>
/// <param name="Type">The fully qualified name of the record type.</param>
/// <param name="IsRoot">Whether a parameter or the result of the operation refers to it directly.</param>
/// <param name="IsInput">Whether the operation's arguments reach it, so that it needs a factory.</param>
/// <param name="CanCreate">Whether generated code can build it: through a constructor whose parameters are its properties, or a parameterless one.</param>
/// <param name="Members">The members: those a build sets when it can be built, otherwise every public readable property.</param>
internal sealed record RecordModel(string Type, bool IsRoot, bool IsInput, bool CanCreate, EquatableArray<ParameterModel> Members);
