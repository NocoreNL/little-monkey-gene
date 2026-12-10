# IQuerySource<T> Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** An entity may declare one `IQuerySource<T>` that supplies the starting query of its top-level reads, such as a view, raw SQL or another set. The core still applies every filter on top, and still authorizes.

**Architecture:**
- `EntityBinding<T>` gains one optional source slot.
- `QuerySource<T>.Root.BuildAsync` starts from the source's query instead of `binding.Query(db)`, when one is registered and the place is a top-level read. It then applies `AsNoTracking`, `IgnoreAutoIncludes` and the root filters, exactly as for the set.
- Everything that is not a top-level read keeps starting from the set. That covers write targets, re-reads of results, navigations, and operation collections for actions.
- The generator discovers `IQuerySource<T>` like any other hook kind, and a new analyzer refuses more than one source per entity.

**Tech Stack:** .NET 11, EF Core 11, Roslyn generators.

**Spec:** the vault note *Hook Pipeline Design*:
- the `IQuerySource<T>` sketch (`IQueryable<T> Source(ReadContext context)`);
- "For reads there is no wrapper … `IQuerySource<T>` supplies the starting query … the core applies the filters on top of it **(decided)**. At most one source per entity";
- "`IQuerySource<T>` applies to top-level reads only **(decided)**. Entities reached through a navigation come from EF's own navigation, and write targets are located through the set. A source must therefore never be used to restrict rows; that is what filters are for";
- the analyzer table row "More than one `IQuerySource<T>` for an entity | Error".

## Global Constraints

- Branch `feature/query-source` from `main` after the hooks-in-other-projects plan.
- Interface: `public interface IQuerySource<T> where T : class { IQueryable<T> Source(ReadContext context); }`. Synchronous, as designed. The `ReadContext` carries `Operation = Read`, `Path = []` and the scope's `Invocation`.
- **Where the source applies**, each a top-level read:
  - `QuerySource<T>.Root` with `PlaceOperation == Read`, which covers OData and GraphQL lists, lookups, counts, composable reads, and in-process `Query<T>()`;
  - `ctx.Query.Set<T>()`/`SetAsync<T>()` inside a function;
  - a function's collection binding when no `Collection` is given.
- **Where it does not apply:**
  - `TargetLocator` (writes and action targets);
  - `EntityReread` (results are re-read from the set by key);
  - `Root` with `PlaceOperation != Read` (action collections);
  - `Hop` (navigations).
- The source's query is refused when it contains `Include`, `ThenInclude` or `IgnoreQueryFilters`. This reuses `RefusedCallFinder` from the composable-function path, with the message `"The query source {Hook} of {T} uses {Call}; related entities are read through $expand or a projection, and the host's query filters apply to every read."`.
- **New analyzer ID: LMG036**, Error, `MoreThanOneQuerySource`: `"'{0}' has more than one IQuerySource: {1}; an entity has at most one source"`. A source on a base type, interface or derived type is not supported and is reported by LMG009's derived-type rule or LMG001, never applied silently.
- 0 warnings, StyleCop, XML docs, no reflection on a request path, a clean trimmed and AOT publish, commit style with the trailer.

## Review Focus

1. **A source returning a query over a different `DbContext` instance** (one the hook created itself). EF throws on mixing contexts. That must surface as `INTERNAL`/`500` with a log naming the source, not as a hang. Pinned in task 1.
2. **A source that restricts rows (a `Where`), and a filter that relaxes when `Invocation` is set.** The relaxed filter must not relax a function's result: result filters run without `Invocation` and still start from the source. Pinned in task 1.
3. **`PATCH` of a row the source excludes but the set contains.** It is located through the set and succeeds if the filters allow it, as designed ("a source must never be used to restrict rows"). Pinned by a test that documents it, in task 1.
4. **`$count` and the list over a source.** Both count and list the same rows. Pinned in task 3.

---

### Task 1: Core

**Interfaces:**
- `EntityBinding<T>.Source`: an internal `Func<IServiceProvider, IQuerySource<T>>?`, with the hook type kept for messages.
- `EntityBuilder<T>.Source<THook>() where THook : class, IQuerySource<T>`. A second call throws `InvalidOperationException("{T} already has the query source {First}; an entity has at most one.")`.
- `EntityBinding<T>.StartQuery(OperationScope scope, bool topLevelRead)` returns `IQueryable<T>`:
  - with a source and a top-level read, it uses the source's query with the refusal check, `AsNoTracking` and `IgnoreAutoIncludes`;
  - otherwise it uses `binding.Query(db)`.

  `Root.BuildAsync`, `ApiQuerySource` and the function collection binding call it.

- [ ] **Step 1: Write the failing tests** (Shop fixture, a source over a raw SQL view or `FromSql` on SQLite, plus a source returning `db.Set<Product>().Where(p => p.Price > 0)`):
  - `Source_starts_top_level_reads_and_filters_apply_on_top`
  - `Source_is_not_used_for_writes_or_rereads` (Review Focus 3)
  - `Source_is_not_used_through_navigations`
  - `Source_with_include_is_refused`
  - `Second_source_registration_throws`
  - `Source_on_foreign_context_fails_loudly` (Review Focus 1)
  - `Relaxed_filter_does_not_relax_function_results_over_a_source` (Review Focus 2)
- [ ] **Step 2: Run, implement, run.**
- [ ] **Step 3: Commit:** `core: IQuerySource<T> starts an entity's top-level reads`.

### Task 2: Generator and LMG036

- `HookKind.QuerySource` (`KnownNames`: `"IQuerySource"`). The emitter emits `.Source<THook>()` for a direct registration only.
- LMG036 is reported at compilation end, when two or more classes implement `IQuerySource<T>` for the same entity.

- [ ] **Step 1: Write the failing tests:**
  - generator: `Source_is_registered`
  - analyzers: `LMG036_two_sources`, `LMG001_source_for_a_non_entity`
- [ ] **Step 2: Run, implement, run.** Add the row to `AnalyzerReleases.Unshipped.md`.
- [ ] **Step 3: Commit:** `generators: register IQuerySource<T>; LMG036 refuses a second source`.

### Task 3: Adapters, sample, docs

- [ ] **Step 1: Write the tests.** No adapter code should be needed; if a test fails, fix Core.
  - OData, `List_count_and_expand_start_from_the_source` (Review Focus 4)
  - GraphQL, `List_and_lookup_start_from_the_source`
  - In-process, `Query_starts_from_the_source`
- [ ] **Step 2: Sample.** `Suppliers` gets a source, `SupplierSource`, that reads from a SQL view `SupplierList` selecting every column of the `Suppliers` table. This shows the mechanism without restricting rows, as the design requires: restrictions stay in filters, so `RetiredHiddenFilter` and the tenant filter are unchanged. Create the view in the sample's database set-up, next to `EnsureCreated`, using `CREATE VIEW` in each provider's syntax. Map it with `FromSql` in the source.
- [ ] **Step 3: Docs.** README "Starting queries"; CHANGELOG entry; LMG036.
- [ ] **Step 4: Run** the full suite, the providers and the publish checks. Update the totals.
- [ ] **Step 5: Vault.** Update the *Hook Pipeline Design* status row (outside the repository).
- [ ] **Step 6: Commit:** `samples: a query source over a view; docs`.
