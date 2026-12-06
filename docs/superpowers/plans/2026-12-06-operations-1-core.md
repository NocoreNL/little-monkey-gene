# Operations, Plan 1: Core and Generator Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Core runs functions and actions (unbound, entity-bound, collection-bound) with the full hook contract. An action is one unit of work whose hooked writes (`ctx.Api`) and direct writes (`ctx.Db`) share one transaction. Hooks see the enclosing operation through `Invocation`. The generator discovers operation classes, registers them, emits an operation table for the adapters and typed in-process methods, and its analyzers refuse mis-shaped operations.

**Architecture:**
- An operation is registered on `ApiModelBuilder` as an `OperationBinding`. It carries the operation's name, kind, binding, argument and result types, its authorizers, and a typed invoke delegate. It is generic over the operation class, so no runtime generics are needed.
- Functions run inside one read operation. A composable result is a new `QuerySource<T>.Invoked` under the existing `ApiQuery<T>`.
- Actions run through a new `ActionRunner`. It owns a `UnitOfWork` (one transaction per execution-strategy attempt), and `WriteRunner` learns to run inside a unit it does not own.
- Reads and writes inside an operation go through an `IApiCaller` bound to the unit's scope (`UnitCaller`), so `ApiQuery<T>` and the write bindings are reused unchanged.
- Plans 2 (OData) and 3 (GraphQL) consume the internal `IApiCaller.InvokeAsync` / `Compose<T>` and the generated `OperationTable<TContext>`.

**Tech Stack:** .NET 11, EF Core 11 (SQLite in memory by default; SQL Server and PostgreSQL through `tests/LittleMonkeyGene.Testing`), Roslyn incremental generators (netstandard2.0), xUnit v3 on Microsoft.Testing.Platform, AwesomeAssertions.

**Spec:** the vault note *Operations Design* (`~/Library/Mobile Documents/iCloud~md~obsidian/Documents/little-monkey-gene-vault/Operations Design.md`, approved 2026-12-06). Read it whole; this plan cites its sections by name. Background: *Hook Pipeline Design*, *Update and Delete Design*, *In-Process API Design*.

## Global Constraints

- Branch `feature/operations` from `main` (8e0398c).
- Warnings are errors, StyleCop applies, and every member of a `src` project has XML documentation. `dotnet build` ends with 0 warnings after every task.
- No reflection on a request path: no `MakeGenericMethod`, `MakeGenericType`, `Activator`, or untyped `Expression.Lambda`. Type tests such as `typeof(TResult).IsGenericType`, `GetGenericTypeDefinition()` and `GetGenericArguments()` are allowed at model build only. `build/check-publish-warnings.sh` stays clean on the trimmed and AOT publish of the sample.
- Core stays free of OData, Hot Chocolate and ASP.NET Core types.
- Generic entity parameters carry `[DynamicallyAccessedMembers(Trimming.EntityMembers)]`, as on `EntityBinding<T>`.
- Hooks are resolved with `GetRequiredService`, as today. Operation classes are registered scoped and resolved the same way.
- Problems and messages, exact:
  - unknown operation: `NotFound`, `"There is no operation {Name}."` (with ` bound to {SetName}` appended when it is bound);
  - a re-read list over the cap: `InvalidOperationException` `"The operation {Name} returned {count} entities; at most {cap} can be returned."`;
  - a context used after its body returned: `InvalidOperationException` `"The context of operation {Name} can no longer be used: the operation has returned."`;
  - a poisoned unit: `InvalidOperationException` `"The unit of work of operation {Name} cannot be used after a failed save of {SetName}."`;
  - pending host changes when an action starts: `InvalidOperationException` `"The DbContext has pending changes. Save or discard them before invoking the action {Name}."`;
  - `ctx.Query.Set<T>()` on an entity with asynchronous filters: `InvalidOperationException` `"{Type} has asynchronous filters; use SetAsync<{Type}>()."`.
- **Deviation from the spec, to confirm in review:** the spec's rule 6 converts a non-transient save failure inside an action into an `ApiResult` for the body. This plan instead lets **every** exception from a save inside a unit leave the body. The execution strategy retries the transient ones, and the action runner maps the rest with `WriteRunner.SaveFailed` (`409` / `412`). The unit fails in both cases, and no transient-error classifier is needed: EF's `ShouldRetryOn` is protected and the providers' detectors are provider types. The poisoned flag still guards a body that catches the exception and goes on.
- **Deviation from the spec, to confirm in review:** the spec sketches the in-process call as `InvokeAsync<Cancel>(…)`. C# cannot constrain a type parameter to a sealed class or overload on constraints, so the generator emits one extension per operation instead: `caller.CancelAsync(key, args, ct)`, and `caller.TopRatedProducts(args)` returning `ApiQuery<T>` for a composable function.
- Tests use xUnit v3 with AwesomeAssertions. Run one class with `dotnet test --project tests/<Project> --filter-class "*<Class>"`; run everything with `dotnet test`. Provider runs use `build/test-providers.sh all`.
- Commit messages: a lower-case area, a colon, a sentence; add "(breaking: …)" where a public type or signature changes.
- `docs/api/` is generated; do not edit it.

## Review Focus

1. **An action body that throws after a hooked write already saved.** Everything rolls back, after-commit hooks queued by that write never run, and the response is the exception's mapping (500 / `INTERNAL` upstream), never a partial commit. Pinned in task 6 (`Exception_after_a_hooked_save_rolls_back_and_runs_no_after_commit_hook`).
2. **The same entity changed through `ctx.Db` and then through `ctx.Api`.** The flush saves the direct change first; the hooked update locates the row with the direct change visible and its `ChangedProperties` holds only its own change. Pinned in task 6 (`Direct_change_to_the_same_row_is_flushed_before_the_hooked_update`).
3. **A composable function whose own query hides nothing, on an entity with a filter that relaxes for `Invocation`.** The client gets only rows the outer filter (with `Invocation = null`) allows. Pinned in task 4 (`Relaxed_inner_filter_does_not_relax_the_result`).
4. **An action invoked twice concurrently on the same target under retries.** The second attempt re-locates the target and sees the first's committed change; nothing from attempt 1's queues survives. Pinned in task 6 (`Retry_relocates_the_target_and_drops_queued_callbacks`).
5. **An operation class that also implements a hook interface** (`IFilter<Product>` on a function class). The generator registers both roles once and the analyzers accept it. Pinned in task 8 (`Operation_that_is_also_a_hook_is_registered_once`).

## File Structure

| File | Change | Responsibility |
|---|---|---|
| `src/LittleMonkeyGene.Core/Contexts/Invocation.cs` | Create | Public `Invocation` (operation type and name) |
| `src/LittleMonkeyGene.Core/Contexts/HookContext.cs`, `Operation.cs` | Modify | `Invocation` property; `Operation.Invoke` |
| `src/LittleMonkeyGene.Core/Pipeline/OperationScope.cs` | Modify | `Invocation`, `Unit` on the scope |
| `src/LittleMonkeyGene.Core/Model/EntityBinding{T}.cs` | Modify | Contexts carry the scope's `Invocation`; sync filter collection; re-read by keys |
| `src/LittleMonkeyGene.Core/Operations/*.cs` | Create | Interfaces, `NoArgs`, `NoResult`, `OperationNameAttribute`, contexts, `IFunctionApi`, `IActionApi`, `IApiQuery` |
| `src/LittleMonkeyGene.Core/Operations/Binding/*.cs` | Create | `OperationBinding` and its typed subclasses, `OperationBuilder<TOp>`, `ResultShape` |
| `src/LittleMonkeyGene.Core/Operations/Running/*.cs` | Create | `FunctionRunner`, `ActionRunner`, `UnitOfWork`, `UnitCaller`, `OperationCall`, `OperationOutcome` |
| `src/LittleMonkeyGene.Core/Model/ApiModel.cs`, `ApiModelBuilder.cs` | Modify | Operations on the model; registration methods |
| `src/LittleMonkeyGene.Core/InProcess/QuerySource.cs`, `IApiCaller.cs`, `ApiCaller.cs` | Modify | `QuerySource<T>.Invoked`; `InvokeAsync`, `Compose<T>`, the public hidden entry points |
| `src/LittleMonkeyGene.Core/Pipeline/WriteRunner.cs` | Modify | Run inside a `UnitOfWork` |
| `src/LittleMonkeyGene.Core/Descriptors/Operations/*.cs` | Create | `OperationTable<TContext>`, `OperationEntry`, `ParameterEntry`, `RecordEntry` |
| `src/LittleMonkeyGene.Core/Pipeline/Log.cs` | Modify | Events 3 (operation without authorizer) and 4 (after-commit callback failed) |
| `src/LittleMonkeyGene.Generators/Models/OperationModel.cs`, `KnownNames.cs`, `SymbolExtensions.cs`, `ApiGenerator.cs`, `Emitter.cs`, `TableEmitter.cs` | Create / Modify | Discovery, registration, table, typed in-process methods |
| `src/LittleMonkeyGene.Generators/Analyzers/OperationAnalyzer.cs`, `DiagnosticDescriptors.cs`, `HookClassAnalyzer.cs`, `CallerChainAnalyzer.cs`, `AnalyzerReleases.Unshipped.md` | Create / Modify | LMG020–LMG029; LMG001/007/012 extended |
| `samples/LittleMonkeyGene.Samples.Shop/Operations.cs` | Create | Sample operations the adapter plans use |
| `tests/LittleMonkeyGene.Core.Tests/Operations/*.cs` | Create | Tests per task |
| `tests/LittleMonkeyGene.Generators.Tests/OperationGeneratorTests.cs`, `AnalyzerTests.cs` | Create / Modify | Generator and analyzer tests |

---

### Task 1: `Invocation` on every hook context

**Files:**
- Create: `src/LittleMonkeyGene.Core/Contexts/Invocation.cs`
- Modify: `src/LittleMonkeyGene.Core/Contexts/HookContext.cs`, `Operation.cs`, `src/LittleMonkeyGene.Core/Pipeline/OperationScope.cs`, `src/LittleMonkeyGene.Core/Model/EntityBinding{T}.cs` (L76, L109), `src/LittleMonkeyGene.Core/Pipeline/WriteRunner.cs` (L59)
- Test: `tests/LittleMonkeyGene.Core.Tests/Operations/InvocationContextTests.cs`

**Interfaces:**
- Produces:
  - `public sealed class Invocation { public Type OperationType { get; } public string Name { get; } public bool Is<TOperation>() where TOperation : class; internal Invocation(Type operationType, string name); }`
  - `HookContext.Invocation { get; internal init; }` of type `Invocation?`
  - `Operation.Invoke` (appended last)
  - `OperationScope.Invocation { get; init; }` of type `Invocation?`

- [ ] **Step 1: Write the failing tests** in `InvocationContextTests` on the Shop fixture, with a recording filter, authorizer and before-update hook:
  - `Outside_an_operation_every_context_has_no_invocation`: a read and an update through `binding` with a plain `OperationScope`; the recorded `Invocation` values are all `null`.
  - `Scope_invocation_reaches_read_write_and_authorize_contexts`: the same, with `scope with { Invocation = new Invocation(typeof(SampleOp), "SampleOp") }`. The `ReadContext`, `WriteContext<Product>` and `AuthorizeContext` each record `Name == "SampleOp"` and `Is<SampleOp>() == true`, `Is<OtherOp>() == false`.
  - `Invocation_cannot_be_set_from_outside_core`: compile-level. `typeof(HookContext).GetProperty("Invocation")!.SetMethod!.IsAssembly.Should().BeTrue()` (an `internal init`).
- [ ] **Step 2: Run** `dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*InvocationContextTests"`. Expected: build fails (no `Invocation`).
- [ ] **Step 3: Implement.** Add the types above. The three construction sites copy `scope.Invocation`. `Is<T>()` compares `OperationType == typeof(T)`.
- [ ] **Step 4: Run the class, then `dotnet test`.** Expected: all pass.
- [ ] **Step 5: Commit** `core: hook contexts carry the enclosing operation as Invocation, and Operation gains Invoke`.

### Task 2: Operation surface, bindings and registration

**Files:**
- Create: `src/LittleMonkeyGene.Core/Operations/` with `IFunction.cs` (all nine interfaces), `NoArgs.cs`, `NoResult.cs`, `OperationNameAttribute.cs`, `FunctionContext.cs`, `ActionContext.cs`, `IFunctionApi.cs`, `IActionApi.cs`, `IApiQuery.cs`
- Create: `src/LittleMonkeyGene.Core/Operations/Binding/OperationBinding.cs`, `OperationBinding{TOp}.cs`, `OperationBuilder{TOp}.cs`, `ResultShape.cs`, `OperationKind.cs`, `BindingKind.cs`
- Modify: `src/LittleMonkeyGene.Core/Model/ApiModel.cs`, `ApiModelBuilder.cs`
- Test: `tests/LittleMonkeyGene.Core.Tests/Operations/OperationModelTests.cs`

**Interfaces:**
- Produces, public, in namespace `LittleMonkeyGene`. The spec's section "The declaration" gives the table; the exact signatures are:
  - `IFunction<TArgs, TResult> { TResult Invoke(TArgs args, FunctionContext context); }`
  - `IAsyncFunction<TArgs, TResult> { ValueTask<TResult> InvokeAsync(TArgs args, FunctionContext context, CancellationToken cancellationToken); }`
  - `IBoundFunction<TEntity, TArgs, TResult> { TResult Invoke(TEntity entity, TArgs args, FunctionContext context); }` and `IAsyncBoundFunction<…>` with `InvokeAsync(TEntity, TArgs, FunctionContext, CancellationToken)`
  - `ICollectionFunction<TEntity, TArgs, TResult> { TResult Invoke(IQueryable<TEntity> entities, TArgs args, FunctionContext context); }` and `IAsyncCollectionFunction<…>`
  - `IAction<TArgs, TResult> { ValueTask<ApiResult<TResult>> InvokeAsync(TArgs args, ActionContext context, CancellationToken cancellationToken); }`
  - `IBoundAction<TEntity, TArgs, TResult>` with `InvokeAsync(TEntity entity, TArgs, ActionContext, CancellationToken)`; `ICollectionAction<TEntity, TArgs, TResult>` with `InvokeAsync(IQueryable<TEntity> entities, …)`
  - All `TEntity` parameters are `where TEntity : class`. `TArgs` and `TResult` are unconstrained.
  - `public sealed record NoArgs { public static NoArgs Value { get; } }`; `public sealed record NoResult { public static NoResult Value { get; } }`
  - `[AttributeUsage(Class)] public sealed class OperationNameAttribute(string name) : Attribute { public string Name { get; } }`
  - `public abstract class FunctionContext { public IFunctionApi Api { get; } public IApiQuery Query { get; } public ClaimsPrincipal User { get; } public Invocation Invocation { get; } }` (internal constructor)
  - `public sealed class ActionContext : FunctionContext`. Its `Api` is `new IActionApi Api { get; }`, and it adds `DbContext Db { get; }` and `void AfterCommit(Func<CancellationToken, ValueTask> callback)`.
  - `public interface IFunctionApi { ApiQuery<T> Query<[DAM] T>() where T : class; }`
  - `public interface IActionApi : IFunctionApi` with `InsertAsync`, `UpdateAsync`, `ReplaceAsync` and `DeleteAsync`, copying the signatures and defaults of `ApiCaller<TContext>`'s methods of the same names.
  - `public interface IApiQuery { IQueryable<T> Set<[DAM] T>() where T : class; ValueTask<IQueryable<T>> SetAsync<[DAM] T>(CancellationToken cancellationToken = default) where T : class; }`
  - `public sealed class OperationBuilder<TOperation> where TOperation : class { public OperationBuilder<TOperation> Authorize<THook>() where THook : class, IAuthorize<TOperation>; }`
  - On `ApiModelBuilder`, each taking `(string name, Action<OperationBuilder<TOp>>? configure = null)` and returning `ApiModelBuilder`, with `TOp : class` plus the matching interface:
    - `Function<TOp, TArgs, TResult>` and `AsyncFunction<…>`
    - `BoundFunction<TOp, TEntity, TArgs, TResult>` and `AsyncBoundFunction<…>`
    - `CollectionFunction<…>` and `AsyncCollectionFunction<…>`
    - `Action<TOp, TArgs, TResult>`, `BoundAction<TOp, TEntity, TArgs, TResult>` and `CollectionAction<…>`
- Produces, internal:
  - `enum OperationKind { Function, Action }`, `enum BindingKind { Unbound, Entity, Collection }`
  - `enum ResultShape { Query, Entity, EntityList, Value, None }`
  - `abstract class OperationBinding` with:
    - `string Name`, `Type OperationType`, `OperationKind Kind`, `BindingKind Binding`, `Type? BoundType`, `Type ArgsType`, `Type ResultType`, `ResultShape Shape`, `Type? ResultEntityType`, `bool HasAuthorizers`
    - `ValueTask<Problem?> AuthorizeAsync(OperationScope scope, CancellationToken ct)`, which runs `IAuthorize<TOp>` with `Operation.Invoke` and `EntityType = OperationType`
  - Typed subclasses hold the invoke delegate, one per interface family. Their `InvokeAsync` takes `(IServiceProvider, object? bound, object args, FunctionContext, CancellationToken)` and returns `ValueTask<object?>`, resolving `TOp` with `GetRequiredService`.
  - `ApiModel.Operations` (an `IReadOnlyList<OperationBinding>`) and `ApiModel.FindOperation(string name, Type? boundType)`.

- [ ] **Step 1: Write the failing tests** in `OperationModelTests`, using small operation classes on the Shop fixture:
  - `Registered_operations_are_found_by_name_and_binding`: an unbound function `Cheap`, an entity-bound action `Discontinue` on `Product`, and a collection function `Count` on `Product`. `FindOperation("Discontinue", typeof(Product))` returns `Kind Action` and `Binding Entity`; `FindOperation("Discontinue", null)` returns null.
  - `Result_shapes_are_classified`: `IQueryable<Product>` gives `Query` with `ResultEntityType` `Product`; `Product` gives `Entity`; `IReadOnlyList<Product>` gives `EntityList`; `int`, `string` and a record give `Value`; `NoResult` gives `None`.
  - `Two_operations_with_the_same_name_and_binding_are_refused`: `Build()` throws `InvalidOperationException` containing `"Discontinue"` and `"Product"`.
  - `Same_name_on_two_bindings_is_allowed`: `Cancel` on `Product` and `Cancel` on `Category` build.
  - `Action_returning_a_query_is_refused` and `Function_returning_NoResult_is_refused`: `Build()` throws with the operation's name.
  - `Bound_type_without_a_set_is_refused`: binding to `ITenantOwned` throws.
- [ ] **Step 2: Run** the class. Expected: build fails.
- [ ] **Step 3: Implement** the types. Classification is at registration time, from `typeof(TResult)`: an `IQueryable<>` whose argument is a registered entity type is `Query`; a registered entity type is `Entity`; `IReadOnlyList<>`, `List<>`, `IEnumerable<>` or an array of a registered entity type is `EntityList`; `NoResult` is `None`; anything else is `Value`. Validation runs in `Build()`, next to the existing duplicate checks.
- [ ] **Step 4: Run** the class, then `dotnet test`. Expected: pass.
- [ ] **Step 5: Commit** `core: operation interfaces, contexts and bindings, registered on ApiModelBuilder`.

### Task 3: Functions: running, `ctx.Query`, `ctx.Api`, value and entity results

**Files:**
- Create: `src/LittleMonkeyGene.Core/Operations/Running/FunctionRunner.cs`, `OperationCall.cs`, `OperationOutcome.cs`, `UnitCaller.cs`, `ApiQuerySource.cs` (the `IApiQuery` implementation), `OperationContexts.cs` (the internal `FunctionContext` / `ActionContext` implementations)
- Modify: `src/LittleMonkeyGene.Core/InProcess/IApiCaller.cs`, `ApiCaller.cs`, `src/LittleMonkeyGene.Core/Model/EntityBinding.cs`, `EntityBinding{T}.cs`
- Test: `tests/LittleMonkeyGene.Core.Tests/Operations/FunctionTests.cs`

**Interfaces:**
- Consumes: task 2's bindings; `OperationRunner.RunAsync`; `TargetLocator<T>.LocateAsync`.
- Produces, internal:
  - `sealed record OperationCall(OperationBinding Operation, object Args)` with init properties:
    - `object? Key`, `IReadOnlyList<NavigationHop> Path` (default `[]`), `ConcurrencyToken? Expected`
    - `object? Collection`: an `ApiQuery<TEntity>` for collection binding, or null for the whole set
    - `int ResultCap` (default 10 000)
  - `sealed record OperationOutcome(object? Value, ConcurrencyToken? Token = null)`. `Value` is the materialised result: a `T`, an `IReadOnlyList<T>`, a value, or `NoResult.Value`.
  - `IApiCaller.InvokeAsync(OperationCall call, CancellationToken ct)` returns `Task<ApiResult<OperationOutcome>>`. This task implements the function path; actions follow in task 6.
  - `EntityBinding.RereadAsync(IReadOnlyList<object> items, OperationScope scope, int cap, CancellationToken ct)` returns `Task<IReadOnlyList<object>>`. It reads by keys through the root filters, preserves the given order, drops hidden rows, attaches tokens with `WithConcurrencyTokens()` semantics (the `TokenTable`), and throws the cap message above when `items.Count > cap`.
  - `EntityBinding<T>.CollectSyncFilters(path, operation, scope)` returns a filter list; it throws the async-filter message when an asynchronous filter applies.
  - `UnitCaller : IApiCaller` runs every operation on one given `OperationScope` without entering `RequestCallers` (the outer operation already did). Its `Model` is the outer model and its `Query<T>()` returns `new ApiQuery<T>(this, new QuerySource<T>.Root())`. Writes throw `InvalidOperationException` until task 6.

- [ ] **Step 1: Write the failing tests** in `FunctionTests`, through `IApiCaller.InvokeAsync` on an in-process `ApiCaller` (Shop fixture, tenant filter on `Product`):
  - `Unbound_scalar_function_returns_its_value`: `Cheap(maxPrice)` counts products through `ctx.Api.Query<Product>()` and returns `int`. The tenant filter applies: the value is 1 for tenant 1 with seed Hammer, Saw (discontinued), Drill (tenant 2), and a `maxPrice` that admits all three.
  - `Query_set_is_prefiltered_and_authorized`: a function that reads `ctx.Query.Set<Product>().Count()` while an `IAuthorize<Product>` denies `Read` → `Problem` from that authorizer, and the function's value is discarded.
  - `Query_set_with_async_filter_throws_and_SetAsync_works`.
  - `Entity_result_is_reread_through_filters`: a function that returns a `new Product { Id = <Drill's id> }` → `Value` is null (hidden); with Hammer's id → the stored Hammer, not the returned instance's in-memory values.
  - `Entity_list_result_keeps_order_and_drops_hidden`: returns `[Saw, Drill, Hammer]` → `[Saw, Hammer]`.
  - `Entity_list_over_the_cap_throws` with `ResultCap = 1`.
  - `Bound_function_locates_through_filters_with_Read`: a filter records `ReadContext.Operation` and `Invocation`. A bound function on Drill gives `NotFound` `"There is no Products with key {id}."`. On Hammer it runs, and the filter recorded `Read` with `Invocation.Name` set.
  - `Bound_type_authorizers_run_with_Read`: an `IAuthorize<Product>` denying `Read` → its problem; the function body never ran (a `Recorder` flag).
  - `Operation_authorizer_runs_with_Invoke`: an `IAuthorize<CheapFunction>` records `Operation.Invoke` and `EntityType == typeof(CheapFunction)`; when it denies, the body never runs.
  - `Collection_function_gets_the_filtered_set`: a collection function returns `entities.Count()` → 2 (tenant 1).
  - `Function_context_has_no_db`: compile-level. `typeof(FunctionContext).GetProperty("Db").Should().BeNull()`.
- [ ] **Step 2: Run** the class. Expected: fail.
- [ ] **Step 3: Implement `FunctionRunner.RunAsync(IApiCaller outer, OperationCall call, CancellationToken ct)`** as one `outer.RunAsync` operation. Its execute step does the following:
  1. Set `scope with { Invocation = … }`.
  2. Authorize the operation, then the bound type (`Read`).
  3. Locate the target with `TargetLocator<T>.LocateAsync(…, Operation.Read, …)` through a visitor on the binding (untracked: add a `tracked` parameter, default `true`). For a collection binding, build the collection from `call.Collection` or from `Root` with the invocation scope.
  4. Build the context, whose `Api` is a `UnitCaller` on the invocation scope.
  5. Invoke the operation.
  6. Authorize every type `ctx.Query` touched (`Read`), discarding the value on a denial.
  7. Shape the result: re-read entity results on `scope with { Invocation = null }`; return values as they are.

  The context is invalidated when the body returns: every member throws the "can no longer be used" message.
- [ ] **Step 4: Run** the class, then `dotnet test`. Expected: pass.
- [ ] **Step 5: Commit** `core: functions run as one read operation, with prefiltered sets, guarded reads, and re-read entity results`.

### Task 4: Composable functions

**Files:**
- Modify: `src/LittleMonkeyGene.Core/InProcess/QuerySource.cs`, `IApiCaller.cs`, `ApiCaller.cs`
- Test: `tests/LittleMonkeyGene.Core.Tests/Operations/ComposableFunctionTests.cs`

**Interfaces:**
- Produces:
  - `QuerySource<T>.Invoked(OperationCall call)`. `Analyse` touches `T` (the read authorizers run) and the operation type. `BuildAsync` runs task 3's prelude in the read operation's scope (authorize, locate, invoke), takes the function's `IQueryable<T>` (awaiting the `ValueTask` for async functions), and applies `T`'s root filters collected on `scope with { Invocation = null }`. Its `Path` is `[]`.
  - `ApiQuery<T> IApiCaller.Compose<[DAM] T>(OperationCall call) where T : class`, which throws `ArgumentException` unless `call.Operation.Shape == ResultShape.Query` and `ResultEntityType == typeof(T)`.

- [ ] **Step 1: Write the failing tests** in `ComposableFunctionTests`:
  - `Composable_result_gets_root_filters_and_query_operators`: `Cheap(maxPrice: 100)` returns `ctx.Query.Set<Product>().Where(p => p.Price < maxPrice)`; `Compose<Product>(call).Where(p => !p.Discontinued).OrderBy(p => p.Name).ToListAsync()` → `[Hammer]`.
  - `Function_that_bypasses_ctx_Query_is_still_filtered`: the function returns `ctx.Api.Query<Product>()`-free raw rows through a test-only `IQueryable<Product>` over the context (via a test hook that captures the `DbContext`). The result still excludes Drill.
  - `Relaxed_inner_filter_does_not_relax_the_result` (Review Focus 3): a filter allows discontinued rows when `context.Invocation?.Is<AllProducts>() == true` and hides them otherwise; `AllProducts` returns `ctx.Query.Set<Product>()` → Saw is absent from the result.
  - `Composable_result_honours_its_own_take_and_order`: `Top2` returns `OrderByDescending(p => p.Price).Take(2)` → at most 2 rows, in its own order.
  - `Composable_projection_and_count_work`: `Project(selection)` and `CountAsync()` on the composed query (selection as `ProjectionTests` builds it).
  - `Composable_function_is_one_operation`: a counting `ICallerContext` runs once for `ToListAsync`.
- [ ] **Step 2: Run.** Expected: fail.
- [ ] **Step 3: Implement** `Invoked` and `Compose<T>`.
- [ ] **Step 4: Run** the class and `dotnet test`. Expected: pass.
- [ ] **Step 5: Commit** `core: composable functions start an ApiQuery whose result is filtered again without the invocation`.

### Task 5: `WriteRunner` inside a unit of work

**Files:**
- Create: `src/LittleMonkeyGene.Core/Operations/Running/UnitOfWork.cs`
- Modify: `src/LittleMonkeyGene.Core/Pipeline/WriteRunner.cs`, `OperationScope.cs`, `WriteOperation{T}.cs`
- Test: `tests/LittleMonkeyGene.Core.Tests/Operations/UnitWriteTests.cs`

**Interfaces:**
- Produces, internal:
  - `sealed class UnitOfWork(string operationName)` with:
    - `bool Failed`, `Problem? FailedProblem`, `string? PoisonedBy`
    - `void Fail(Problem problem)`, `void Poison(string setName)`, `void ThrowIfPoisoned()`
    - `List<Func<ILogger?, Task>> AfterCommit`, which holds the queued after-commit hooks and callbacks in order, and `void ResetAttempt()`, which clears the queue and the flags
  - `OperationScope.Unit { get; init; }` of type `UnitOfWork?`
- Behaviour of `WriteRunner.RunAsync` when `scope.Unit` is set:
  - No pending-changes refusal: `SaveChangesAsync` flushes pending changes first (rule 3 of the unit).
  - No execution strategy, no transaction, no snapshot or restore of its own.
  - `Check`, authorization and `LocateAsync` problems are returned as ordinary results.
  - A rejection from a before-step, validator or wrapper calls `unit.Fail(problem)` and is returned.
  - Any exception from a save calls `unit.Poison(SetName)` and is rethrown, unconverted.
  - `CommittedAsync` is queued on `unit.AfterCommit`, not run.
  - `ThrowIfPoisoned()` runs at entry.

- [ ] **Step 1: Write the failing tests** in `UnitWriteTests`. Each opens a transaction by hand on a Shop context, runs writes with a scope carrying a `UnitOfWork`, then inspects the state:
  - `Pending_direct_change_is_flushed_and_not_in_the_hooks_change_set`: the test stages a direct `Category` rename, then updates `Product.Name` through the binding. A recording `IBeforeUpdate<Product>` sees only `Name`, and after the update the database (same transaction) has both changes.
  - `Locate_refusal_is_ordinary`: updating Drill's key → `NotFound`; `unit.Failed` is false.
  - `Before_hook_rejection_fails_the_unit`: `unit.Failed` is true and `FailedProblem` is the rejection.
  - `Save_exception_poisons_and_rethrows`: a unique-index violation (insert a second `Category` with a duplicate unique name; add a unique index to the test model if none exists) → `DbUpdateException` propagates; the next write throws the poisoned message.
  - `After_commit_hooks_are_queued_not_run`: a recording `IAfterUpdateCommitted<Product>` has not run; `unit.AfterCommit` has 1 entry.
  - `Outside_a_unit_behaviour_is_unchanged`: the existing `UpdatePipelineTests` and `InsertPipelineTests` still pass. This is the regression guard; there's nothing new to write for it.
- [ ] **Step 2: Run.** Expected: fail.
- [ ] **Step 3: Implement.** Split `RunAsync` at the strategy boundary, so one shared body (`RunUntilCommitAsync` plus a staging flag) serves both paths; the unit path calls that body directly.
- [ ] **Step 4: Run** the class and the whole Core suite. Expected: pass.
- [ ] **Step 5: Commit** `core: the write runner can run inside a unit of work it does not own`.

### Task 6: Actions as one unit of work

**Files:**
- Create: `src/LittleMonkeyGene.Core/Operations/Running/ActionRunner.cs`
- Modify: `UnitCaller.cs` (writes), `OperationContexts.cs`, `IApiCaller.cs` / `ApiCaller.cs` (dispatch to the action runner), `Pipeline/Log.cs` (event 4 `AfterCommitCallbackFailed`, Error, `"An after-commit callback of operation {Operation} failed."`)
- Test: `tests/LittleMonkeyGene.Core.Tests/Operations/ActionTests.cs`, `ActionRetryTests.cs`

**Interfaces:**
- Consumes: task 5's `UnitOfWork` and task 3's `OperationCall` / `OperationOutcome`.
- Produces: `IApiCaller.InvokeAsync` runs actions. `OperationOutcome.Token` is the bound target's token after commit, when the target type has one.
- `ActionRunner.RunAsync(IApiCaller outer, OperationCall call, CancellationToken ct)` runs as one `outer.RunAsync` operation whose execute step does the following:
  1. Authorize the operation, then the bound type (`Update`).
  2. Refuse pending host changes with the exact message.
  3. Take a snapshot and run `db.Database.CreateExecutionStrategy().ExecuteAsync`. Each attempt:
     - calls `unit.ResetAttempt()` and restores the snapshot;
     - begins a transaction;
     - locates the target (tracked, `Operation.Update`, `call.Expected` checked as `TargetLocator` does), or for collection binding builds the collection with the filters of its last place collected for `Operation.Update`. `QuerySource<T>` gains an `Operation PlaceOperation` (default `Read`) that `Root` and `Hop` pass to filter collection for their own place;
     - builds the `ActionContext` (`Api` = a `UnitCaller` on `scope with { Invocation, Unit }`, `Db` = the scope's context);
     - runs the body.
  4. If `unit.Failed`, or the body returned a failure, roll back, restore, and return the failure. When the body returned success after a failure, return `unit.FailedProblem`.
  5. Otherwise save the leftovers and commit.
  6. Outside the strategy, catch `DbUpdateException` and map it with `WriteRunner.SaveFailed`.
  7. After the commit, run `unit.AfterCommit` in order, then the `AfterCommit` callbacks. Log failures (events 1 and 4) without changing the result.
  8. Re-read an entity result on `scope with { Invocation = null, Unit = null }`.
  9. Invalidate the context.

- [ ] **Step 1: Write the failing tests** in `ActionTests` (Shop fixture; `Product` gets a `Stock` int if the fixture has none, or the tests use `Price`):
  - `Hooked_and_direct_writes_commit_together`: `Transfer` lowers Hammer's price through `ctx.Api.UpdateAsync` and raises Saw's through `ctx.Db`; both are committed.
  - `Failed_body_rolls_back_hooked_and_direct_writes`.
  - `Body_success_after_a_failed_hooked_write_answers_the_write_problem`: a before-hook rejects the second update; the body ignores it and returns success → the result is the rejection, and nothing is committed.
  - `Locate_refusal_inside_the_body_is_ordinary`: updating a hidden key returns `NotFound` to the body; the body returns success and its other writes commit.
  - `Exception_after_a_hooked_save_rolls_back_and_runs_no_after_commit_hook` (Review Focus 1).
  - `Direct_change_to_the_same_row_is_flushed_before_the_hooked_update` (Review Focus 2).
  - `After_commit_hooks_then_callbacks_run_in_order_after_commit`: a `Recorder` sees `[AfterUpdateCommitted:Hammer, AfterUpdateCommitted:Saw, callback]`, and the callback observes the committed values through a fresh context.
  - `Save_failure_maps_to_conflict`: a duplicate key in `ctx.Db` → `Conflict` with the write runner's message.
  - `Pending_host_changes_refuse_the_action` with the exact message.
  - `Context_used_after_return_throws`: a callback that captured `ctx` calls `ctx.Api.Query<Product>()` → it throws the "can no longer be used" message, and the failure is logged as event 4.
  - `Bound_action_locates_with_Update_and_invocation`: a filter written as `context.Operation is Operation.Update ? p => p.TenantId == 99 : p => true` makes `Discontinue` on Hammer `NotFound`.
  - `Bound_type_authorizers_run_with_Update` and `Operation_authorizer_runs_with_Invoke`.
  - `Collection_action_filters_its_collection_with_Update`: the `Update`-only filter above makes `ArchiveDiscontinued`-style collection actions see no rows.
  - `Stale_expected_token_is_precondition_failed`: on a Ledger `Account` with `Version`; `Expected` from an earlier read after a concurrent change → `PreconditionFailed`.
  - `Hook_sees_invocation_of_the_action`: the sample hook `StatusOnlyThroughActions` from the spec (adapted to `Product.Discontinued`) rejects a plain `UpdateAsync` and allows the same change through `Discontinue`.
  - `Entity_result_is_reread_after_commit` and `NoResult_returns_NoResult`.
- [ ] **Step 2: Write the failing tests** in `ActionRetryTests`. They use `ShopDb.NewContext(retrying: true)` and a hook that throws `TransientTestException` on its first call:
  - `Transient_failure_reruns_the_whole_body`: the body's counter is 2, and the committed state reflects one run.
  - `Retry_relocates_the_target_and_drops_queued_callbacks` (Review Focus 4): attempt 1 queues an `AfterCommit` and a committed hook, then fails transiently. After success each ran exactly once, and the body saw a freshly located target instance (`ReferenceEquals` false across attempts).
  - `Generated_keys_are_reset_on_retry`: an insert through `ctx.Api` in a retried body gets one row.
- [ ] **Step 3: Run** both classes. Expected: fail.
- [ ] **Step 4: Implement** the runner and the write methods of `UnitCaller`, which call `binding.InsertAsync` and the other writes with the unit scope.
- [ ] **Step 5: Run** both classes, then `dotnet test`. Expected: pass.
- [ ] **Step 6: Run** `build/test-providers.sh all -- --filter-class "*Action*"`. Expected: pass on SQLite, SQL Server and PostgreSQL. If PostgreSQL's aborted transaction shows up anywhere other than the poisoned path, add a test that pins it before fixing it.
- [ ] **Step 7: Commit** `core: actions run as one unit of work with hooked and direct writes, strict failure, and after-commit work`.

### Task 7: Operation table for the adapters

**Files:**
- Create: `src/LittleMonkeyGene.Core/Descriptors/Operations/OperationTable{TContext}.cs`, `OperationEntry.cs`, `ParameterEntry.cs`, `RecordEntry.cs`, `IOperationEntryVisitor.cs`
- Test: `tests/LittleMonkeyGene.Core.Tests/Operations/OperationTableTests.cs`

**Interfaces:**
- Produces, public, `[EditorBrowsable(Never)]` as the entity table entries are:
  - `sealed class OperationTable<TContext>(Func<IReadOnlyList<OperationEntry>> entries)` with internal `Entries`.
  - `abstract class OperationEntry { string Name; Type OperationType; Type? BoundType; IReadOnlyList<ParameterEntry> Parameters; IReadOnlyList<RecordEntry> Records; abstract object CreateArgs(IReadOnlyDictionary<string, object?> values); }`
  - `sealed class OperationEntry<TArgs>(string name, Type operationType, Type? boundType, IReadOnlyList<ParameterEntry> parameters, IReadOnlyList<RecordEntry> records, Func<IReadOnlyDictionary<string, object?>, TArgs> createArgs) : OperationEntry`
  - `sealed record ParameterEntry(string Name, Type ClrType, bool IsNullable, bool IsCollection, Type? RecordType)`
  - `abstract class RecordEntry { Type ClrType; IReadOnlyList<RecordMember> Members; }` and `sealed class RecordEntry<TRecord>(IReadOnlyList<RecordMember<TRecord>> members, Func<IReadOnlyDictionary<string, object?>, TRecord>? create)`. `RecordMember<TRecord>(string Name, Type ClrType, bool IsNullable, bool IsCollection, Type? RecordType, Func<TRecord, object?> get)` serves both argument records (create) and result records (get).
  - A missing non-nullable value in `CreateArgs` throws `ArgumentException("The parameter {Name} of {Operation} is required.")`.

- [ ] **Step 1: Write the failing tests**: a hand-written table for `CancelArgs(string Reason)` and a result record `Revenue(decimal Total, int Count)`:
  - `CreateArgs` builds the record.
  - A missing `Reason` throws the exact message.
  - `RecordMember.get` reads `Total`.
  - Nested records: the parameters of an args record `Filter(Range Price)` describe `Range` through `RecordType`.
- [ ] **Step 2: Run.** Expected: fail.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run.** Expected: pass.
- [ ] **Step 5: Commit** `core: an operation table describes parameters and records for the adapters`.

### Task 8: Generator: discovery, registration, table and in-process methods

**Files:**
- Create: `src/LittleMonkeyGene.Generators/Models/OperationModel.cs`
- Modify: `KnownNames.cs`, `SymbolExtensions.cs`, `ApiGenerator.cs`, `Emitter.cs`, `TableEmitter.cs`, `Analyzers/CallerChainAnalyzer.cs`
- Test: `tests/LittleMonkeyGene.Generators.Tests/OperationGeneratorTests.cs`

**Interfaces:**
- Produces:
  - `OperationModel(string Type, string Name, OperationInterface Interface, string? BoundType, string ArgsType, string ResultType, EquatableArray<ParameterModel> Parameters, EquatableArray<RecordModel> Records)`
  - `enum OperationInterface`: the nine interfaces, named as in task 2.
  - Discovery reads `ClassModels(Hook, CallerContext, Operation)`: `ReadOperation` matches interfaces in namespace `LittleMonkeyGene` with two or three type arguments, by name (`KnownNames.TryGetOperationInterface`). `IsCoreInterface` stays arity 1 for hooks; a sibling `IsCoreOperationInterface` takes arity 2 or 3.
  - `Name` is `[OperationName]`'s argument, or else the class name.
- Emitted into `Add{Ctx}Api`:
  - `TryAddScoped<TOp>()`.
  - In `BuildModel()`, `builder.{Interface}<TOp, …>("Name", static op => op.Authorize<H>())`, using the `IAuthorize<TOp>` hooks whose argument is an operation class (a hook argument that is an operation goes here, not to `Entity<T>`).
  - `TryAddSingleton(new OperationTable<Ctx>(static () => [ new OperationEntry<TArgs>(…, static v => new TArgs(…)), … ]))`. Positional records are built by their primary constructor; other records use an object initializer over settable or init properties.
- Emitted typed in-process methods, in the `{Ctx}Api` class:
  - Actions and non-composable functions: `public static Task<ApiResult<TResult>> {Name}Async(this ApiCaller<Ctx> caller, [object key,] TArgs args, CancellationToken cancellationToken = default)`. Collection-bound ones take `ApiQuery<TEntity>? entities = null` in place of the key. They return the value, or `NoResult`.
  - Composable functions: `public static ApiQuery<T> {Name}(this ApiCaller<Ctx> caller, [object key,] TArgs args)`.
  - Both call new public `[EditorBrowsable(Never)]` members on `ApiCaller<TContext>`: `InvokeOperationAsync<TResult>(string name, Type? boundType, object? key, object? entities, object args, CancellationToken ct)` and `ComposeOperation<T>(string name, Type? boundType, object? key, object args)`. These build the `OperationCall` and cast `OperationOutcome.Value`.
  - When a parameter-less operation uses `NoArgs`, the `args` parameter is omitted.
- `CallerChainAnalyzer`: the generated `{Name}Async` methods and `Compose`-built queries count as terminals (match methods whose containing type is the generated `{Ctx}Api` and whose return type is `Task<ApiResult<…>>`).

- [ ] **Step 1: Write the failing tests** in `OperationGeneratorTests`, on the `Model` fixture plus operation sources:
  - `Operations_are_registered_with_their_interface_and_name`: the output contains `builder.BoundAction<global::Shop.Discontinue, global::Shop.Product, global::LittleMonkeyGene.NoArgs, global::Shop.Product>("Discontinue"` and `TryAddScoped<global::Shop.Discontinue>`.
  - `OperationName_attribute_overrides_the_name`.
  - `Operation_authorizer_is_registered_on_the_operation`: `op => op.Authorize<global::Shop.DiscontinueAuthorizer>()`, and it is not registered under `Entity<`.
  - `Args_factory_uses_the_primary_constructor`: `static v => new global::Shop.CancelArgs((string)v["Reason"]!)`. Use the converted form the emitter settles on; assert on the `new …CancelArgs(` prefix.
  - `Typed_methods_are_emitted`: `DiscontinueAsync(this global::LittleMonkeyGene.ApiCaller<global::Shop.ShopContext> caller, object key, global::System.Threading.CancellationToken cancellationToken = default)` and `Cheap(this … caller, global::Shop.CheapArgs args)` returning `ApiQuery<global::Shop.Product>`.
  - `Output_compiles_and_runs`: `Load(run)`, build the service provider with an in-memory Shop, and call the generated `CheapAsync` / `Cheap(…).ToListAsync()` through reflection-free delegates the test casts from the loaded assembly's generated methods. Follow how `ApiGeneratorTests` exercises `Add{Ctx}Api` today.
  - `Operation_that_is_also_a_hook_is_registered_once` (Review Focus 5).
  - `Editing_an_operation_body_keeps_the_table_step_cached`: `Rerun` reports `Cached` / `Unchanged` for the table output.
- [ ] **Step 2: Run** `dotnet test --project tests/LittleMonkeyGene.Generators.Tests --filter-class "*OperationGeneratorTests"`. Expected: fail.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** the class, then `dotnet test`. Expected: pass.
- [ ] **Step 5: Commit** `generators: discover operation classes, register them, emit the operation table and typed in-process methods`.

### Task 9: Analyzers

**Files:**
- Create: `src/LittleMonkeyGene.Generators/Analyzers/OperationAnalyzer.cs`
- Modify: `DiagnosticDescriptors.cs`, `HookClassAnalyzer.cs` (LMG001 accepts an operation argument; `AnalyzeConstructors` runs for operation classes), `AnalyzerReleases.Unshipped.md`, `tests/LittleMonkeyGene.Generators.Tests/GeneratorHarness.cs` (add the analyzer to the list at L214)
- Test: `tests/LittleMonkeyGene.Generators.Tests/AnalyzerTests.cs`

**Interfaces:** the descriptors, all in category `LittleMonkeyGene`. The spec's table "Generator and analyzers" gives what each checks.

| ID | Severity | Field | Title |
|---|---|---|---|
| LMG020 | Error | DuplicateOperation | Two operations with the same name and binding |
| LMG021 | Error | OperationNameCollides | Operation name collides with a set, a member of the bound type, or a reserved segment |
| LMG022 | Error | OperationResultNotAllowed | Action returns a query, or function returns NoResult |
| LMG023 | Error | EntityInOperationRecord | Entity type inside a parameter or result record |
| LMG024 | Error | OperationTypeNotSupported | Parameter or result type the adapters cannot carry |
| LMG025 | Error | OperationBindingNotEntity | Bound type is not an entity of the marked context |
| LMG026 | Error | OperationCannotBeRegistered | Operation class not sealed, without a public constructor, or with two operation interfaces |
| LMG027 | Error | OperationTakesApi | Operation takes IApi, IApiCaller or IDbContextFactory |
| LMG028 | Warning | NavigationOverApiQuery | Navigation inside a lambda over ctx.Query |
| LMG029 | Warning | FunctionUsesDbSet | Function uses a DbSet directly |

- Supported parameter and result types (LMG024) are:
  - the primitives of `EdmTypes` and `GraphQLScalars` that both adapters carry: string, bool, byte, short, int, long, float, double, decimal, Guid, DateTimeOffset, DateOnly, TimeOnly, TimeSpan, byte[];
  - non-flags enums;
  - records (classes) made of supported members;
  - `IReadOnlyList<T>` or `T[]` of these;
  - for results only, also entity types and `IQueryable<>` / `IReadOnlyList<>` of entity types.

  `DateTime` is refused, as both adapters refuse it.
- LMG028 is reported on a member access whose type is an entity or an entity collection, inside a lambda whose receiver chain starts at `IApiQuery.Set<T>()` / `SetAsync<T>()`.
- LMG029 is reported on any `DbSet<>`-typed expression inside a class implementing a function interface.

- [ ] **Step 1: Write the failing tests**, one per ID, in the style of `LMG001_hook_for_a_type_that_is_not_an_entity`:
  - LMG020 to LMG029: `diagnostics.Should().Equal(["LMG0xx:<span>"])`.
  - Negative cases: `LMG027_not_reported_for_hooks`, `LMG028_not_reported_over_ctx_Api`, `LMG029_not_reported_for_actions_using_ctx_Db`, `LMG001_not_reported_for_IAuthorize_of_an_operation`.
  - LMG007 and LMG012 on an operation's constructor, with the operation wording.
- [ ] **Step 2: Run** `dotnet test --project tests/LittleMonkeyGene.Generators.Tests --filter-class "*AnalyzerTests"`. Expected: fail.
- [ ] **Step 3: Implement.** `DbContextAdvice` and `ServiceProviderAdvice` gain an operation wording, the same as the caller-context one with "operation" in place of "caller context class".
- [ ] **Step 4: Run.** Expected: pass.
- [ ] **Step 5: Commit** `generators: analyzers LMG020 to LMG029 for operations; LMG001, LMG007 and LMG012 cover operation classes`.

### Task 10: Startup warning, sample operations, docs

**Files:**
- Modify: `src/LittleMonkeyGene.Core/Pipeline/Log.cs` (event 3 `OperationWithoutAuthorizer`, Warning, `"Operation {Operation} has no IAuthorize<{Operation}>; it is allowed to every caller the bound type allows."`). Log it once per operation from `ApiModelValidator.Validate`, which gains an optional `ILogger`; the adapters' startup passes theirs in plans 2 and 3.
- Create: `samples/LittleMonkeyGene.Samples.Shop/Operations.cs`
- Modify: `CHANGELOG.md`, `README.md` (an "Operations" section with the two declaration examples from the spec)
- Test: `tests/LittleMonkeyGene.Core.Tests/Operations/SampleOperationTests.cs`

**Interfaces:**
- Produces: the sample operations the adapter plans test against. Names and shapes are fixed:
  - `CheapProducts : IFunction<CheapProductsArgs(double MaxPrice), IQueryable<Product>>`, composable.
  - `CategorySummary : IBoundFunction<Category, NoArgs, CategoryStats(int Products, double AveragePrice)>`, a record result computed through `ctx.Api`.
  - `PriceCount : IFunction<PriceCountArgs(double MinPrice), int>`, a scalar.
  - `Discontinue : IBoundAction<Product, DiscontinueArgs(string Reason), Product>`, which sets `Discontinued` through `ctx.Api`. It has `DiscontinueAuthorizer : IAuthorize<Discontinue>`, which allows authenticated users. A sample hook, `DiscontinuedOnlyThroughAction : IBeforeUpdate<Product>`, rejects changing `Discontinued` when `Invocation` is not `Discontinue`.
  - `ArchiveDiscontinued : ICollectionAction<Product, NoArgs, int>`, which deletes the bound discontinued products through `ctx.Db`'s `ExecuteDeleteAsync` and returns the count.
  - `RestockAll : IAction<RestockArgs(int Quantity), NoResult>`, which updates every `StockLevel` through `ctx.Api` and registers an `AfterCommit` that logs.

- [ ] **Step 1: Write the failing tests** in `SampleOperationTests`, through the generated `ShopContextApi` methods on the sample's `IApi<ShopContext>` (SQLite, `ShopSeed`):
  - `Discontinue_through_the_action_is_allowed_and_PATCH_is_refused`: `UpdateAsync` of `Discontinued` → the hook's problem; `DiscontinueAsync(id, new("old"))` → success.
  - `ArchiveDiscontinued_deletes_only_visible_discontinued_products`.
  - `Operation_without_authorizer_is_logged_once_at_startup`: `CheapProducts` is named in event 3; `Discontinue` is not.
- [ ] **Step 2: Run.** Expected: fail.
- [ ] **Step 3: Implement** the sample, the log event and the docs. Changelog entries go under "Unreleased", in the style of the existing ones:
  - one entry for operations in Core and in-process;
  - a heads-up that `HookContext.Invocation` and `Operation.Invoke` are new, and that existing `switch` statements over `Operation` without a default now miss `Invoke`.
- [ ] **Step 4: Run** `dotnet test`, then `build/check-publish-warnings.sh`. Expected: pass and clean.
- [ ] **Step 5: Run** `build/test-providers.sh all`. Expected: pass. Raise `--minimum-expected-tests` in `.github/workflows/ci.yml` to the new total minus 10, update the comment there, and update the totals paragraph of `docs/real-database-findings.md`, as the last expand commit did.
- [ ] **Step 6: Commit** `samples: operations in the Shop sample; core: startup warning for operations without an authorizer; docs and changelog`.
