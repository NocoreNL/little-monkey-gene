using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace LittleMonkeyGene.Generators.Analyzers;

/// <summary>
/// Reports the declarations of a context that the drop rule of <see cref="ContextDeclarations"/> refuses for a fault no
/// compiler error and no other rule reports (LMG042): a context declared more than once, or by a class that carries both
/// forms of the attribute; an API class for a context its own assembly declares; <c>[ApiContext&lt;T&gt;]</c> on a record
/// or on a database context; a context an API class declares that is generic or that generated code cannot name; a
/// context of another assembly, or one of its entity types, that is not public; and a generated class whose name is
/// taken by another generated class or by a type of the compilation. A generic declaration (LMG011), one generated code
/// cannot name (LMG019), and a type argument that is no context (CS0311, CS0246) or cannot be accessed (CS0122) are left
/// to those.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ContextDeclarationAnalyzer : DiagnosticAnalyzer
{
    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = [DiagnosticDescriptors.ContextDeclarationFault];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();

        // A declaration in a generated-code file is checked as any other, as HookClassAnalyzer explains.
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);

        // Whether a context is declared twice, or a generated name taken, needs every declaration of the compilation,
        // so everything is reported once the compilation is complete, each declaration once.
        context.RegisterCompilationAction(Report);
    }

    /// <summary>
    /// Reports every refused declaration of the compilation once, at the declaring class's identifier.
    /// </summary>
    private static void Report(CompilationAnalysisContext context)
    {
        var compilation = context.Compilation;
        var declarations = ContextDeclarations.For(compilation);

        // Counted per attribute, as the drop rule counts them: a class with both forms counts twice.
        var perContext = declarations
            .GroupBy(static d => ContextDeclarations.ContextKey(d.Context), StringComparer.Ordinal)
            .ToDictionary(static g => g.Key, static g => g.ToList(), StringComparer.Ordinal);
        var sound = new List<(INamedTypeSymbol Declaration, INamedTypeSymbol Context)>();
        foreach (var group in declarations.GroupBy(static d => d.Declaration, SymbolEqualityComparer.Default))
        {
            var declaration = (INamedTypeSymbol)group.Key!;
            var fault = ContextDeclarations.Fault(declaration, compilation);
            if (fault is DeclarationFault.NoContext
                || (fault is DeclarationFault.Generic or DeclarationFault.NotNameable && !Wiring.CanName(declaration)))
            {
                // CS0311 or CS0246 report a type argument that is no context, and LMG011 and LMG019 a declaration that is
                // generic or cannot be named, which covers a context marked [ApiContext]. A context the assembly cannot
                // access (CS0122) is an error type to the attribute, so it declares nothing and never gets here. A
                // context an API class declares that is generic or cannot be named is reported below.
                continue;
            }

            var location = declaration.Locations[0];
            var twice = group.Where(d => perContext[ContextDeclarations.ContextKey(d.Context)].Count > 1).Select(static d => d.Context).FirstOrDefault();
            if (twice is not null || fault == DeclarationFault.BothForms)
            {
                var declared = twice ?? ContextDeclarations.DeclaredContext(declaration)!;
                var by = perContext[ContextDeclarations.ContextKey(declared)]
                    .Select(static d => d.Declaration)
                    .Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default)
                    .OrderBy(static d => d.FullName(), StringComparer.Ordinal)
                    .Select(static d => d.Name);
                Report(context, location, DiagnosticDescriptors.DeclaredTwice(declared.Name, by));
                continue;
            }

            var (_, declaredContext) = group.First();
            switch (fault)
            {
                case DeclarationFault.None:
                    sound.Add((declaration, declaredContext));
                    break;
                case DeclarationFault.EntityNotPublic:
                    foreach (var entity in ModelReader.ExposedEntities(declaredContext, out _)
                        .Select(static e => e.Entity)
                        .Where(static e => !e.IsPublicEverywhere())
                        .Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default))
                    {
                        Report(context, location, DiagnosticDescriptors.DeclarationFault(fault, declaration, declaredContext, entity));
                    }

                    break;
                default:
                    Report(context, location, DiagnosticDescriptors.DeclarationFault(fault, declaration, declaredContext));
                    break;
            }
        }

        ReportTakenNames(context, sound);
    }

    /// <summary>
    /// Reports a sound declaration, the only one of its context, one of whose generated names a type of the compilation
    /// takes (<see cref="ContextDeclarations.TakenBy"/>), or another such declaration's generated class, as
    /// <see cref="ContextDeclarations.Kept"/> drops it: once, for the first such name.
    /// </summary>
    private static void ReportTakenNames(CompilationAnalysisContext context, List<(INamedTypeSymbol Declaration, INamedTypeSymbol Context)> sound)
    {
        var names = sound.ToDictionary(
            static d => d.Declaration,
            static d => ContextDeclarations.GeneratedNames(d.Declaration, d.Context),
            SymbolEqualityComparer.Default);
        foreach (var (declaration, declared) in sound)
        {
            foreach (var name in names[declaration])
            {
                var simple = name.Substring(name.LastIndexOf('.') + 1);
                if (ContextDeclarations.TakenBy(name, context.Compilation) is { } taken)
                {
                    Report(context, declaration.Locations[0], DiagnosticDescriptors.GeneratedNameTaken(simple, declared.Name, taken.Name, null));
                    break;
                }

                var other = sound
                    .Where(d => !SymbolEqualityComparer.Default.Equals(d.Declaration, declaration) && names[d.Declaration].Contains(name, StringComparer.Ordinal))
                    .OrderBy(static d => d.Declaration.FullName(), StringComparer.Ordinal)
                    .Select(static d => d.Context)
                    .FirstOrDefault();
                if (other is not null)
                {
                    Report(context, declaration.Locations[0], DiagnosticDescriptors.GeneratedNameTaken(simple, declared.ToDisplayString(), declaration.Name, other.ToDisplayString()));
                    break;
                }
            }
        }
    }

    private static void Report(CompilationAnalysisContext context, Location location, string message)
        => context.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.ContextDeclarationFault, location, message));
}
