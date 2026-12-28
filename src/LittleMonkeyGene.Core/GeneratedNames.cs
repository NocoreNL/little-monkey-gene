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

    /// <summary>
    /// Returns the name generated code gives a context (<see cref="Of"/>) with the context's namespace before it, joined
    /// by a dot (<c>Shop.Data.ShopContext</c>), or the name alone for a context in the global namespace. It is unique per
    /// context within an application, because two contexts with the same generated name in one namespace would already
    /// clash in generated code.
    /// </summary>
    /// <param name="context">The database context type.</param>
    internal static string Qualified(Type context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Namespace is { Length: > 0 } ns ? ns + "." + Of(context) : Of(context);
    }
}
