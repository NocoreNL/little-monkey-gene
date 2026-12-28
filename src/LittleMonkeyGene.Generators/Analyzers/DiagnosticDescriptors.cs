using Microsoft.CodeAnalysis;

namespace LittleMonkeyGene.Generators.Analyzers;

/// <summary>
/// The diagnostics reported about hook classes, caller context classes, operation classes, scopes and legacy
/// convention methods.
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

    internal static readonly DiagnosticDescriptor HookOnDerivedType = new(
        "LMG009",
        "Step, wrapper, validator or authorizer on a derived type",
        "'{0}' in assembly '{1}' implements {2} for '{3}', a type derived from an entity; it is not applied to a '{3}' reached through the set of the entity it derives from, only filters are",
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
        "'{0}' is marked with {1} but is generic; no API wiring is generated for it",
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

    internal static readonly DiagnosticDescriptor CallerContextValueNotVisibleToContext = new(
        "LMG018",
        "Caller context class for a type another project cannot name",
        "'{0}' is in a project that declares no context but is a caller context for '{1}', which is not public; the context's project cannot register it",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    internal static readonly DiagnosticDescriptor ContextNotAccessible = new(
        "LMG019",
        "Marked context cannot be named by generated code",
        "'{0}' is marked with {1} but is private, protected or file-local, or nested in such a type; no API wiring is generated for it",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor DuplicateOperation = new(
        "LMG020",
        "Two operations with the same name and binding",
        "'{0}' and '{1}' are both operations named '{2}' {3}; overloads are not supported, so rename one with [OperationName]",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor OperationNameCollides = new(
        "LMG021",
        "Operation name collides with a set, a member of the bound type, or a reserved segment",
        "The operation name '{0}' of '{1}' collides with {2}; rename it with [OperationName]",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor OperationResultNotAllowed = new(
        "LMG022",
        "Action returns a query, or function returns NoResult",
        "'{0}' {1}",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor EntityInOperationRecord = new(
        "LMG023",
        "Entity type inside a parameter or result record",
        "'{0}' carries the entity type '{1}' in {2}; arguments and records cannot contain entities, so that no entity leaves without its filters: only a result can be an entity, an IQueryable<T>, an IReadOnlyList<T> or an array of one",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        customTags: WellKnownDiagnosticTags.NotConfigurable);

    internal static readonly DiagnosticDescriptor OperationTypeNotSupported = new(
        "LMG024",
        "Parameter or result type the adapters cannot carry",
        "'{0}' uses '{1}' in {2}: {3}",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        customTags: WellKnownDiagnosticTags.NotConfigurable);

    internal static readonly DiagnosticDescriptor OperationBindingNotEntity = new(
        "LMG025",
        "Bound type is not an entity of the marked context",
        "'{0}' {1}, so it is not registered",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor OperationCannotBeRegistered = new(
        "LMG026",
        "Operation class not sealed, without a public constructor, or with two operation interfaces",
        "'{0}' implements an operation interface but {1}; an operation must be a sealed, non-generic class with a public constructor that generated code can name, implementing one operation interface",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor OperationTakesApi = new(
        "LMG027",
        "Operation takes IApi, IApiCaller or IDbContextFactory",
        "'{0}' takes '{1}' in its constructor, which reads and writes in another scope and transaction, outside the operation's unit and without its Invocation; use the operation context instead",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor NavigationOverApiQuery = new(
        "LMG028",
        "Navigation inside a lambda over ctx.Query",
        "'{0}' reaches '{1}' inside a lambda over ctx.Query, which filters and authorizes the root only, so '{1}' is read without its filters; compute values from related entities through ctx.Api instead",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor FunctionUsesDbSet = new(
        "LMG029",
        "Function uses a DbSet directly",
        "'{0}' is a function and uses a DbSet directly, which skips the filters and authorizers; read through ctx.Query or ctx.Api instead",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor OperationWithoutContext = new(
        "LMG030",
        "Operation class in a project without a marked context",
        "'{0}' is not registered: this project declares no context, with [ApiContext] or [ApiContext<TContext>]; move it to the project that declares one",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor TypedMethodsCollide = new(
        "LMG031",
        "Two operations get the same typed in-process method",
        "'{0}' and '{1}' both get the in-process method '{2}'; rename one with [OperationName]",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor ConfigureApiLambdaNotProperty = new(
        "LMG032",
        "ConfigureApi lambda is not a property access",
        "'{0}' is not a property of the context or entity; ConfigureApi accepts only plain property access",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor NavigationToTypeWithoutSet = new(
        "LMG033",
        "Navigation to a type without a DbSet",
        "Navigation '{0}.{1}' leads to '{2}', which has no DbSet; add the DbSet or hide the navigation in ConfigureApi",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: NavigationToTypeWithoutSetDescription,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    internal static readonly DiagnosticDescriptor HookNotVisibleToContext = new(
        "LMG034",
        "Hook or caller context class not visible to the context's project",
        "'{0}' is in a project that declares no context but is not public, has no public constructor, or names a type that is not public; the context's project cannot register it",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    // Reported by HookClassAnalyzer, once per stale listing, in a project with a context that gets generated code: only
    // there are referenced listings wired.
    internal static readonly DiagnosticDescriptor ReferencedHookUnavailable = new(
        "LMG035",
        "Listed hook or caller context class cannot be registered",
        "'{0}' is listed by assembly '{1}' but is not a hook or caller context class that can be registered; rebuild '{1}'",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    // Reported by HookClassAnalyzer at each of the project's own sources when there are two of them, and once, without
    // a location, when a referenced assembly lists one of them.
    internal static readonly DiagnosticDescriptor MoreThanOneQuerySource = new(
        "LMG036",
        "More than one IQuerySource for an entity",
        "'{0}' has more than one IQuerySource: {1}; an entity has at most one source",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    internal static readonly DiagnosticDescriptor ConfigureApiForAnotherContext = new(
        "LMG037",
        "ConfigureApi implemented for another context",
        "{0}",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: ConfigureApiForAnotherContextDescription);

    // Reported by HookClassAnalyzer for the project's own sources only; a listed one may be meant for another context.
    internal static readonly DiagnosticDescriptor QuerySourceNotOnEntity = new(
        "LMG038",
        "Query source for a type that is not an exposed entity",
        "'{0}' implements IQuerySource<{1}>, which is not an exposed entity; a query source applies only to the entity type itself",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    // Reported by HookClassAnalyzer, once per listed class and foreign type, in a project with a context that gets
    // generated code: only there are referenced listings wired.
    internal static readonly DiagnosticDescriptor ListedHookNamesOtherType = new(
        "LMG039",
        "Listed hook or caller context class names a type that is another type here",
        "'{0}' in assembly '{1}' names '{2}' of assembly '{3}', but '{2}' names another type in this project, as when a source file is linked into both projects; nothing '{0}' declares for '{2}' is registered; declare '{2}' in one project and reference it from the other",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    // Reported by ContextDeclarationAnalyzer at each declaration the drop rule refuses for a fault that no compiler
    // error and no other rule reports; the message is worded by DeclarationFault, DeclaredTwice or GeneratedNameTaken.
    internal static readonly DiagnosticDescriptor ContextDeclarationFault = new(
        "LMG042",
        "Context declared twice, or not public to an API class",
        "{0}",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    // Reported by ContextDeclarationAnalyzer, in a project that declares a context, at each type whose own interfaces
    // name IForContext<T> with a T no declaration of the project names, once per such T.
    internal static readonly DiagnosticDescriptor ForContextNotDeclared = new(
        "LMG041",
        "IForContext names a context this project does not declare",
        "'{0}' implements IForContext<{1}>, but this project does not declare '{1}'; declare it with [ApiContext] or [ApiContext<{1}>], or remove the marker",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    private const string Category = "LittleMonkeyGene";

    private const string NavigationToTypeWithoutSetDescription =
        "An entity type without a DbSet has no binding, so a navigation to it cannot be served. The check reads the "
        + "DbSet properties of the marked context, the public properties of its entity types and the Hide calls in "
        + "ConfigureApi whose lambdas it can read; startup checks the real model and is authoritative. It cannot see "
        + "OnModelCreating, so a class declared in the project that is configured there as anything but an entity is a "
        + "known false alarm, which a project can suppress: an owned type configured with OwnsOne, a value object "
        + "mapped through a value converter, or a spatial type. A shadow navigation is missed. Classes declared in "
        + "other assemblies are not reported.";

    private const string ConfigureApiForAnotherContextDescription =
        "The generated model calls only the ConfigureApi of IConfigureApi<TContext> for the marked context itself. One "
        + "implemented for another type, such as a base class that implements it for itself, is never called, so what it "
        + "hides or makes nested-only would be exposed. It is reported even when the context also implements its own. In the "
        + "API-class form, the API class must implement it for the context its attribute names, and the context must not "
        + "implement it for itself: only the API class's is called.";

    /// <summary>
    /// Words the advice of LMG007 for a hook, a caller context class or an operation.
    /// </summary>
    internal static string DbContextAdvice(ConstructorOwner owner, string className, string parameterType)
        => owner switch
        {
            ConstructorOwner.CallerContext => $"'{className}' takes a database context in its constructor; caller contexts run before the operation's database context is created, so injecting one creates it before the caller's values are applied",
            ConstructorOwner.Operation => $"'{className}' takes a database context in its constructor; operations must use the database context of their unit through the operation context, such as 'context.Query' or an action's 'context.Db'; an injected '{parameterType}' may be a different instance, outside the operation's transaction",
            _ => $"Hooks must use the database context of the current operation through the hook context, for example 'context.Set<T>()'; an injected '{parameterType}' may be a different instance",
        };

    /// <summary>
    /// Words the message of LMG037: a declaration that implements <c>IConfigureApi</c> for another type than the context
    /// it declares, or, when <paramref name="configured"/> is <see langword="null"/>, a context that implements it for
    /// itself while an API class declares it.
    /// </summary>
    /// <param name="declaration">The name of the type that carries the attribute: the context, or the API class.</param>
    /// <param name="context">The name of the declared context.</param>
    /// <param name="configured">The name of the type the declaration's <c>IConfigureApi</c> names, or <see langword="null"/>.</param>
    /// <returns>The message.</returns>
    internal static string ConfigureApiFault(string declaration, string context, string? configured)
        => configured is not null
            ? $"'{declaration}' declares the API of '{context}' but implements IConfigureApi<{configured}>; implement IConfigureApi<{context}> so its ConfigureApi applies"
            : $"'{context}' implements IConfigureApi<{context}>, but '{declaration}' declares its API, so that ConfigureApi is not called and what it hides would be exposed; implement IConfigureApi<{context}> on '{declaration}' and remove it from '{context}'";

    /// <summary>
    /// Words the message of LMG042 for a fault of a single declaration that no other diagnostic reports.
    /// </summary>
    /// <param name="fault">
    /// The fault: <c>Record</c>, <c>IsDbContext</c>, <c>DeclaredInReference</c>, <c>ContextNotPublic</c> or
    /// <c>EntityNotPublic</c>; or <c>Generic</c> or <c>NotNameable</c> of the context an API class declares, when the API
    /// class itself is neither, so that LMG011 and LMG019 do not report it.
    /// </param>
    /// <param name="declaration">The type that carries the attribute.</param>
    /// <param name="context">The context it declares.</param>
    /// <param name="entity">The entity type that is not public, for <c>EntityNotPublic</c>; otherwise <see langword="null"/>.</param>
    /// <returns>The message.</returns>
    internal static string DeclarationFault(Generators.DeclarationFault fault, INamedTypeSymbol declaration, INamedTypeSymbol context, INamedTypeSymbol? entity = null)
        => fault switch
        {
            Generators.DeclarationFault.Generic => $"'{declaration.Name}' declares '{context.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}', which is generic or nested in a generic type; no API wiring is generated for a generic context; declare a context without type parameters that derives from it",
            Generators.DeclarationFault.NotNameable => $"'{declaration.Name}' declares '{context.Name}', which is private, protected or file-local, or nested in such a type; no API wiring is generated for it; make it and the types it is nested in internal or public, and not file-local",
            Generators.DeclarationFault.Record => $"'{declaration.Name}' is a record; declare the context with [ApiContext<{context.Name}>] on a class",
            Generators.DeclarationFault.IsDbContext => $"'{declaration.Name}' is a database context; put [ApiContext] on it, or [ApiContext<{context.Name}>] on a class that is not a context",
            Generators.DeclarationFault.DeclaredInReference => $"'{context.Name}' is marked [ApiContext] in assembly '{context.ContainingAssembly.Name}', which declares it there; remove [ApiContext<{context.Name}>] from '{declaration.Name}', or [ApiContext] from the context",
            Generators.DeclarationFault.ContextNotPublic => $"'{context.Name}' in assembly '{context.ContainingAssembly.Name}' is not public; a context declared by an API class in another assembly must be public, as must its entity types; make it public, or put [ApiContext] on the context in its own project",
            Generators.DeclarationFault.EntityNotPublic => $"'{entity?.Name}' of '{context.Name}' is not public; a context declared by an API class in another assembly exposes public entity types only; make it public",
            _ => throw new ArgumentOutOfRangeException(nameof(fault), fault, "Another diagnostic reports this fault, or it is none."),
        };

    /// <summary>
    /// Words the message of LMG042 for a context with more than one declaration in the compilation, or a class that
    /// carries both forms of the attribute.
    /// </summary>
    /// <param name="context">The name of the context.</param>
    /// <param name="declarations">The names of the declaring classes, in full-name order.</param>
    /// <returns>The message.</returns>
    internal static string DeclaredTwice(string context, IEnumerable<string> declarations)
        => $"'{context}' is declared more than once: by {string.Join(", ", declarations.Select(static d => $"'{d}'"))}; declare a context once, with [ApiContext] on the context or [ApiContext<{context}>] on one class";

    /// <summary>
    /// Words the message of LMG042 for a generated class whose name is already taken: by a type of the compilation, such
    /// as the declaration itself or another declaration, or, when <paramref name="otherContext"/> is set, by a class
    /// generated for another context.
    /// </summary>
    /// <param name="name">The simple name of the generated class.</param>
    /// <param name="context">The name of the context the class is generated for.</param>
    /// <param name="declaration">The name of the type that takes the name, used when <paramref name="otherContext"/> is <see langword="null"/>.</param>
    /// <param name="otherContext">The name of the other context whose generated class takes the name, or <see langword="null"/>.</param>
    /// <returns>The message.</returns>
    internal static string GeneratedNameTaken(string name, string context, string declaration, string? otherContext)
        => otherContext is null
            ? $"The generated class '{name}' of '{context}' would have the name of '{declaration}'; rename '{declaration}' or move the declaration to another namespace"
            : $"The generated class '{name}' of '{context}' would have the name of the class generated for '{otherContext}'; rename '{otherContext}' or move the declaration to another namespace";

    /// <summary>
    /// Words the advice of LMG012 for a hook, a caller context class or an operation.
    /// </summary>
    internal static string ServiceProviderAdvice(ConstructorOwner owner, string className, string parameterType)
        => owner switch
        {
            ConstructorOwner.CallerContext => $"'{className}' takes a service provider in its constructor; take the services it fills as constructor parameters instead",
            ConstructorOwner.Operation => $"'{className}' takes a service provider in its constructor; take the services the operation uses as constructor parameters instead",
            _ => $"'{className}' takes '{parameterType}' in its constructor, which hides what the hook depends on; take the services it needs as constructor parameters instead",
        };
}
