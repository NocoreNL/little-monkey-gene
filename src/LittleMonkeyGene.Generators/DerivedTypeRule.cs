namespace LittleMonkeyGene.Generators;

/// <summary>
/// The rule of LMG009, in one place for <c>HookClassAnalyzer</c>, which checks the project's own hooks, and the
/// generator, which checks the hooks referenced assemblies list. Only filters are wired for a type derived from an
/// entity (<c>Emitter.Registration</c>); a step, wrapper, validator or authorizer on such a type is not applied to a row of
/// it reached through the set of the entity it derives from.
/// </summary>
internal static class DerivedTypeRule
{
    /// <summary>
    /// Tells whether a hook interface's type argument derives from an entity without being one: a base class of it is
    /// an entity of a marked context. A type that derives from one entity and is the base of another (<c>Mammal</c>
    /// between <c>Animal</c> and <c>Dog</c>) does. <see cref="object"/> derives from none, so a hook on object is
    /// silent here and applies everywhere.
    /// </summary>
    /// <param name="argument">The full name of the type argument.</param>
    /// <param name="argumentBaseClasses">The full names of its base classes.</param>
    /// <param name="entities">The full names of the entities of the project's marked contexts.</param>
    internal static bool DerivesFromEntity(string argument, IEnumerable<string> argumentBaseClasses, ICollection<string> entities)
        => !entities.Contains(argument) && argumentBaseClasses.Any(entities.Contains);

    /// <summary>
    /// Tells whether a hook of this kind is applied to a type derived from an entity: only filters are.
    /// </summary>
    internal static bool AppliesToDerivedType(HookKind kind)
        => kind is HookKind.Filter or HookKind.AsyncFilter;
}
