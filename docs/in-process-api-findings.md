# In-process API, part 1 findings: the core

Date: 2026-12-03. Stack: .NET SDK 11.0.100, EF Core 11.0.0 (SQLite provider in tests), xUnit v3 4.0.3, AwesomeAssertions 9.6.0. Design: "In-Process API Design" in the vault. Plan: `docs/superpowers/plans/2026-12-03-in-process-api-core.md`.

Everything below was observed on branch `feature/in-process-api`. The suite is 296 tests in three projects (Core 227, Generators 63, EndToEnd 6), all passing, and the solution builds with 0 warnings under `TreatWarningsAsErrors`. The counts include the fixes of the final whole-branch review.

## What part 1 proves

- **Caller lambdas can be guarded without reflection.** A rewriter in the core checks each predicate and ordering lambda against a positive grammar and a provenance rule, then rebuilds it with the filters of every entity it reaches placed inside it. Trees are rebuilt with `Update`, `Condition`, `Call` with a `MethodInfo` taken from a C# expression template, and `Expression.Lambda<TDelegate>`. A search of `src/LittleMonkeyGene.Core` for `MakeGeneric`, `Activator.`, `.Compile(`, `GetMethod(`, `GetProperty(`, `GetCustomAttribute`, `GetTypes(` and untyped `Expression.Lambda(` finds nothing.
- **EF Core 11 translates the guarded shapes.** A collection navigation becomes `nav.Where(filter)` inside the lambda. A reference gets a guard on the enclosing condition. An ordering gets a visibility rank and a key with a default for hidden rows. Each guarded query is one SQL command (tested).
- **Read authorization covers every entity type a lambda reaches.** One denial rejects the operation as a `Problem`; the query is never built.
- **It fails closed.** Unknown node types, extension nodes, `Invoke`, casts between entity types, `EF.Property` returning an entity, entity-valued conditionals, captured sets of entities, unregistered navigations, owned collections, navigations from an owned type to an entity and entity- or sequence-bodied ordering keys all throw `NotSupportedException` naming the expression. Each refusal is tested with its reason.
- **The typed API runs the existing pipeline.** `IApi<TContext>.For(user).With(value).Query<T>()` with `Where`, ordering, `Skip`, `Take`, one hop (`Select`, `SelectMany`) and four terminal calls; and `InsertAsync`. Authorizers, filters and the insert hooks are the existing binding code.
- **Every terminal call is one operation in a new scope.** The scope comes from the root provider, so a surrounding scope's state is not inherited (tested). Parallel operations for different tenants do not see each other's data (tested with 40 operations at once).
- **A forgotten required value fails loudly.** An operation without a required caller context class throws `InvalidOperationException` before any hook. A `With` value without a class throws too.
- **Results are untracked,** and a context from `IDbContextFactory` is used and disposed when one is registered.
- **Paging is stable.** The entity key ends every ordering that picks rows (`Skip`, `Take`, `FirstOrDefaultAsync`), so pages do not depend on the database. On a keyless entity type these calls throw `InvalidOperationException` during analysis, before any hook.
- **Filters are collected once per place per operation.** A hop target is registered with the guard session like a lambda's occurrence, so `Query<Order>().Where(o => o.Customer.Name != "x").Select(o => o.Customer)` collects the `Customer` filters once (tested; the first version collected them twice).
- **An insert carries one item only, with its owned entities.** An item whose navigation holds a related, non-owned entity is rejected as "invalid" before authorization, through the in-process API and, while it existed, through `ApiPipeline.InsertAsync` alike (that route was removed on 2026-12-04). Nothing is written and the item is not tracked. Owned entities are part of the item, so the check looks inside them: the value of an owned reference and every element of an owned collection are checked the same way, at any depth. A regular entity carried by an owned value (`Contact.Mailing`) is rejected, naming the path. The final review found that the first version skipped owned targets entirely, so such an entity was written without its hooks (tested now).
- **Owned types work in caller lambdas.** EF models an owned type as a navigation. An owned reference is part of its owner: the owner's place, no occurrence, no guard of its own (owned types are not hookable; the owner's guard covers them). Its mapped properties classify against the owned type, and nested owned references are transparent the same way. `c.Contact.Phone` works in `Where` and `OrderBy`; `o.Customer.Contact.Phone == "x"` carries the guard of `Customer`; `o.Customer.Contact != null` is false when the customer is hidden. Owned collections and navigations from an owned type to a regular entity are refused, each with its own `NotSupportedException` message.

## Places where the design had to bend

- **The reference guard is null-tolerant.** The plan placed `r != null && filter(r)` on the enclosing condition. That changed results for rows whose reference is genuinely missing: `o.Customer.Name != "Bob"` dropped an order without a customer only because `Customer` has a filter. The guard became `r == null || filter(r)`. A missing reference keeps EF's semantics; a hidden one makes the condition false, and true under negation. No value of a hidden row can influence the result. Hidden and missing can be told apart, which the foreign key already reveals. A reference without filters gets no guard.
- **Null checks behave by position.** Directly in predicate position (alone, or under `&&`, `||`, `!`), a null check reads a hidden reference as null: `o.Customer == null` is true for it. Inside an atom (`(o.Customer == null) == flag`, a conditional, a method argument) the check is an ordinary condition that reads the reference, so a hidden reference makes it false (true under negation). In an ordering key a hidden reference ranks last. No value leaks in any of these.
- **Hidden rows sort last; missing ones keep the provider's NULL position.** The ordering is a rank (`visible ? 0 : 1`), then the caller's key with a default for hidden rows. On SQLite a missing reference sorts first when ascending. This differs between providers.
- **A collection reached through a reference is not guarded inside its filter.** The design's rule 4 wrote `o.Customer.Orders.Where(x => customerFilter(o.Customer) && orderFilter(x))`. As built, the collection gets its own filter at the node and the reference's guard goes on the enclosing condition, like any reference.
- **Conversions in an ordering key go outside the condition.** EF Core 11 translates `(object)(visible ? x : null)` but not `visible ? (object)x : null`. `GuardedKey` takes one top-level conversion off the caller's key and puts it back outside, and it is the only place that builds a guarded key. An `object`-typed key over a value type (compiler boxing) was broken before this rule.
- **Caller contexts run before the `DbContext` is created.** The plan resolved the context first. That breaks a context which reads scoped tenant state in its constructor or `OnConfiguring`. The order is now: scope, caller context classes and the required check, `DbContext`, lambda analysis, authorization and filter collection, execution. Caller context classes are not hooks, so a refused lambda still throws before any hook. The whole caller context plan is checked before any class runs. This order helps a context resolved from the scope, or a scoped factory, only: a singleton `IDbContextFactory` (the default of `AddDbContextFactory` and of pooling) is resolved from the root provider and cannot see scoped tenant state.
- **`Query<T>()` and `InsertAsync` for a type not in the model give a "not found" `Problem`,** not an exception, as a missing entity set does in the adapters.
- **The grammar is stricter than the design text in places adapter authors will meet:**
  - `Where` or `Select` over an entity collection whose result is still entities is refused; write `o.Lines.Any(predicate)`.
  - A parameter object is bound once per tree; a generated tree must not reuse one in two lambdas.
  - A captured enumerable must be an array, `string`, or a closed `IEnumerable<>`, `ICollection<>`, `IList<>`, `IReadOnlyCollection<>`, `IReadOnlyList<>`, `ISet<>`, `IReadOnlySet<>`, `List<>` or `HashSet<>`. Walking a type's interfaces needs a trimming annotation (IL2070), so other enumerable types are refused.
  - `decimal` is an accepted declaring type, because the compiler emits its operators as method calls.
- **C# 14 binds `ids.Contains(o.Id)` on an array to `MemoryExtensions.Contains`** through `ReadOnlySpan<T>.op_Implicit`. The grammar accepts exactly that pair for non-entity element types; EF Core 11 translates it.
- **`With(value)` was the stand-in for the generated `For` overloads in part 1.** Part 2 generates the overloads and registers caller context classes (see Part 2).
- **The surface is closed on purpose.** `IApi<TContext>.For` returns `ApiCaller<TContext>`; `ApiCaller<TContext>` and `ApiQuery<T>` are sealed with internal constructors, and a query runs through the internal `IApiCaller` seam, which keeps a library-owned remote implementation possible. Consumers therefore cannot fake `IApi` in their unit tests; they test against a real one over a test database.
- **`AddInProcessApi` registers `IApi<TContext>` only.** It no longer registers `ApiPipeline`, which the in-process API never used; the generated `Add{Context}Api` registered the pipeline for the adapters while it existed, and now registers the in-process API.
  - `ApiPipeline` was removed on 2026-12-04; the typed route is the only one.
- **`TContext` carries `[DynamicallyAccessedMembers]`** on `IApi`, `ApiCaller`, `Api`, `OperationRunner` and `AddInProcessApi`, because `IDbContextFactory<TContext>` requires it (IL2091).
- **The reference hop drops nulls,** so `Select(o => o.Customer)` never yields `null`. The hop of the typed route does this for the in-process API and for the adapters alike; the name-based pipeline, where this was first built, was removed on 2026-12-04.
- **Navigations of a hop are checked when `Select` or `SelectMany` is called,** not when the query runs.
- **`Where` and ordering after `Skip` or `Take` throw `InvalidOperationException`,** because accepting them would change what LINQ means by that order.

## Deferred minors still open

From the reviews of each task; none leaks data, each fails closed or is a test gap.

- Usability refusals: `List<int>.Contains` on a captured list, array length, static fields, overridden virtual properties of an entity.
- A nested double conversion in a key (`(object)(IComparable)x`) keeps the inner one inside the condition, so the query fails to translate.
- `byte[]` ordering keys are refused.
- `Skip` overflow is a checked `OverflowException`.
- The hop's navigation lookup walks base types, unlike `ApiPipeline` did before it was removed on 2026-12-04; untested.
- `Query<Unregistered>().Select(...)` throws `NotSupportedException` instead of giving "not found".
- `Hop_after_ordering_throws` does not cover `Skip`.
- `PriorityOrder` in the tests is an unmapped CLR subclass, not a real EF hierarchy.
- The "TenantId" substring test is brittle, and test types crowd `GuardGrammarTests.cs`.
- In the in-process path, no test failed without the reference hop's null filter; it was proven through `ApiPipeline`. Since that route was removed on 2026-12-04, `ReadFilterTests.Reference_navigation_never_yields_null` covers the filter through the in-process route.

## Open after part 2

- ~~`ApiModel` is registered unkeyed, while `IApi<TContext>` is keyed on the context. With two contexts in one application both resolve the same model. Not part 2's scope: more than one marked context in one application remains unsupported. Since 2026-12-04 the generated registration refuses the second context at startup instead of silently sharing the first one's model. The refusal also applies when the host registered its own `ApiModel` before the generated call.~~ Fixed for 0.2.0 (#83): each context's model is a `ContextModel<TContext>`, and any number of contexts is supported.
- Owned collections and navigations from an owned type to a regular entity in caller lambdas (refused today).
- LMG017 matches passed values by their exact type, as the runtime looks caller context classes up: `With(derived)` or `With<Derived>` for an `ICallerContext<Base>`, and a `Nullable<T>` for `ICallerContext<T>`, would throw at run time, so the warning is right. Pass a derived value through the typed `For(Base)` overload or as `With<Base>(value)`.
- LMG017 is silent for callers in other projects than the marked context, because it only knows the caller context classes of its own compilation. An idea: emit the required classes (and their value types) as metadata on the public `{Context}Api` class, so a consuming project's analyzer can read them.
- ~~Tuple value types that differ only in element names (`(int a, int b)` and `(int x, int y)`) produce two `For` overloads with the same signature (CS0111), and LMG017 compares tuple element names when matching passed values.~~ Fixed for 0.2.0 (#80).
- ~~LMG013 and LMG005 report an error for a legitimate abstract or generic base class that implements `ICallerContext<T>` or a hook interface, although only its concrete subclasses are registered.~~ Fixed for 0.2.0 (#78).
- ~~LMG015 and LMG016 are reported on both the base class and the derived class when the interface is inherited from a base class.~~ Fixed for 0.2.0 (#79).
- LMG014 matches only the exact `IHttpContextAccessor` interface, not a type that derives from it or wraps it.

## Not covered

- Generated `For` overloads, caller context discovery, the optional marker and the analyzers are covered by the Part 2 section below.
- The OData and GraphQL adapters sending their lambdas through the rewriter, and filling their request scope with caller context classes.
- `IConfigureApi` exposure rules (nested-only entities, hidden navigations).
- Update, delete, expand, shaped `Select` projections, deep insert, more than one hop.
- The current-scope variant, cross-project registration, remote transports.
- A captured query typed as scalars on the same context. The first version relies on every operation having its own context, where EF throws "multiple context instances" (tested).
- The SQL cost of filters repeated in `ORDER BY` (each guarded reference appears twice there). Nothing was measured.
- Providers other than SQLite.
- A Native AOT publish. Only analyzer cleanliness was checked.

## Part 2

- The analyzer test harness now runs the generator first and analyzes the resulting compilation, because LMG017 resolves the generated `For` overloads semantically.
- Generated `For` overloads are recognised as extension methods named `For` on `ApiCaller<TContext>` with one parameter; the passed type is the parameter type. `With<T>` contributes its type argument.
- A class is satisfied by `ICallerContext<ClaimsPrincipal>` itself, not by a `ClaimsPrincipal`-derived value (that value only counts as the user through `IApi.For`, and LMG015 reports it).
- LMG017 reports on the whole terminal invocation, once per unsatisfied required class, and stays silent unless the chain reaches `IApi<TContext>.For(ClaimsPrincipal)` in the same expression; a local, field, parameter or method result ends the walk silently.
- Discovery rules (concrete, non-generic, nameable, implements `ICallerContext<T>`, optional marker by name and namespace) moved to `SymbolExtensions` and are shared by the generator and LMG017.
- The analyzer project targets netstandard, so `^1` index syntax is unavailable there.
- LMG016 also treats nullable primitives (`int?`) as primitive.
- LMG017 stays silent when the chain is under a conditional access, and when the `IApi<TContext>` context is not a marked context of the current compilation (its caller context classes cannot be known).
- Analyzer tests now fail when the analyzed source has compiler or generator errors, so a silent result is never a result of code that did not compile.
- LMG018 (Warning) is reported at compilation end, in a compilation without a non-generic class marked `[ApiContext]`, on each public caller context class whose value type is not public: such a project lists its public hook and caller context classes in a generated `LittleMonkeyGeneHooks` assembly attribute for the context's project to register, and that project cannot name the value type. (Before hooks in other projects, LMG018 reported every registrable caller context class in such a compilation, since nothing registered it; a class that is not public, has no public constructor or names a type that is not public now gets LMG034 instead.)
- LMG007 and LMG012 on a caller context class use caller-context wording (same IDs): a database context injected into a caller context class is created before the caller's values are applied. The message text is built in the analyzer and passed as the only message argument.
- LMG016 also covers `object`, `System.Type` and `System.Uri`.
- Generated files start with `#pragma warning disable CS0612, CS0618`, so `[Obsolete]` hooks, caller context classes and value types do not break warnings-as-errors consumers.
- A `ClaimsPrincipal`-derived value type gets no generated `For` overload (it could only throw at run time; LMG015 reports it), but its class stays registered.
