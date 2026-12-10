namespace LittleMonkeyGene;

/// <summary>
/// A hook class that a referenced assembly lists but that matches no entity of the context; the startup check logs it.
/// </summary>
/// <param name="Hook">The full name of the hook class.</param>
/// <param name="Assembly">The name of the assembly that lists it.</param>
/// <param name="Context">The name of the database context.</param>
internal sealed record UnusedHook(string Hook, string Assembly, string Context);
