# In-process API, part 1 findings: the core

Date: 2026-12-03. Stack: .NET SDK 11.0.100, EF Core 11.0.0 (SQLite provider in tests), xUnit v3 4.0.3, AwesomeAssertions 9.6.0. Design: "In-Process API Design" in the vault. Plan: `docs/superpowers/plans/2026-12-03-in-process-api-core.md`.

Everything below was observed on branch `feature/in-process-api`. The suite is 278 tests in three projects (Core 209, Generators 63, EndToEnd 6), all passing, and the solution builds with 0 warnings under `TreatWarningsAsErrors`.

## What part 1 proves

- **Caller lambdas can be guarded without reflection.** A rewriter in the core checks each predicate and ordering lambda against a positive grammar and a provenance rule, then rebuilds it with the filters of every entity it reaches placed inside it. Trees are rebuilt with `Update`, `Condition`, `Call` with a `MethodInfo` taken from a C# expression template, and `Expression.Lambda<TDelegate>`. A search of `src/LittleMonkeyGene.Core` for `MakeGeneric`, `Activator.`, `.Compile(`, `GetMethod(`, `GetProperty(`, `GetCustomAttribute`, `GetTypes(` and untyped `Expression.Lambda(` finds nothing.
- **EF Core 11 translates the guarded shapes.** A collection navigation becomes `nav.Where(filter)` inside the lambda. A reference gets a guard on the enclosing condition. An ordering gets a visibility rank and a key with a default for hidden rows. Each guarded query is one SQL command (tested).
- **Read authorization covers every entity type a lambda reaches.** One denial rejects the operation as a `Problem`; the query is never built.
- **It fails closed.** Unknown node types, extension nodes, `Invoke`, casts between entity types, `EF.Property` returning an entity, entity-valued conditionals, captured sets of entities and unregistered navigations all throw `NotSupportedException` naming the expression. Each refusal is tested with its reason.
- **The typed API runs the existing pipeline.** `IApi<TContext>.For(user).With(value).Query<T>()` with `Where`, ordering, `Skip`, `Take`, one hop (`Select`, `SelectMany`) and four terminal calls; and `InsertAsync`. Authorizers, filters and the insert hooks are the existing binding code.
- **Every terminal call is one operation in a new scope.** The scope comes from the root provider, so a surrounding scope's state is not inherited (tested). Parallel operations for different tenants do not see each other's data (tested with 40 operations at once).
- **A forgotten required value fails loudly.** An operation without a required caller context class throws `InvalidOperationException` before any hook. A `With` value without a class throws too.
- **Results are untracked,** and a context from `IDbContextFactory` is used and disposed when one is registered.
- **Paging is stable.** The entity key ends every ordering that picks rows (`Skip`, `Take`, `FirstOrDefaultAsync`), so pages do not depend on the database.
- **An insert carries one item only.** An item whose navigation holds a related, non-owned entity is rejected as "invalid" before authorization, through the in-process API and through `ApiPipeline.InsertAsync` alike. Nothing is written and the item is not tracked.

## Places where the design had to bend

- **The reference guard is null-tolerant.** The plan placed `r != null && filter(r)` on the enclosing condition. That changed results for rows whose reference is genuinely missing: `o.Customer.Name != "Bob"` dropped an order without a customer only because `Customer` has a filter. The guard became `r == null || filter(r)`. A missing reference keeps EF's semantics; a hidden one makes the condition false, and true under negation. No value of a hidden row can influence the result. Hidden and missing can be told apart, which the foreign key already reveals. A reference without filters gets no guard.
- **Hidden rows sort last; missing ones keep the provider's NULL position.** The ordering is a rank (`visible ? 0 : 1`), then the caller's key with a default for hidden rows. On SQLite a missing reference sorts first when ascending. This differs between providers.
- **A collection reached through a reference is not guarded inside its filter.** The design's rule 4 wrote `o.Customer.Orders.Where(x => customerFilter(o.Customer) && orderFilter(x))`. As built, the collection gets its own filter at the node and the reference's guard goes on the enclosing condition, like any reference.
- **Conversions in an ordering key go outside the condition.** EF Core 11 translates `(object)(visible ? x : null)` but not `visible ? (object)x : null`. `GuardedKey` takes one top-level conversion off the caller's key and puts it back outside, and it is the only place that builds a guarded key. An `object`-typed key over a value type (compiler boxing) was broken before this rule.
- **Caller contexts run before the `DbContext` is created.** The plan resolved the context first. That breaks a context which reads scoped tenant state in its constructor or `OnConfiguring`. The order is now: scope, caller context classes and the required check, `DbContext`, lambda analysis, authorization and filter collection, execution. Caller context classes are not hooks, so a refused lambda still throws before any hook. The whole caller context plan is checked before any class runs.
- **`Query<T>()` and `InsertAsync` for a type not in the model give a "not found" `Problem`,** not an exception, as a missing entity set does in the adapters.
- **The grammar is stricter than the design text in places adapter authors will meet:**
  - `Where` or `Select` over an entity collection whose result is still entities is refused; write `o.Lines.Any(predicate)`.
  - A parameter object is bound once per tree; a generated tree must not reuse one in two lambdas.
  - A captured enumerable must be an array, `string`, or a closed `IEnumerable<>`, `ICollection<>`, `IList<>`, `IReadOnlyCollection<>`, `IReadOnlyList<>`, `ISet<>`, `IReadOnlySet<>`, `List<>` or `HashSet<>`. Walking a type's interfaces needs a trimming annotation (IL2070), so other enumerable types are refused.
  - `decimal` is an accepted declaring type, because the compiler emits its operators as method calls.
- **C# 14 binds `ids.Contains(o.Id)` on an array to `MemoryExtensions.Contains`** through `ReadOnlySpan<T>.op_Implicit`. The grammar accepts exactly that pair for non-entity element types; EF Core 11 translates it.
- **`With(value)` stands in for the generated `For` overloads.** Caller context classes are registered by hand with `ApiModelBuilder.CallerContext<TValue, TClass>()`.
- **`TContext` carries `[DynamicallyAccessedMembers]`** on `IApi`, `ApiCaller`, `Api`, `OperationRunner` and `AddInProcessApi`, because `IDbContextFactory<TContext>` requires it (IL2091).
- **The reference hop of the pipeline drops nulls,** so `Select(o => o.Customer)` never yields `null`, for the adapters as well.
- **Navigations of a hop are checked when `Select` or `SelectMany` is called,** not when the query runs.
- **`Where` and ordering after `Skip` or `Take` throw `InvalidOperationException`,** because accepting them would change what LINQ means by that order.

## Deferred minors still open

From the reviews of each task; none leaks data, each fails closed or is a test gap.

- Usability refusals: `List<int>.Contains` on a captured list, array length, static fields, overridden virtual properties of an entity.
- An entity-bodied ordering key is refused only after preparation, not during analysis.
- A nested double conversion in a key (`(object)(IComparable)x`) keeps the inner one inside the condition, so the query fails to translate.
- `byte[]` ordering keys are refused.
- `Skip` overflow is a checked `OverflowException`.
- The hop's navigation lookup walks base types, unlike `ApiPipeline`; untested.
- `Query<Unregistered>().Select(...)` throws `NotSupportedException` instead of giving "not found".
- `Hop_after_ordering_throws` does not cover `Skip`.
- `PriorityOrder` in the tests is an unmapped CLR subclass, not a real EF hierarchy.
- The "TenantId" substring test is brittle, and test types crowd `GuardGrammarTests.cs`.
- In the in-process path, no test fails without the reference hop's null filter; it is proven through `ApiPipeline`.

## Not covered

- Generated `For` overloads, discovery of caller context classes, the optional marker attribute and all analyzers (part 2).
- The OData and GraphQL adapters sending their lambdas through the rewriter, and filling their request scope with caller context classes.
- `IConfigureApi` exposure rules (nested-only entities, hidden navigations).
- Update, delete, expand, shaped `Select` projections, deep insert, more than one hop.
- The current-scope variant, cross-project registration, remote transports.
- A captured query typed as scalars on the same context. The first version relies on every operation having its own context, where EF throws "multiple context instances" (tested).
- The SQL cost of filters repeated in `ORDER BY` (each guarded reference appears twice there). Nothing was measured.
- Providers other than SQLite.
- A Native AOT publish. Only analyzer cleanliness was checked.
