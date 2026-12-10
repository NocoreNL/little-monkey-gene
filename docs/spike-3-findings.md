# Spike 3 findings: hook pipeline

Date: 2026-12-03. Stack: .NET SDK 11.0.100, EF Core 11.0.0 (SQLite provider in tests), Roslyn 5.12.0, xUnit v3 4.0.3, AwesomeAssertions 9.6.0, StyleCop.Analyzers 1.3.180.

Everything below was observed in this repository. The suite is 129 tests in three projects, all passing, and the solution builds with 0 warnings under `TreatWarningsAsErrors`.

## What the spike proves

- **Typed hooks replace conventions.** A hook is a class implementing a small interface. A misspelled member is a compile error; nothing is looked up by name.
- **The generator wires hooks without reflection.** For a context marked `[ApiContext]` it emits a registration method, a validation method and a `BuildModel()` that contains only calls with closed type arguments. The end-to-end project registers no hook by hand and its six tests pass.
- **No reflection APIs in the core.** A search of `src/LittleMonkeyGene.Core` for `MakeGeneric`, `Activator.`, `GetMethod(`, `GetProperty(`, `.Compile()`, `GetCustomAttribute` and `GetTypes(` finds nothing. The core uses `typeof` and `IsAssignableFrom` only to compare types.
- **Typed bindings replace `MakeGenericMethod`.** `EntityBinding<T>` and `NavigationBinding<TParent, TChild>` sit behind non-generic base classes. The pipeline finds a binding by set or navigation name and calls a virtual method.
- **`static abstract` scopes work,** including when `Scope` is implemented explicitly. A scope is read once through a constrained call (`TFilter.Scope(scope)`).
- **Base-type filters work.** `IFilter<ITenantOwned>` is rewritten onto `Product` by replacing the parameter with a cast. EF Core translates the result; a read with a base-type filter, a scoped filter and one navigation hop is a single `SELECT`.
- **Scopes behave as designed.** A filter scoped to the root is skipped when the entity is reached through a navigation, an exclusion scope applies everywhere else, and a filter that is out of scope is never resolved from the container.
- **The write contract holds.** Before, validate, wrapper, after and after-commit run in that order. A rejection or exception before the commit leaves no row. A failing after-commit hook does not change the result, and the next one still runs.
- **Startup validation catches what the compiler cannot,** for example a scope that names a `[NotMapped]` property, and reports all faults in one exception.
- **The generator is incremental.** Adding an unrelated class leaves the output step cached.

## Trim and AOT warnings met and how each was handled

`LittleMonkeyGene.Core` has `IsAotCompatible` on and builds with 0 warnings. No suppressions were needed.

| Met | Where | Handling |
|---|---|---|
| IL2091: `DbContext.Set<TEntity>()` requires constructors, fields, properties and interfaces to be preserved on `TEntity` | `HookContext.Set<T>`, `EntityBinding<T>`, `EntityBuilder<T>`, `ApiModelBuilder.Entity<T>` | The same `DynamicallyAccessedMembers` annotation is declared on each of those type parameters (`Trimming.EntityMembers`). Generated code passes concrete types, so it satisfies the annotation. |
| IL2072: `IModel.FindEntityType(Type)` requires the same annotation on a `Type` value | `ApiModelValidator` | Avoided: the validator indexes `IModel.GetEntityTypes()` by `ClrType` instead. |
| None for `Queryable.Where`, `SelectMany`, `Select` or EF's `ToListAsync` | `QueryOperators` | Nothing needed. They are kept in one class in case that changes. |

Building the end-to-end project with `IsAotCompatible` on produced no warning in the generated file. The only warnings were in application code that touches EF Core directly:

- IL2026 and IL3050 on the `DbContext(DbContextOptions)` constructor ("EF Core isn't fully compatible with trimming / NativeAOT").
- IL3050 on `Database.EnsureCreated()`.

This matches the feasibility study: our own code is clean, and end-to-end Native AOT is blocked by EF Core.

## Places where the design had to bend

- **`[HookOrder]` is read by the generator, not by the core.** Reading the attribute at run time would be reflection. Registration methods for steps and wrappers take `int order = 0`, and the generator passes the attribute's value. Hand registration passes the order explicitly.
- **LMG001 and LMG009 are reported at the end of compilation.** Whether a hook's type is an entity is only known once every marked context has been seen. They are skipped when the project has no marked context.
- **A hook class that generated code cannot name is a compile error (LMG010).** This affects private or protected nested classes and `file` classes. A generic `[ApiContext]` class is an error too (LMG011). A marked context that generated code cannot name (private, protected or `file`, or nested in such a type) gets no output and LMG019, instead of generated code that does not compile. A context nested in other types gets generated names that start with them (`Outer_ShopContextApi`, `AddOuter_ShopContextApi`, `Outer_ShopContextOData`), so two nested contexts with one name no longer collide; top-level names are unchanged.
- **Filters on a derived entity are also registered on its base entities** (`DerivedFilter`), so they follow their rows through a base set or a base-typed navigation, as the design requires. Such a filter applies everywhere on the base entity; a scope declared on it is honoured only on the derived entity's own set.
- **Values the database generates on insert are reset before every attempt,** so a retried insert does not carry the key of the rolled-back attempt. This is exercised with a retrying execution strategy on SQLite.
- **`OperationScope` carries the item bag,** so every hook of one operation shares `HookContext.Items`.
- **Generated files use `#nullable enable annotations`.** Nullability warnings in generated code are not something the developer can act on, and nullable navigations would otherwise break a warnings-as-errors build.
- **On rejection or failure before the commit, the operation's change tracker is cleared,** so that a retry does not see a stale added entity.
- **`dotnet test` on .NET 11 needs the Microsoft.Testing.Platform runner.** It is enabled in `global.json`; the command is `dotnet test`, or `dotnet test --project <path>` for one project.
- **Generator models are one type per file** to satisfy StyleCop, instead of a single `Models.cs`.
- **StyleCop.Analyzers 1.3.180 (stable) handled current C# syntax** in this code base, including primary constructors and collection expressions. The beta fallback was not needed.

## Not covered

- Update and delete, `$expand` and projections, `IQuerySource<T>`, `IApiQuery`, `IConfigureApi`, changesets.
- Hooks in other projects and the aggregated registration.
- Steps, wrappers and authorizers on a type derived from an entity (LMG009 warns about them).
- Code fixes for the analyzers.
- A `DbContext` per operation through `IDbContextFactory`; the tests pass one context per call by hand.
- More than one marked context per application: the generated method registers `ApiModel` as a singleton.
- The IDE cost of finding hooks by scanning class declarations. Nothing was measured.
- A Native AOT publish. Only analyzer cleanliness was checked.
- CI, SonarCloud, the Aikido scan and the DotNetDocs help file.

## Open risks for the next spike

- **Operators with a second type parameter.** `NavigationBinding<TParent, TChild>` covers `SelectMany` and `Select` for navigations, because the generator can name both types. `OrderBy<T, TKey>` and `Select<T, TResult>` for arbitrary properties are not covered; value-type keys need real instantiations under AOT. This belongs to the query translator and should be added to the risks in the feasibility study.
- **Filters inside `$expand`.** The spike proves filters at the root and after one navigation hop. Placing a predicate inside a nested projection is untested.
- **Shadow and fluent-only navigations.** The generator sees CLR properties only. The startup check reports a navigation that is not in the model, but a navigation that exists only in the model is invisible to the generator.
- **Retries.** One retry path is tested (a transient failure in an after-step). A commit whose outcome is unknown is retried without a check that it did not succeed, so a duplicate insert is possible; SQL Server identity columns are untested.
- **Parallel operations.** Nothing here runs two operations at once on one request scope; that is for the Hot Chocolate spike.

## Known gaps left open

Found by the independent review of the branch and deliberately not fixed in the spike:

- A second `DbSet` of the same entity type is dropped by the generator without a diagnostic.
- ~~A scope declared on a base-type filter (`IFilter<ITenantOwned>, IScoped<ITenantOwned>`) is ignored; the filter applies everywhere. That is the safe direction, but there is no diagnostic.~~ Closed 2026-12-08: the generator registers such a filter with `ScopedBaseFilter` / `ScopedBaseAsyncFilter`, and the scope is honoured on every entity it is registered on. A hop matches the navigation of the same name by which the entity is reached; startup validation fails, naming the hook, the entity and the hop, for each of those entities a hop does not lead to (or reaches only through a navigation `ConfigureApi` hides), so every hop must reach every entity the filter is registered on; a scope that differs per entity needs a filter per entity.
- The scope analyzer reports `c => c.Products!` and `c => (c.Products)` (LMG002) although the runtime accepts them, and reports an empty scope (LMG003) when `Scope` delegates to a helper method. It does not check that the member is a navigation; the startup check does.
- A nullable reference navigation without a filter on its target can return `null` items.
- A `null` entity set name throws `ArgumentNullException` instead of returning a problem.
- An insert on a context that already has an open transaction throws, and unrelated pending changes on that context are saved with it.
- LMG005 rejects an abstract base class for hooks even when a concrete subclass is wired correctly.
- Building under a symlinked path (for example `/tmp` on macOS) does not pick up `.editorconfig`, so StyleCop rules that are switched off there fire.
- No test shows a root filter restricting what is reached through a navigation, or a root authorizer denying a navigation request, although the code does both.
