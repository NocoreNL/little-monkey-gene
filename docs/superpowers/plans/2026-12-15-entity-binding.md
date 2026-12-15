# Typed Entity Binding and One Write Path Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** `EntityBinding` stops being an object-typed catch-all. Filters are applied through a typed `FilteredAsync`. The writes and the re-read leave the binding, so Model no longer depends on Pipeline. `ApiCaller` and `UnitCaller` share one write implementation, and `UnitCaller` no longer implements operation members by throwing.

**Architecture:**
- Callers that know `T` get `EntityBinding<T>` from `ApiModel.FindEntity<T>()` and filter a typed query in one call.
- The base class keeps a single combined-filter method, for `GuardSession`, which only has a `Type`.
- Pipeline gains `EntityWrites`, the four writes written once. It runs over an `IWriteHost`: `ApiCaller` and `UnitCaller` each implement that host, and differ only in how a write is run (its own operation, or the action's unit).
- The re-read is started from `FunctionRunner` through the binding's visitor.
- `IApiCaller` splits:
  - `InvokeAsync` and `Compose` move to `IOperationCaller : IApiCaller`, which only `ApiCaller` implements;
  - the adapters hold `IOperationCaller`.

**Tech Stack:** .NET 11, C#, EF Core, xUnit v3 on Microsoft.Testing.Platform, AwesomeAssertions.

**Spec:** GitHub issue #37 (`gh issue view 37 -R NocoreNL/little-monkey-gene`). The issue's line numbers predate #34/#35, so locate each member by name.

## Global Constraints

- Behaviour does not change. Every existing test passes unchanged, except the edits each task names.
- Two tests become obsolete. They exercised `item is not T` branches that typed calls cannot reach:
  - `InsertPipelineTests.Wrong_item_type_is_invalid`;
  - `ReplacePipelineTests.Replace_with_an_item_of_another_type_is_invalid`.
- The two callers keep their deliberate differences:

  | | `ApiCaller` | `UnitCaller` |
  |---|---|---|
  | Each write runs as | its own operation (`OperationRunner.RunAsync`) | on the action's `scope` and unit |
  | Nested-only sets | refused, NotFound "There is no entity set of {T}" | written |
  | Writes inside a function | — | `InvalidOperationException("Writes through the API are not available inside this operation.")` |
  | Logger | the runner's | none |
  | Runner-level failure | `new WriteResult(result.Problem, null)` | — |
- Trimming/AOT:
  - no `MakeGenericType`/`MakeGenericMethod`;
  - every generic method or visitor that closes an entity `T` carries `[DynamicallyAccessedMembers(Trimming.EntityMembers)]`;
  - `dotnet build` has 0 warnings (warnings are errors, StyleCop, complete XML docs on internal members too).
- Core folder architecture test (`tests/LittleMonkeyGene.Core.Tests/Architecture/CoreFolderDependencyTests.cs`) pins each known upward edge's exact causes.
  - When a task removes a cause, delete it from the list in that task.
  - When an edge has no causes left, delete the edge.
  - A new upward cause is a defect. `EntityWrites`/`IWriteHost` live in Pipeline, which sits below Operations and InProcess, so they add none.
- Tests use AwesomeAssertions. Commits end with `Part of #37` (the last task: `Fixes #37`), then a blank line, then `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
- CI: `.github/workflows/ci.yml` `--minimum-expected-tests` = total − 10, with the comment updated. The last task sets it.
- CI runs the tests with `--coverage`. Before the last commit, run `dotnet build -c Release` and then `dotnet test -c Release --no-build --coverage --coverage-output-format xml --results-directory /tmp/cov37`.

## Review Focus

1. **The nested-only rule per caller.** A nested-only set is refused through `ApiCaller` and written through `ctx.Api` in an action. Task 2 pins both.
2. **Replace and delete through `ctx.Api` in an action.** No test covers them today. Task 2 adds them, before the refactor, so they pin the old behaviour.
3. **A write through `ctx.Api` inside a function** throws `InvalidOperationException` with the exact message. Task 2 pins it.
4. **A navigation hop filters its targets with the path.** `QuerySource<T>.Hop` passes a non-empty path and `PlaceOperation`. Task 1 keeps the existing hop tests green; no new test.
5. **A re-read of a selected result after #34** (one read, projected). The existing `FunctionTests`/`ActionTests` and the OData/GraphQL SQL-count tests pin it, and Task 3 must keep them green.

---

### Task 1: Typed filters, typed query, `FindEntity<T>`

**Files:**
- Modify: `src/LittleMonkeyGene.Core/Model/EntityBinding.cs`, `EntityBinding{T}.cs`, `ApiModel.cs`.
- Modify (call sites):
  - `Guards/GuardSession.cs` (`PrepareAsync`);
  - `InProcess/QuerySource.cs` (`Root`, `Invoked`, `Hop<TParent>`);
  - `Operations/Running/ApiQuerySource.cs` (`Set<T>`, `SetAsync<T>`; delete the private `Find<T>`);
  - `Operations/Running/FunctionRunner.cs` (`BoundTarget.Visit<T>`);
  - `Pipeline/EntityReread{T}.cs`;
  - `Pipeline/TargetLocator{T}.cs`.
- Modify: `tests/LittleMonkeyGene.Core.Tests/Operations/InvocationContextTests.cs` (`Run` uses `FilteredAsync`).
- Test: `tests/LittleMonkeyGene.Core.Tests/ApiModelRegistrationTests.cs`.

**Interfaces:**
- Produces on `ApiModel`: `internal EntityBinding<T>? FindEntity<[DAM] T>() where T : class`. It returns `FindEntity(typeof(T)) as EntityBinding<T>`.
- Produces on `EntityBinding<T>`:
  - `internal ValueTask<IQueryable<T>> FilteredAsync(IQueryable<T> source, IReadOnlyList<NavigationHop> path, Operation operation, OperationScope scope, CancellationToken cancellationToken)`. It collects the async and sync filters and applies each as `Where`.
  - `internal IQueryable<T> Filtered(IQueryable<T> source, IReadOnlyList<NavigationHop> path, Operation operation, OperationScope scope)`. It applies the synchronous filters only, as `ApiQuerySource.Set<T>` does today.
  - `internal IQueryable<T> Query(DbContext dbContext)`, typed. It moves off the base class.
- Produces on the base `EntityBinding`: `internal abstract ValueTask<LambdaExpression?> CombinedFilterAsync(IReadOnlyList<NavigationHop> path, Operation operation, OperationScope scope, CancellationToken cancellationToken)`. This is collect + combine, the same result `CombineFilters(await CollectFiltersAsync(…))` gives today.
- Removed: `CollectFiltersAsync`, `ApplyFilters` and `CombineFilters` (base and override), and the base `Query`. `CollectSyncFilters` becomes private.
- `EntityReread<T>` filters the base query once (`FilteredAsync(binding.Query(db), …)`), then adds each chunk's key predicate to that filtered query.

- [ ] **Step 1: Write the failing tests** in `ApiModelRegistrationTests`:
  - `FindEntity_of_T_returns_the_typed_binding`: `model.FindEntity<Product>()` is `BeSameAs(model.FindEntity(typeof(Product)))` and is `EntityBinding<Product>`.
  - `FindEntity_of_T_of_an_unregistered_type_is_null`: use a type that the test model does not register.
- [ ] **Step 2: Run** `dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*ApiModelRegistrationTests"`. Expected: build error.
- [ ] **Step 3: Implement** the interfaces, and move every call site from the Files list onto them.
  - Afterwards `grep -rn "CollectFiltersAsync\|ApplyFilters\|CombineFilters\|as EntityBinding<" src` has no match. The one exception is inside `ApiModel.FindEntity<T>`.
  - In the architecture test, remove the causes that disappear, if any.
- [ ] **Step 4: Run** the full `dotnet build` (0 warnings) and `dotnet test`. Expected: all pass. The filter tests pin behaviour that is kept: `QuerySourceTests`, `FilterTests`/`GuardSession` tests, `TargetLocatorTests`, `FunctionTests`, `InvocationContextTests`.
- [ ] **Step 5: Commit** `core: entity filters are applied to a typed query, found through FindEntity<T>` (Part of #37).

### Task 2: The four writes are written once, in Pipeline, and leave the binding

**Files:**
- Create: `src/LittleMonkeyGene.Core/Pipeline/IWriteHost.cs`, `Pipeline/EntityWrites.cs`.
- Modify: `InProcess/ApiCaller.cs` and `Operations/Running/UnitCaller.cs`. Their four writes delegate to `EntityWrites`, and each implements `IWriteHost` explicitly. The private `WriteAsync` helpers go.
- Modify: `Model/EntityBinding.cs` and `EntityBinding{T}.cs`. Remove `InsertAsync`, `UpdateAsync`, `ReplaceAsync` and `DeleteAsync`.
- Modify: `tests/LittleMonkeyGene.Core.Tests/Architecture/CoreFolderDependencyTests.cs`. These `Model → Pipeline` causes go: `EntityBinding -> WriteResult`, ``EntityBinding`1 -> InsertOperation`1``, `` …UpdateOperation`1``, `` …ReplaceOperation`1``, `` …DeleteOperation`1``, ``EntityBinding`1 -> WriteResult``, ``EntityBinding`1 -> WriteRunner``.
- Create: `tests/LittleMonkeyGene.Core.Tests/TestWrites.cs`. This is a test helper that starts a write on a binding without its type, through `IEntityBindingVisitor`.
- Modify (tests that called the binding's writes): `BaseHookTests`, `ConcurrencyTests`, `InsertPipelineTests`, `UpdatePipelineTests`, `ReplacePipelineTests`, `DeletePipelineTests`, `InProcessInsertTests`, `Operations/UnitWriteTests`, `Operations/InvocationContextTests`.
  - Replace each `binding.XAsync(args…, scope, logger, ct)` with `TestWrites.XAsync(binding, args…, scope, logger, ct)`.
  - Delete the two obsolete tests from Global Constraints. Name them in the commit body.
- Test: `tests/LittleMonkeyGene.Core.Tests/Operations/ActionApiWriteTests.cs` (new).

**Interfaces:**
- `internal interface IWriteHost`, in Pipeline:
  - `ApiModel Model { get; }`
  - `Task<WriteResult> RunWriteAsync<[DAM] T>(Func<EntityBinding<T>, OperationScope, ILogger?, CancellationToken, Task<WriteResult>> write, CancellationToken cancellationToken) where T : class;`
  - The host resolves the binding (`Model.FindEntity<T>()`) and applies its own nested-only rule, guard, scope, logger and failure mapping, as in the Global Constraints table.
- `internal sealed class EntityWrites(IWriteHost host)`, in Pipeline. Each method has the signature `ApiCaller`'s public write has today, minus the optional defaults:
  - `Task<ApiResult<T>> InsertAsync<[DAM] T>(T item, CancellationToken cancellationToken) where T : class`
  - `Task<ApiResult<Versioned<T>>> UpdateAsync<[DAM] T>(object key, Action<Changes<T>> changes, ConcurrencyToken? expected, CancellationToken cancellationToken) where T : class`
  - `Task<ApiResult<Versioned<T>>> ReplaceAsync<[DAM] T>(T item, ConcurrencyToken? expected, CancellationToken cancellationToken) where T : class`
  - `Task<ApiResult> DeleteAsync<[DAM] T>(object key, ConcurrencyToken? expected, CancellationToken cancellationToken) where T : class`
- Each method:
  1. does the argument checks and `host.Model.RequireOwnType(...)` that both callers do today;
  2. builds `Changes<T>`;
  3. calls `host.RunWriteAsync<T>` with a lambda that runs `WriteRunner.RunAsync(new XOperation<T>(binding, …), scope, logger, ct)`;
  4. maps the result with `WriteResult.ToItem`, `ToVersioned` or `ToDeleted`.
- `TestWrites` (tests) has static `InsertAsync`, `UpdateAsync`, `ReplaceAsync` and `DeleteAsync`. Each takes `(EntityBinding binding, object item-or-key, …, OperationScope scope, ILogger? logger, CancellationToken ct)` and returns `Task<WriteResult>`, with the parameters the removed binding methods had. Each casts the item to `T` inside its visitor.

- [ ] **Step 1: Write the tests** in `ActionApiWriteTests`. They pin behaviour that is kept, so they pass before and after. Build actions as `ActionTests` does.
  - `Replace_through_the_action_api_is_saved_with_the_action`
  - `Delete_through_the_action_api_is_saved_with_the_action`
  - `Action_api_writes_a_nested_only_set`. Use a nested-only set from the existing test model (see `ConfiguredApiTests`, the `NestedOnly` cases). Also assert that the same insert through `ApiCaller` is NotFound "There is no entity set of {T}".
  - `Write_through_the_api_inside_a_function_throws`. Expect `InvalidOperationException` with the exact message from Global Constraints.
- [ ] **Step 2: Run** `dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*ActionApiWriteTests"`. Expected: PASS.
- [ ] **Step 3: Implement** the interfaces, move the tests onto `TestWrites`, and update the architecture list.
  - Afterwards these have no match:
    - `grep -rn "InsertAsync\|UpdateAsync\|ReplaceAsync\|DeleteAsync" src/LittleMonkeyGene.Core/Model`;
    - `grep -n "new \(Insert\|Update\|Replace\|Delete\)Operation<" src`, outside `Pipeline/EntityWrites.cs`.
- [ ] **Step 4: Run** the full `dotnet build` and `dotnet test`. Expected: 0 warnings and 0 failed. These pin behaviour that is kept:
  - `InProcessUpdateDeleteTests` and `InProcessInsertTests`;
  - `ActionTests` and `ActionRetryTests`;
  - `UnitWriteTests`;
  - `HiddenPropertyWriteTests`;
  - `Sets/EntitySetFacadeTests`;
  - the OData and GraphQL write tests.
- [ ] **Step 5: Commit** `core: the four writes are written once, in Pipeline, and the entity binding no longer starts them` (Part of #37).

### Task 3: The re-read leaves the binding

**Files:**
- Modify: `Model/EntityBinding.cs`, `EntityBinding{T}.cs`. Remove `RereadAsync`.
- Modify: `Operations/Running/FunctionRunner.cs`. `ShapeAsync` re-reads through a private `Reread : IEntityBindingVisitor<Task<IReadOnlyList<object>>>`, with `[DAM]` on `Visit<T>`, that calls `EntityReread<T>.RunAsync` with today's arguments.
- Modify: `CoreFolderDependencyTests.cs`:
  - Remove ``EntityBinding`1 -> EntityReread`1``. `Model → Pipeline` then has no causes, so delete the edge.
  - Remove `EntityBinding -> GuardSession`, ``EntityBinding`1 -> GuardSession``, `EntityBinding -> EntitySelection` and ``EntityBinding`1 -> EntitySelection``.

**Interfaces:**
- Consumes `EntityReread<T>.RunAsync`, unchanged.
- `IEntityBindingVisitor` stays. It is the one way to close `T` from a `Type`. `FunctionRunner.FindTargetAsync`, `ActionRunner`'s committed token and this re-read use it.

- [ ] **Step 1: Implement.** No new test: the Review Focus 5 tests pin the re-read.
- [ ] **Step 2: Run** the full `dotnet build` and `dotnet test`. Expected: 0 warnings, all pass. This includes `CoreFolderDependencyTests`, `FunctionTests`, `ActionTests`, OData `FunctionTests`/`ActionTests`, and GraphQL `FunctionFieldTests`/`ActionFieldTests`.
- [ ] **Step 3: Commit** `core: a selected operation result is read again through the binding's visitor, so Model no longer depends on Pipeline` (Part of #37).

### Task 4: Operations are invoked through their own interface, which `UnitCaller` does not implement

**Files:**
- Create: `src/LittleMonkeyGene.Core/InProcess/IOperationCaller.cs`.
- Modify: `InProcess/IApiCaller.cs`:
  - `InvokeAsync`, `Compose` and `Logger` move to `IOperationCaller`;
  - `ReplaceAsync` and `ConcurrencyTokenOf` leave the interface, since nothing calls them through it. `ApiCaller`'s public methods and `IActionApi` keep them.
- Modify: `InProcess/ApiCaller.cs`, which implements `IOperationCaller`.
- Modify: `Operations/Running/UnitCaller.cs`. Remove the two `NotSupportedException` members and its `Logger`.
- Modify: `ActionRunner` and `FunctionRunner`, whose `outer` caller becomes `IOperationCaller`.
- Modify in OData: the `Caller` that `ODataRequestHandler` creates, `ODataRequest.Caller` and `OperationHandler`, all to `IOperationCaller`.
- Modify in GraphQL: `GraphQLRequestState.Caller` and `OperationResolver`, to `IOperationCaller`.
- Leave on `IApiCaller` everything that takes only queries and writes: `EntitySet`, `ApiQuery`, `PathWalker`, `ReadBack` and the write handlers/resolvers.
- Modify: `.github/workflows/ci.yml`.

**Interfaces:**
- `internal interface IOperationCaller : IApiCaller` declares:
  - `ILogger? Logger { get; }`;
  - `Task<ApiResult<OperationOutcome>> InvokeAsync(OperationCall call, CancellationToken cancellationToken)`;
  - `ApiQuery<T> Compose<[DAM] T>(OperationCall call) where T : class`.

  Each keeps its current signature and doc.
- `IApiCaller` keeps `Model`, `Query<T>`, `InsertAsync`, `UpdateAsync`, `DeleteAsync` and `RunAsync`.

- [ ] **Step 1: Implement.** Afterwards `grep -rn "NotSupportedException" src/LittleMonkeyGene.Core/Operations` has no match. Update the architecture test's causes if `ActionRunner -> IApiCaller` or `FunctionRunner -> IApiCaller` change to `IOperationCaller`.
- [ ] **Step 2: Run** the full `dotnet build` and `dotnet test`. Expected: 0 warnings, all pass. Then do the Release + `--coverage` run from Global Constraints. Expected: 0 failed.
- [ ] **Step 3: Set** `--minimum-expected-tests` to the new total − 10, and update its comment.
- [ ] **Step 4: Commit** `core: operations are invoked through IOperationCaller, which the action's caller does not implement` (Fixes #37). The body names the new CI numbers.
