namespace LittleMonkeyGene;

/// <summary>
/// The names the source generator gives to what it emits for a context, for messages that name the generated method.
/// </summary>
internal static class GeneratedNames
{
    /// <summary>
    /// Returns the name generated classes and methods of a context start with, by the rule of the generator's
    /// <c>GeneratedBaseName</c>: the context's name, or for a nested context the names of the types it is nested in and
    /// its own, joined by underscores (<c>Outer_ShopContext</c>).
    /// </summary>
    /// <param name="context">The database context type.</param>
    internal static string Of(Type context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var name = context.Name;
        for (var container = context.DeclaringType; container is not null; container = container.DeclaringType)
        {
            name = container.Name + "_" + name;
        }

        return name;
    }
}
