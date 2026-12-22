using Microsoft.CodeAnalysis;

namespace LittleMonkeyGene.Generators;

/// <summary>
/// The one structural test for whether generated code can wire a class: a concrete, non-static, non-generic class that
/// generated code in the same assembly can name. The generator's predicates ask <see cref="Fault"/> whether a type
/// passes, and the analyzers map the fault to the wording of their own rule.
/// </summary>
internal static class Wiring
{
    /// <summary>
    /// Returns why generated code cannot wire a type, or <see langword="null"/> when it can.
    /// </summary>
    /// <param name="type">The type.</param>
    /// <returns>The first fault in the order of <see cref="WiringFault"/>, or <see langword="null"/>.</returns>
    internal static WiringFault? Fault(INamedTypeSymbol type)
    {
        foreach (var fault in Faults(type))
        {
            return fault;
        }

        return null;
    }

    /// <summary>
    /// Lists every reason generated code cannot wire a type, in the order of <see cref="WiringFault"/>. An analyzer
    /// whose rule does not word every fault takes the first one it words, so that a fault it is silent about (such as
    /// <see cref="WiringFault.Static"/>) does not hide one it reports.
    /// </summary>
    /// <param name="type">The type.</param>
    /// <returns>The faults, empty when generated code can wire the type.</returns>
    internal static IEnumerable<WiringFault> Faults(INamedTypeSymbol type)
    {
        if (type.TypeKind is not (TypeKind.Class or TypeKind.Struct))
        {
            // Interfaces, enums and delegates, named here rather than left to fail as abstract or as structs.
            yield return WiringFault.NotAClass;
            yield break;
        }

        if (type.TypeKind == TypeKind.Struct)
        {
            yield return WiringFault.Struct;
        }

        if (type.IsAbstract)
        {
            yield return WiringFault.Abstract;
        }

        if (type.IsStatic)
        {
            yield return WiringFault.Static;
        }

        if (type.IsOpenGeneric())
        {
            yield return WiringFault.Generic;
        }

        if (!type.IsAccessibleFromAssembly())
        {
            yield return WiringFault.NotNameable;
        }
    }

    /// <summary>
    /// Tells whether generated code can name a type: neither it nor a type it is nested in has type parameters, and all
    /// of them are internal or public and not file-local. These are the last two tests of <see cref="Fault"/>.
    /// </summary>
    /// <param name="type">The type.</param>
    /// <returns>Whether generated code can name the type.</returns>
    internal static bool CanName(INamedTypeSymbol type)
        => !type.IsOpenGeneric() && type.IsAccessibleFromAssembly();
}
