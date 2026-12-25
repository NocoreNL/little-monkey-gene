using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;

namespace LittleMonkeyGene.Generators;

/// <summary>
/// The classes the assemblies a compilation references list in their <c>LittleMonkeyGeneHooks</c> attribute, read once
/// per compilation, so that the generator, which wires them, and the analyzers, which check them, read them alike. The
/// cache is shared between the analyzers only: the generator's compilation is not the analyzer driver's.
/// </summary>
internal sealed class ReferencedClasses
{
    private static readonly ConditionalWeakTable<Compilation, ReferencedClasses> Cache = new();

    private ReferencedClasses(ImmutableArray<ListedClass> listed)
    {
        Listed = listed;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        Merged = [.. listed.Where(l => seen.Add(l.Name))];
    }

    /// <summary>
    /// Gets every listing, ordered by the type's name and then by the assembly that lists it. A type listed by two
    /// assemblies appears twice, so that each stale listing gets its own LMG035; a type an assembly lists twice appears
    /// once.
    /// </summary>
    internal ImmutableArray<ListedClass> Listed { get; }

    /// <summary>
    /// Gets one listing per type, for the alphabetically first assembly that lists it, so that a type reachable twice is
    /// wired once.
    /// </summary>
    internal ImmutableArray<ListedClass> Merged { get; }

    /// <summary>
    /// Returns the referenced classes of a compilation, read on first use.
    /// </summary>
    internal static ReferencedClasses For(Compilation compilation, CancellationToken cancellationToken)
        => Cache.GetValue(compilation, c => Read(c, cancellationToken));

    /// <summary>
    /// Lists the merged listings whose type the compilation does not declare itself, compared by fully qualified name,
    /// with <c>global::</c>: a class that is both, as through a linked file, is the local class that C# names.
    /// </summary>
    /// <param name="localFullNames">The fully qualified names of the compilation's own classes.</param>
    internal IEnumerable<ListedClass> NotDeclaredLocally(IEnumerable<string> localFullNames)
    {
        var local = new HashSet<string>(localFullNames, StringComparer.Ordinal);
        return Merged.Where(l => !local.Contains(l.Name));
    }

    private static ReferencedClasses Read(Compilation compilation, CancellationToken cancellationToken)
    {
        var seen = new HashSet<(string Name, string Assembly)>();
        return new ReferencedClasses(
        [
            .. ReferencedListings.Read(compilation, cancellationToken)
                .Select(listed => new ListedClass(listed.Type, listed.Assembly.Identity.Name, compilation))
                .Where(l => seen.Add((l.Name, l.Assembly)))
                .OrderBy(static l => l.Name, StringComparer.Ordinal)
                .ThenBy(static l => l.Assembly, StringComparer.Ordinal),
        ]);
    }
}
