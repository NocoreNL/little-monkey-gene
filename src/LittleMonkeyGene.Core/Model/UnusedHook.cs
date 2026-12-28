namespace LittleMonkeyGene;

/// <summary>
/// A class that a referenced assembly lists but that the context does not use: a hook class that matches no entity of
/// the context or is limited to other contexts, or a caller context class limited to other contexts. The startup check
/// logs it.
/// </summary>
/// <param name="Hook">The full name of the class.</param>
/// <param name="Assembly">The name of the assembly that lists it.</param>
/// <param name="Context">The name of the database context.</param>
/// <param name="Kind">The role in which the class is not used.</param>
internal sealed record UnusedHook(string Hook, string Assembly, string Context, UnusedClassKind Kind = UnusedClassKind.Hook);
