# Operations Follow-ups Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Close the items the operations branch (#22) left open. These are:
- the two auto-include CHANGELOG lines;
- the vault note's departures;
- a pinned GraphQL SDL;
- a diagnostic for colliding typed method names;
- an atomic locate for OData path-bound actions;
- aliases in nested next links;
- a log for the operations without an authorizer that fires once, not once per adapter;
- the clean-ups the final review accepted.

**Architecture:** Small, independent changes across Core, the generator, OData and GraphQL. Each task stands alone.

**Tech Stack:** .NET 11, EF Core 11, Roslyn generators, Microsoft.OData.Core 9, Hot Chocolate 16, xUnit v3, AwesomeAssertions.

**Spec:** the vault note *Operations Design* (approved 2026-12-06) and the final review of pull request #22. Background: *OData Expand Design* (next links), *GraphQL Adapter Design* (SDL and introspection).

## Global Constraints

- Branch `feature/operations-follow-ups` from `main` after #22 is merged.
- 0 warnings, StyleCop, XML docs, no reflection on a request path, a clean trimmed and AOT publish, commit style with the `Co-Authored-By` trailer.
- New analyzer ID: **LMG031**. The plans after this one take LMG032 onwards in the order they run.
- Do not change the behaviour of anything the final review accepted, beyond what a task says.

## Review Focus

1. **Two typed methods that differ only by an optional parameter** (`ArchiveProductsAsync(ct)` against `ArchiveAsync(entities: null, ct)` once it is renamed). LMG031 must catch call ambiguity too, not only identical signatures. Pinned in task 3.
2. **A path-bound action whose middle hop becomes hidden between the walk and the locate.** It must answer `404` and write nothing. Pinned in task 4.
3. **`$expand=Products($filter=Price gt @p)&@p=1` paged twice.** The nested next link keeps `@p` and page 2 applies it. Pinned in task 5.

---

### Task 1: Documentation debts

**Files:** `CHANGELOG.md`, `README.md`, the vault note *Operations Design* (outside the repository: `~/Library/Mobile Documents/iCloud~md~obsidian/Documents/little-monkey-gene-vault/Operations Design.md`)

- [ ] **Step 1: CHANGELOG.** Extend the auto-include heads-up with two clauses:
  - A delete that relied on EF loading auto-included dependents (`DeleteBehavior.ClientCascade`, or severing loaded dependents) can now fail with `409`, because the located target no longer loads them.
  - `IBeforeUpdate`/`IBeforeDelete` and the other write hooks receive the located target without its auto-included navigations.
- [ ] **Step 2: README.** Note that a generated in-process method works on `IReadOnlyList<T>`/`T[]` results, that Core also accepts `IList`/`ICollection`/`HashSet` from hand-built registrations, and that a `HashSet` result has no order.
- [ ] **Step 3: Vault note.**
  - Under a dated section "Changes during the build (2026-12-07)", record the two departures:
    - save failures inside an action leave the body as exceptions and become `409`/`412` after the strategy;
    - the typed in-process methods are named per operation and binding instead of `InvokeAsync<TOperation>`.
  - Record the rulings the pull request lists under "Calls made".
  - Set `status: built` once #22 is merged.
- [ ] **Step 4: Commit** (repository only): `docs: auto-include consequences for deletes and write hooks; result shapes`.

### Task 2: GraphQL SDL as a pinned contract

**Files:** `tests/LittleMonkeyGene.GraphQL.Tests/Http/SchemaDocumentTests.cs`, `README.md`

- [ ] **Step 1: Write the tests** (`GraphQLTestHost` in the `Production` environment):
  - `Sdl_is_served_outside_development`: `GET /graphql?sdl` is `200`, `text/plain` or HC's content type, and contains `type Query` and `discontinueProduct`.
  - `Introspection_is_off_outside_development`: `{ __schema { queryType { name } } }` is refused with HC's introspection error.
- [ ] **Step 2: Run.** Expected: pass. These pin existing behaviour; if one fails, fix the adapter and say so in the commit.
- [ ] **Step 3:** README: a "Schema" line saying clients fetch the SDL at `GET {path}?sdl`.
- [ ] **Step 4: Commit:** `graphql: pin the SDL endpoint outside development`.

### Task 3: LMG031, typed in-process methods that collide

**Files:** `src/LittleMonkeyGene.Generators/Analyzers/OperationAnalyzer.cs`, `DiagnosticDescriptors.cs`, `AnalyzerReleases.Unshipped.md`, `OperationEmitter.cs`; test `tests/LittleMonkeyGene.Generators.Tests/AnalyzerTests.cs`

**Interfaces:**
- **LMG031, Error.** Field `TypedMethodsCollide`, title `"Two operations get the same typed in-process method"`, message `"'{0}' and '{1}' both get the in-process method '{2}'; rename one with [OperationName]"`.
- It is computed from the same naming function the emitter uses (`OperationEmitter.MethodName`; make it shared). Two methods collide when their names are equal and either:
  - their parameter lists are identical after the optional parameters are removed, or
  - one list is a prefix of the other, where the remainder is only optional parameters.
- The emitter leaves out both colliding methods, so the generated code still compiles and the diagnostic is the only error.

- [ ] **Step 1: Write the failing tests:**
  - `LMG031_same_name_and_binding_shape`: an unbound `ArchiveProduct` and an `Archive` bound to `Product` with the same args record.
  - `LMG031_optional_parameter_ambiguity` (Review Focus 1).
  - `LMG031_not_reported_for_distinct_shapes`.
- [ ] **Step 2: Run** the analyzer tests. Expected: fail.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run.** Expected: pass.
- [ ] **Step 5: Commit:** `generators: LMG031 reports typed in-process methods that would collide`.

### Task 4: OData path-bound entity actions locate through the walked path

**Files:** `src/LittleMonkeyGene.Core/Operations/Running/OperationCall.cs`, `FunctionRunner.cs` (`FindTargetAsync`), `ActionRunner.cs`, `src/LittleMonkeyGene.OData/Http/OperationHandler.cs`; tests in `tests/LittleMonkeyGene.Core.Tests/Operations/ActionTests.cs` and `tests/LittleMonkeyGene.OData.Tests/Http/OperationPathTests.cs`

**Interfaces:**
- `OperationCall` gains `object? Target`: an `ApiQuery<TEntity>` addressing the single entity, for entity-bound calls on a path.
- When `Target` is set, Core locates the entity from that query rebuilt in the unit (`AtPlace(Update)` for actions, `Read` for functions; tracked for actions) with the key predicate. Every hop's filters therefore apply with the operation's place, in one query.
- `Key` and `Target` are mutually exclusive: `Validate` throws `ArgumentException("An entity-bound call addresses its entity through Key or Target, not both.")`.
- OData passes the walked query as `Target` and stops doing its separate under-parent `AnyAsync`. The anchor check for hidden middle hops stays, because the read's `404` message comes from it.

- [ ] **Step 1: Write the failing tests:**
  - Core, `Target_locates_through_every_hop_with_update_filters`: an `Update`-only filter on the parent hides the path → `NotFound`, nothing written.
  - OData, `Path_bound_action_is_one_locate`: count the SQL commands (`SalesHost` records them). The action issues the anchor check plus one locate, not two.
  - OData, `Middle_hop_hidden_after_the_walk_is_404` (Review Focus 2): a test hook hides the parent on the `Update` locate only.
- [ ] **Step 2: Run.** Expected: fail.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** the Core and OData suites. Expected: pass.
- [ ] **Step 5: Commit:** `odata: path-bound actions locate their target through the walked path in one query`.

### Task 5: Aliases in nested next links

**Files:** `src/LittleMonkeyGene.OData/Http/ExpandLinks.cs` (or wherever nested next links are written), `ODataWindow.cs`; test `tests/LittleMonkeyGene.OData.Tests/Query/ExpandPagingTests.cs`

- [ ] **Step 1: Write the failing test** `Nested_next_link_keeps_parameter_aliases` (Review Focus 3): with `ExpandPageSize = 1`, follow the nested next link of `$expand=Products($filter=Price gt @p)&@p=1`, and assert page 2 applies the filter. Add a case for a plain read with an aliased `$filter` too.
- [ ] **Step 2: Run.** Expected: fail.
- [ ] **Step 3: Implement.** Nested links copy the request's `@`-parameters, keeping the last value of a repeated alias, as `ODataWindow.NextLink` does.
- [ ] **Step 4: Run.** Expected: pass.
- [ ] **Step 5: Commit:** `odata: nested next links keep parameter aliases`.

### Task 6: The warning about operations without an authorizer fires once

**Files:** `src/LittleMonkeyGene.Core/Validation/ApiModelValidator.cs`; test `tests/LittleMonkeyGene.Core.Tests/Operations/SampleOperationTests.cs`

- [ ] **Step 1: Write the failing test** `Operation_without_authorizer_is_logged_once_with_both_adapters`: call `Validate(model, efModel, logger)` twice on the same `ApiModel` and expect event 3 once per operation.
- [ ] **Step 2: Implement.** `ApiModel` keeps an internal "warned" flag, set atomically (`Interlocked.Exchange`) the first time the operations are logged.
- [ ] **Step 3: Run.** Expected: pass.
- [ ] **Step 4: Commit:** `core: the operations-without-authorizer warning is logged once per model`.

### Task 7: Clean-ups the final review accepted

**Files:**
- `src/LittleMonkeyGene.OData/Http/OperationHandler.cs`: one `NoContentAsync` helper for the three `204` blocks.
- `src/LittleMonkeyGene.GraphQL/Execution/OperationResolver.cs`: one helper for the `EnterRootField` + `ResolveAsync` wrapper.
- `src/LittleMonkeyGene.GraphQL/Execution/OperationInputs.cs`: map only the table's `required` refusal to `INVALID_ARGUMENT`. Catch a dedicated Core exception `OperationArgumentException : ArgumentException`, thrown by `CreateArgs`/`CreateRecord`. Any other exception is `INTERNAL`.
- `src/LittleMonkeyGene.GraphQL/Schema/GraphQLTypeFactory.cs` and `OperationTypeFactory`: one key-argument helper.
- `src/LittleMonkeyGene.Core/Operations/Running/FunctionRunner.cs`: log at Debug (event 5, `"An exception after a failed read in function {Operation} was replaced by the read's problem."`) when an exception is swallowed because a read failed.
- `tests/LittleMonkeyGene.GraphQL.Tests/Parity/OperationParityTests.cs`: compare `CategoryStats.AveragePrice` within `1e-9`.

- [ ] **Step 1: Write the failing tests** for the two behaviour changes:
  - GraphQL, `Factory_bug_is_INTERNAL_not_INVALID_ARGUMENT`: a hand-built table whose factory throws `ArgumentNullException`.
  - Core, `Swallowed_exception_is_logged_at_debug`.
- [ ] **Step 2: Implement** all the items. Refactors keep the behaviour unchanged, guarded by the existing suites.
- [ ] **Step 3: Run** `dotnet test`, `build/test-providers.sh all` and `build/check-publish-warnings.sh`. Update the CI minimum (total − 10) and the totals sentence in the findings.
- [ ] **Step 4: Commit:** `operations: clean-ups from the final review`.
