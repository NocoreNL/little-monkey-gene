## Release 0.1.0

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
LMG001 | LittleMonkeyGene | Warning | Hook for a type that is not an entity
LMG002 | LittleMonkeyGene | Error | Scope lambda is not a property access
LMG003 | LittleMonkeyGene | Error | Scope without a filter or without places
LMG004 | LittleMonkeyGene | Error | Scope mixes places and exceptions
LMG005 | LittleMonkeyGene | Error | Hook type cannot be registered
LMG006 | LittleMonkeyGene | Error | Synchronous and asynchronous filter for the same entity
LMG007 | LittleMonkeyGene | Warning | Hook takes a database context in its constructor
LMG008 | LittleMonkeyGene | Info | RESTier-style convention method
LMG009 | LittleMonkeyGene | Warning | Step, wrapper, validator or authorizer on a derived type
LMG010 | LittleMonkeyGene | Error | Hook class cannot be wired
LMG011 | LittleMonkeyGene | Error | Marked context must not be generic
LMG012 | LittleMonkeyGene | Warning | Hook takes a service provider in its constructor
LMG013 | LittleMonkeyGene | Error | Caller context class cannot be registered
LMG014 | LittleMonkeyGene | Warning | Class takes IHttpContextAccessor in its constructor
LMG015 | LittleMonkeyGene | Error | Caller context for a ClaimsPrincipal type
LMG016 | LittleMonkeyGene | Warning | Caller context for a primitive type
LMG017 | LittleMonkeyGene | Warning | Caller chain without a required value
LMG018 | LittleMonkeyGene | Warning | Caller context class for a type another project cannot name
LMG019 | LittleMonkeyGene | Error | Marked context cannot be named by generated code
LMG020 | LittleMonkeyGene | Error | Two operations with the same name and binding
LMG021 | LittleMonkeyGene | Error | Operation name collides with a set, a member of the bound type, or a reserved segment
LMG022 | LittleMonkeyGene | Error | Action returns a query, or function returns NoResult
LMG023 | LittleMonkeyGene | Error | Entity type inside a parameter or result record
LMG024 | LittleMonkeyGene | Error | Parameter or result type the adapters cannot carry
LMG025 | LittleMonkeyGene | Error | Bound type is not an entity of the marked context
LMG026 | LittleMonkeyGene | Error | Operation class not sealed, without a public constructor, or with two operation interfaces
LMG027 | LittleMonkeyGene | Error | Operation takes IApi, IApiCaller or IDbContextFactory
LMG028 | LittleMonkeyGene | Warning | Navigation inside a lambda over ctx.Query
LMG029 | LittleMonkeyGene | Warning | Function uses a DbSet directly
LMG030 | LittleMonkeyGene | Warning | Operation class in a project without a marked context
LMG031 | LittleMonkeyGene | Error | Two operations get the same typed in-process method
LMG032 | LittleMonkeyGene | Error | ConfigureApi lambda is not a property access
LMG033 | LittleMonkeyGene | Warning | Navigation to a type without a DbSet
LMG034 | LittleMonkeyGene | Warning | Hook or caller context class not visible to the context's project
LMG035 | LittleMonkeyGene | Warning | Listed hook or caller context class cannot be registered
LMG036 | LittleMonkeyGene | Error | More than one IQuerySource for an entity
LMG037 | LittleMonkeyGene | Error | ConfigureApi implemented for another context
LMG038 | LittleMonkeyGene | Error | Query source for a type that is not an exposed entity
LMG039 | LittleMonkeyGene | Warning | Listed hook or caller context class names a type that is another type here
