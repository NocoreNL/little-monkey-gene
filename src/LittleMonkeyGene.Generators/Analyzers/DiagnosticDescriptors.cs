using Microsoft.CodeAnalysis;

namespace LittleMonkeyGene.Generators.Analyzers;

/// <summary>
/// The diagnostics reported about hook classes, scopes and legacy convention methods.
/// </summary>
internal static class DiagnosticDescriptors
{
    internal static readonly DiagnosticDescriptor HookForUnknownEntity = new(
        "LMG001",
        "Hook for a type that is not an entity",
        "'{0}' is a hook for '{1}', which is not an entity set of a marked context in this project, nor a base type or interface of one",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    internal static readonly DiagnosticDescriptor ScopeLambdaNotProperty = new(
        "LMG002",
        "Scope lambda is not a property access",
        "A scope must name a navigation property directly, such as 'category => category.Products'",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor ScopeWithoutEffect = new(
        "LMG003",
        "Scope without a filter or without places",
        "'{0}' declares a scope for '{1}' {2}",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor ScopeMixed = new(
        "LMG004",
        "Scope mixes places and exceptions",
        "A scope either lists places (AtRoot, Via) or exceptions (ExceptRoot, Except), not both",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor HookCannotBeRegistered = new(
        "LMG005",
        "Hook type cannot be registered",
        "'{0}' implements a hook interface but is {1}; a hook must be a non-abstract, non-generic class",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor SyncAndAsyncFilter = new(
        "LMG006",
        "Synchronous and asynchronous filter for the same entity",
        "'{0}' implements both IFilter and IAsyncFilter for '{1}'; split it into two classes",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor HookTakesDbContext = new(
        "LMG007",
        "Hook takes a database context in its constructor",
        "{0}",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor RestierStyleName = new(
        "LMG008",
        "RESTier-style convention method",
        "'{0}' looks like a RESTier convention method; it is not called. Implement the matching hook interface instead.",
        Category,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor StepOnBaseType = new(
        "LMG009",
        "Step or wrapper on a base type",
        "'{0}' implements {1} for '{2}', a base type or interface of an entity; only filters are applied through base types for now",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    internal static readonly DiagnosticDescriptor HookNotAccessible = new(
        "LMG010",
        "Hook class cannot be wired",
        "'{0}' implements a hook interface but generated code cannot name it; make it and the types it is nested in internal or public, and not file-local",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor GenericContext = new(
        "LMG011",
        "Marked context must not be generic",
        "'{0}' is marked with [ApiContext] but is generic; no API wiring is generated for it",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor HookTakesServiceProvider = new(
        "LMG012",
        "Hook takes a service provider in its constructor",
        "{0}",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor CallerContextCannotBeRegistered = new(
        "LMG013",
        "Caller context class cannot be registered",
        "'{0}' implements ICallerContext but is {1}, so it is not registered; a caller context must be a non-abstract, non-generic class that generated code can name",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor TakesHttpContextAccessor = new(
        "LMG014",
        "Class takes IHttpContextAccessor in its constructor",
        "'{0}' takes 'IHttpContextAccessor' in its constructor, which reads ambient state; pass the value through For or a caller context instead",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor CallerContextForPrincipal = new(
        "LMG015",
        "Caller context for a ClaimsPrincipal type",
        "'{0}' implements ICallerContext<{1}>, but '{1}' derives from ClaimsPrincipal, so For binds it as the principal and the class never runs",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor CallerContextForPrimitive = new(
        "LMG016",
        "Caller context for a primitive type",
        "'{0}' implements ICallerContext<{1}>; one '{1}' value would feed every unrelated caller context class for it, so wrap it in a dedicated type",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor ChainWithoutRequiredValue = new(
        "LMG017",
        "Caller chain without a required value",
        "This operation runs without a value for the required caller context '{0}'",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor CallerContextNotRegistered = new(
        "LMG018",
        "Caller context class in a project without a marked context",
        "'{0}' is not registered: this project has no context marked [ApiContext]; register it by hand or move it to the project with the marked context",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    internal static readonly DiagnosticDescriptor ContextNotAccessible = new(
        "LMG019",
        "Marked context cannot be named by generated code",
        "'{0}' is marked with [ApiContext] but is private, protected or file-local, or nested in such a type; no API wiring is generated for it",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private const string Category = "LittleMonkeyGene";

    /// <summary>
    /// Words the advice of LMG007 for a hook or for a caller context class.
    /// </summary>
    internal static string DbContextAdvice(bool callerContext, string className, string parameterType)
        => callerContext
            ? $"'{className}' takes a database context in its constructor; caller contexts run before the operation's database context is created, so injecting one creates it before the caller's values are applied"
            : $"Hooks must use the database context of the current operation through the hook context, for example 'context.Set<T>()'; an injected '{parameterType}' may be a different instance";

    /// <summary>
    /// Words the advice of LMG012 for a hook or for a caller context class.
    /// </summary>
    internal static string ServiceProviderAdvice(bool callerContext, string className, string parameterType)
        => callerContext
            ? $"'{className}' takes a service provider in its constructor; take the services it fills as constructor parameters instead"
            : $"'{className}' takes '{parameterType}' in its constructor, which hides what the hook depends on; take the services it needs as constructor parameters instead";
}
