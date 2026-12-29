using Microsoft.CodeAnalysis;

namespace LittleMonkeyGene.Generators;

/// <summary>
/// Symbol helpers shared by the generator and the analyzers.
/// </summary>
internal static class SymbolExtensions
{
    internal static string FullName(this ITypeSymbol type)
        => type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

    /// <summary>
    /// Tells whether a type is one of the core library's generic interfaces with one type argument.
    /// </summary>
    internal static bool IsCoreInterface(this INamedTypeSymbol type)
        => type.TypeKind == TypeKind.Interface
            && type.TypeArguments.Length == 1
            && CoreTypes.IsCoreNamespace(type.ContainingNamespace);

    /// <summary>
    /// Tells whether a type is one of the core library's generic interfaces with two or three type arguments, as the
    /// operation interfaces are.
    /// </summary>
    internal static bool IsCoreOperationInterface(this INamedTypeSymbol type)
        => type.TypeKind == TypeKind.Interface
            && type.TypeArguments.Length is 2 or 3
            && CoreTypes.IsCoreNamespace(type.ContainingNamespace);

    /// <summary>
    /// Lists the operation interfaces a type implements, with the interface symbols.
    /// </summary>
    internal static IEnumerable<(OperationInterface Kind, INamedTypeSymbol Interface)> OperationInterfaces(this INamedTypeSymbol type)
    {
        foreach (var candidate in type.AllInterfaces)
        {
            if (candidate.IsCoreOperationInterface() && KnownNames.TryGetOperationInterface(candidate.Name, candidate.TypeArguments.Length, out var kind))
            {
                yield return (kind, candidate);
            }
        }
    }

    /// <summary>
    /// Lists the hook interfaces a type implements, with their type arguments.
    /// </summary>
    internal static IEnumerable<(HookKind Kind, ITypeSymbol Argument)> HookInterfaces(this INamedTypeSymbol type)
    {
        foreach (var candidate in type.AllInterfaces)
        {
            if (candidate.IsCoreInterface() && KnownNames.TryGetHookKind(candidate.Name, out var kind))
            {
                yield return (kind, candidate.TypeArguments[0]);
            }
        }
    }

    /// <summary>
    /// Lists the value types a type implements <c>ICallerContext</c> for.
    /// </summary>
    /// <remarks>
    /// Tuple element names are left out (<see cref="WithoutTupleNames"/>): the run time looks caller context classes up
    /// by the value's type, which has no element names, so <c>(int a, int b)</c> and <c>(int x, int y)</c> are one value
    /// type, with one <c>For</c> overload.
    /// </remarks>
    internal static IEnumerable<ITypeSymbol> CallerContextValues(this INamedTypeSymbol type)
    {
        foreach (var candidate in type.AllInterfaces)
        {
            if (candidate.IsCoreInterface() && candidate.Name == KnownNames.CallerContext)
            {
                yield return candidate.TypeArguments[0].WithoutTupleNames();
            }
        }
    }

    /// <summary>
    /// Returns a type with the element names of every tuple in it left out, also of tuples among its type arguments, at
    /// any depth; a type without named tuples is returned as it is. Arrays and pointers keep the names of their element
    /// types.
    /// </summary>
    /// <param name="type">The type.</param>
    /// <returns>The type without tuple element names.</returns>
    internal static ITypeSymbol WithoutTupleNames(this ITypeSymbol type)
    {
        if (type is not INamedTypeSymbol named)
        {
            return type;
        }

        if (named.IsTupleType && named.TupleUnderlyingType is { } underlying && !SymbolEqualityComparer.Default.Equals(underlying, named))
        {
            named = underlying;
        }

        if (named.TypeArguments.Length == 0)
        {
            return named;
        }

        var arguments = named.TypeArguments.Select(static a => a.WithoutTupleNames()).ToArray();
        return arguments.Zip(named.TypeArguments, static (a, b) => ReferenceEquals(a, b)).All(static same => same)
            ? named
            : named.ConstructedFrom.Construct(arguments);
    }

    /// <summary>
    /// Tells whether a class can only serve as a base class of the classes the generator wires: it is abstract, or it or
    /// a type it is nested in has type parameters. Such a class is never wired itself, but its concrete subclasses are,
    /// in this project or in another, so the analyzers check the subclasses instead and report nothing about it being
    /// unregistrable (LMG005, LMG013).
    /// </summary>
    /// <param name="type">The type.</param>
    /// <returns>Whether the type is an abstract or generic class.</returns>
    internal static bool IsOnlyABaseClass(this INamedTypeSymbol type)
        => type.TypeKind == TypeKind.Class && !type.IsStatic && (type.IsAbstract || type.IsOpenGeneric());

    /// <summary>
    /// Tells whether the generator registers a type as a hook class: a concrete, non-generic class that generated code
    /// can name and that implements a hook interface.
    /// </summary>
    internal static bool IsRegistrableHook(this INamedTypeSymbol type)
        => Wiring.Fault(type) is null && type.HookInterfaces().Any();

    /// <summary>
    /// Tells whether a project without a marked context lists a class in its <c>LittleMonkeyGeneHooks</c> attribute: a
    /// hook or caller context class the generator registers, which the context's project can also register. The
    /// generator lists exactly these and <c>ProjectWithoutContextAnalyzer</c> reports the others.
    /// </summary>
    internal static bool IsListableFromOtherProject(this INamedTypeSymbol type)
        => (type.IsRegistrableHook() || type.IsRegistrableCallerContext())
            && type.IsVisibleToOtherProjects()
            && type.CallerContextValues().All(static v => v.IsPublicEverywhere());

    /// <summary>
    /// Tells whether another project can register a class: it is public, with the types it is nested in, has a public
    /// constructor for dependency injection, and every type its hook registrations name (the hook interfaces' type
    /// arguments, their base classes and the types it declares a scope for) is public. The value types of a caller
    /// context are checked apart (LMG018).
    /// </summary>
    internal static bool IsVisibleToOtherProjects(this INamedTypeSymbol type)
        => type.IsPublicEverywhere()
            && type.InstanceConstructors.Any(static c => c.DeclaredAccessibility == Accessibility.Public)
            && type.HookInterfaces().All(static h => h.Argument.IsPublicEverywhere() && BaseClassesArePublic(h.Argument))
            && type.ScopedFor().All(static t => t.IsPublicEverywhere());

    /// <summary>
    /// Tells whether the generator registers a type as a caller context class: a concrete, non-generic class that
    /// generated code can name and that implements <c>ICallerContext</c>.
    /// </summary>
    internal static bool IsRegistrableCallerContext(this INamedTypeSymbol type)
        => Wiring.Fault(type) is null && type.CallerContextValues().Any();

    /// <summary>
    /// Tells whether a type is marked with the core library's <c>OptionalCallerContext</c> attribute.
    /// </summary>
    internal static bool IsOptionalCallerContext(this INamedTypeSymbol type)
        => CoreTypes.HasCoreAttribute(type, KnownNames.OptionalCallerContextAttribute);

    /// <summary>
    /// Lists the contexts a type is limited to: the type arguments of every core <c>IForContext&lt;TContext&gt;</c> among
    /// its interfaces. <see cref="ITypeSymbol.AllInterfaces"/> carries a marker from a base class, or from an interface
    /// the type implements, to the type. Empty when the type names none, which means every context.
    /// </summary>
    internal static IEnumerable<ITypeSymbol> ForContexts(this INamedTypeSymbol type)
    {
        foreach (var candidate in type.AllInterfaces)
        {
            if (candidate.TypeArguments.Length == 1 && CoreTypes.IsCore(candidate, KnownNames.ForContext))
            {
                yield return candidate.TypeArguments[0];
            }
        }
    }

    /// <summary>
    /// Lists the entity types for which a type declares a scope through <c>IScoped</c>.
    /// </summary>
    internal static IEnumerable<ITypeSymbol> ScopedFor(this INamedTypeSymbol type)
    {
        foreach (var candidate in type.AllInterfaces)
        {
            if (candidate.IsCoreInterface() && candidate.Name == KnownNames.Scoped)
            {
                yield return candidate.TypeArguments[0];
            }
        }
    }

    /// <summary>
    /// Tells whether a context implements <c>IConfigureApi</c> for itself, directly or through a base class. A base
    /// class that implements it for another type, such as itself, does not count.
    /// </summary>
    /// <param name="context">The context.</param>
    /// <param name="implementation">
    /// The method that implements <c>ConfigureApi</c> for the context, or <see langword="null"/> when there is none, as
    /// in code that does not compile; the context still counts as configuring its API then.
    /// </param>
    /// <returns>Whether the context implements <c>IConfigureApi</c> for itself.</returns>
    internal static bool ConfiguresApi(this INamedTypeSymbol context, out IMethodSymbol? implementation)
        => context.ConfiguresApi(context, out implementation);

    /// <summary>
    /// Tells whether a type, the context itself or the API class that declares it, implements <c>IConfigureApi</c> for
    /// the context, directly or through a base class. A base class that implements it for another type, such as
    /// itself, does not count.
    /// </summary>
    /// <param name="type">The type that may implement the interface.</param>
    /// <param name="context">The context the interface must name.</param>
    /// <param name="implementation">
    /// The method that implements <c>ConfigureApi</c> for the context, or <see langword="null"/> when there is none, as
    /// in code that does not compile; the type still counts as configuring the API then.
    /// </param>
    /// <returns>Whether the type implements <c>IConfigureApi</c> for the context.</returns>
    internal static bool ConfiguresApi(this INamedTypeSymbol type, INamedTypeSymbol context, out IMethodSymbol? implementation)
    {
        var configures = false;
        foreach (var candidate in type.AllInterfaces)
        {
            if (candidate.IsCoreInterface()
                && candidate.Name == KnownNames.ConfigureApi
                && SymbolEqualityComparer.Default.Equals(candidate.TypeArguments[0], context))
            {
                configures = true;
                foreach (var member in candidate.GetMembers("ConfigureApi"))
                {
                    if (type.FindImplementationForInterfaceMember(member) is IMethodSymbol method)
                    {
                        implementation = method;
                        return true;
                    }
                }
            }
        }

        implementation = null;
        return configures;
    }

    /// <summary>
    /// Tells whether generated code in the same assembly can name the type.
    /// </summary>
    internal static bool IsAccessibleFromAssembly(this INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? current = type; current is not null; current = current.ContainingType)
        {
            if (current.IsFileLocal
                || current.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Tells whether a type, the types it is nested in and its type arguments are all public.
    /// </summary>
    internal static bool IsPublicEverywhere(this ITypeSymbol type)
    {
        switch (type)
        {
            case IArrayTypeSymbol array:
                return array.ElementType.IsPublicEverywhere();
            case IPointerTypeSymbol pointer:
                return pointer.PointedAtType.IsPublicEverywhere();
            case INamedTypeSymbol named:
                for (INamedTypeSymbol? current = named; current is not null; current = current.ContainingType)
                {
                    if (current.DeclaredAccessibility != Accessibility.Public)
                    {
                        return false;
                    }
                }

                return named.TypeArguments.All(static a => a.IsPublicEverywhere());
            default:
                return true;
        }
    }

    /// <summary>
    /// Returns the name that generated classes and methods for a marked context start with: the context's name, or for
    /// a nested context the names of the types it is nested in and its own, joined by underscores (<c>Outer_ShopContext</c>),
    /// so that same-named contexts nested in different types of one namespace do not collide.
    /// </summary>
    internal static string GeneratedBaseName(this INamedTypeSymbol context)
    {
        var name = context.Name;
        for (var container = context.ContainingType; container is not null; container = container.ContainingType)
        {
            name = container.Name + "_" + name;
        }

        return name;
    }

    /// <summary>
    /// Tells whether a type or one of the types it is nested in has type parameters.
    /// </summary>
    internal static bool IsOpenGeneric(this INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? current = type; current is not null; current = current.ContainingType)
        {
            if (current.IsGenericType)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Lists the full names of the base classes of a type, nearest first, without <see cref="object"/>.
    /// </summary>
    internal static IEnumerable<string> BaseClassNames(this ITypeSymbol type)
        => type.BaseClasses().Select(static b => b.FullName());

    /// <summary>
    /// Lists the base classes of a type, nearest first, without <see cref="object"/>.
    /// </summary>
    internal static IEnumerable<INamedTypeSymbol> BaseClasses(this ITypeSymbol type)
    {
        for (var current = type.BaseType; current is not null && current.SpecialType != SpecialType.System_Object; current = current.BaseType)
        {
            yield return current;
        }
    }

    /// <summary>
    /// Tells whether the name generated code gives a type names that very type in a compilation, with its type
    /// arguments. It does not when the compilation declares a type of the same full name itself, as through a source
    /// file linked into two projects, which C# then names instead (CS0436), nor when two referenced assemblies declare
    /// one (CS0433). A hook another assembly lists may name such a type of that assembly; generated code that names it
    /// would name another type, and fail to compile.
    /// </summary>
    internal static bool IsNamedAsItselfIn(this ITypeSymbol type, Compilation compilation)
        => type switch
        {
            IArrayTypeSymbol array => array.ElementType.IsNamedAsItselfIn(compilation),
            INamedTypeSymbol named => SymbolEqualityComparer.Default.Equals(
                    compilation.GetTypeByMetadataName(MetadataFullName(named.OriginalDefinition)),
                    named.OriginalDefinition)
                && named.TypeArguments.All(a => a.IsNamedAsItselfIn(compilation)),
            _ => true,
        };

    internal static bool DerivesFrom(this ITypeSymbol type, string metadataName)
    {
        for (var current = type.BaseType; current is not null; current = current.BaseType)
        {
            if (current.ToDisplayString() == metadataName)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Lists the entity types of a context: the type arguments of its <c>DbSet</c> properties, by property name.
    /// </summary>
    internal static IEnumerable<(string SetName, INamedTypeSymbol Entity)> EntitySets(this INamedTypeSymbol context)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (INamedTypeSymbol? current = context; current is not null; current = current.BaseType)
        {
            foreach (var member in current.GetMembers())
            {
                if (member is IPropertySymbol { IsStatic: false, IsIndexer: false, Type: INamedTypeSymbol set } property
                    && CoreTypes.IsDbSet(set)
                    && set.TypeArguments[0] is INamedTypeSymbol entity
                    && seen.Add(property.Name))
                {
                    yield return (property.Name, entity);
                }
            }
        }
    }

    private static bool BaseClassesArePublic(ITypeSymbol type)
    {
        for (var current = type.BaseType; current is not null; current = current.BaseType)
        {
            if (!current.IsPublicEverywhere())
            {
                return false;
            }
        }

        return true;
    }

    // The name GetTypeByMetadataName looks a type up by: namespace, containing types after '+', and generic arity.
    private static string MetadataFullName(INamedTypeSymbol type)
    {
        var name = type.MetadataName;
        for (var containing = type.ContainingType; containing is not null; containing = containing.ContainingType)
        {
            name = containing.MetadataName + "+" + name;
        }

        return type.ContainingNamespace is { IsGlobalNamespace: false } ns ? ns.ToDisplayString() + "." + name : name;
    }
}
