# Write-Hook Delegates Implementation Plan (issue #38)

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Hooks registered against a base type or interface run through a lambda made at registration, not through 14 adapter classes. Each write operation's hooks sit in one object, and one factory builds the hook contexts.

**Architecture:**
- Hooks are stored as internal delegates in Model: `WriteHook<T>`, `WrapHook<T>`, `CommittedHook<T>` and `AuthorizeHook`.
  - A registration's `Func<IServiceProvider, TDelegate>` resolves the hook class from DI and returns either its method bound to the instance (direct registration) or a lambda that casts to `TBase` and takes `context.As<TBase>()` on every call (base registration).
  - `OrderedHooks<TDelegate>` keeps its order and resolution behaviour unchanged.
- `WriteHooks<T>` (behind a non-generic `WriteHooks`) holds the before, around, after and committed stages of one operation, and runs them. There is one instance each for insert, update and delete on `EntityBinding<T>`. `WriteOperation<T>` picks its instance and stops overriding the four stages.
- `Authorizers` holds and runs an authorizer list. Entities and operations share it.
- `HookContexts` builds `AuthorizeContext`, `ReadContext` and `WriteContext<T>` from an `OperationScope`.

**Tech Stack:** .NET 11, C#, xUnit on Microsoft.Testing.Platform, AwesomeAssertions, EF Core (SQLite in Core.Tests).

**Spec:** GitHub issue #38, "Base-type write hooks go through 12 copy-paste adapter classes" (`gh issue view 38 -R NocoreNL/little-monkey-gene`). Exploring the code found 14 adapters: the issue's 12 plus `BaseValidate` and `BaseAuthorize`. All 14 go.

## Global Constraints

- The public `EntityBuilder<T>` API does not change: the same method names, type parameters, constraints and `(int order = 0)` defaults, and the same XML docs. The generator emits these names, so `src/LittleMonkeyGene.Generators` is not touched.
- Behaviour stays the same, including the following:
  - **Order:** ascending `order`, then the ordinal full name of the hook class, then registration index. Authorizers run in registration order, and the first rejection wins.
  - **Resolution timing:**
    - Before, validate and after hooks are resolved one at a time, just before each runs. A rejection stops the resolution of the hooks after it.
    - All wrappers of a stage are resolved before the outermost runs.
    - Committed hooks are resolved inside the try, so a hook that fails to construct is logged and skipped.
    - Authorizers are resolved one at a time.
  - **Logging:** a failing committed hook is logged with `Log.AfterCommitHookFailed(logger, exception, <hook class>.Name, typeof(T).Name)`, where the hook class is `THook` for direct and base registrations alike.
  - **Context view:** base hooks get `context.As<TBase>()`, taken per call, never cached, because `SetChanges` swaps per attempt.
  - **Startup error:** `EnsureAssignableTo<TBase>` keeps its message.
- Trimming and AOT:
  - No `MakeGenericType` and no reflection.
  - Every generic method or type that closes an entity `T`, and is reached from an annotated `T`, carries `[DynamicallyAccessedMembers(Trimming.EntityMembers)]` where the compiler asks for it (IL2091).
- Build rules:
  - Warnings are errors.
  - StyleCop applies.
  - XML docs on every member, including internal ones and including each delegate parameter.
  - One type per file.
  - The file name of a generic type is `Name{T}.cs`.
- Tests use AwesomeAssertions. Run a class with `dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*ClassName"`.
- Core folder architecture test (`tests/LittleMonkeyGene.Core.Tests/Architecture/CoreFolderDependencyTests.cs`): no new upward edge between folders. When a pinned cause disappears, `Every_known_cause_still_exists` fails; remove that cause from the list, and remove the edge too if it has no causes left.
- Commits end with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
- CI `--minimum-expected-tests` in `.github/workflows/ci.yml` stays at the total test count minus 10, and the comment above it names the total.

## Review Focus

1. **A hook class registered both directly and through a base type, with the same order.** It must still run twice, in registration order. This is pinned by `Class_registered_directly_and_through_a_base_type_runs_twice_in_registration_order`, which must stay green unchanged.
2. **A retried write (the execution strategy runs the attempt again).** A base hook must see the second attempt's `ChangedProperties` and `OriginalValues`, not the first attempt's, which a cached `As<TBase>()` would give. Task 1 adds a test.
3. **A before hook that rejects.** The hook classes after it must never be constructed. Today this holds only because `OrderedHooks.Resolve` yields lazily; a delegate list built with `ToList()` would break it silently. Task 1 adds a test.
4. **A wrapper that never calls `next`, such as a soft delete.** Every wrapper is still resolved before the outermost runs, and the innermost step never stages. Task 1 adds the eager-resolution test. The existing `Base_around_delete_soft_deletes` covers the rest.
5. **A base-registered committed hook that throws.** The log names the hook class, not a lambda or closure type, and the next committed hook still runs. Task 1 adds a test.

---

### Task 1: Pin the hook timing and the per-attempt view before changing the storage

These are characterization tests. They pass on the current code, and Tasks 2 and 3 must keep them green. No production code changes in this task.

**Files:**
- Create: `tests/LittleMonkeyGene.Core.Tests/HookResolutionTests.cs`
- Read for the fixture pattern: `tests/LittleMonkeyGene.Core.Tests/BaseHookTests.cs`. Copy its SQLite and `ServiceCollection` setup, and use its interface-implementing entities, or add a private one.

**Interfaces:**
- Consumes: the public `EntityBuilder<T>` registration methods and the in-process write API that `BaseHookTests` uses.
- Produces: nothing later tasks call.

Track construction with a per-test recorder (a `List<string>` singleton registered in the test's container) that each hook class appends to in its constructor and in its method. Don't use static counters: tests run in parallel.

- [ ] **Step 1: Write the tests**

Write each test for a direct registration and, through `[Theory]` or a second fact, for a base registration (`Base…<TBase, THook>`). The suffix in the names below stands for both.

- `A_rejecting_before_step_stops_the_resolution_of_the_ones_after_it`:
  - Register `BeforeInsert` hooks A (order 0, rejects) and B (order 1).
  - Insert, then expect a rejection.
  - `recorder.Should().Equal("A..ctor", "A.BeforeInsert")`. B is never constructed.
- `A_rejecting_validator_stops_the_resolution_of_the_ones_after_it`: the same, with `Validate` / `BaseValidate`.
- `Every_wrapper_is_resolved_before_the_outermost_runs`:
  - Register `AroundUpdate` wrappers A (order 0) and B (order 1), both calling `next`.
  - `recorder.Should().Equal("A..ctor", "B..ctor", "A.Around", "B.Around")`.
- `A_base_committed_hook_that_throws_is_logged_with_its_class_name_and_the_next_one_runs`:
  - Register `BaseAfterInsertCommitted<TBase, Throwing>` (order 0) and `BaseAfterInsertCommitted<TBase, Recording>` (order 1).
  - Capture logs with the logger the existing committed tests use. Find it with `grep -rn AfterCommitHookFailed tests`.
  - Expect one error entry whose message contains `"Throwing"`, and the recorder to contain `"Recording.AfterInsertCommitted"`.
- `A_committed_hook_that_cannot_be_constructed_is_logged_and_skipped`: the constructor throws, and the next committed hook still runs.
- `A_base_hook_sees_the_changes_of_the_current_attempt`:
  - Use whatever fixture the existing retry tests use to make the execution strategy run an update twice: `grep -rln "SetChanges\|ExecutionStrategy\|retry" tests/LittleMonkeyGene.Core.Tests`.
  - A `BaseBeforeUpdate` hook records `context.ChangedProperties` on each call.
  - The second call's set equals the second attempt's changes.
  - If no such fixture exists, skip this test: record "no retry fixture; covered by `As<TBase>` being taken per call, checked in review" in the task report, and leave Review Focus 2 to the reviewer.

- [ ] **Step 2: Run them on the current code and expect PASS**

Run: `dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*HookResolutionTests"`
Expected: all pass. If one fails, the test is wrong about today's behaviour. Fix the test, not the code.

- [ ] **Step 3: Commit**

```bash
git add tests/LittleMonkeyGene.Core.Tests/HookResolutionTests.cs
git commit -m "test: pin when write hooks are resolved and what a base hook's context shows"
```

---

### Task 2: Write hooks as delegates, one hooks object per operation

**Files:**
- Create in `src/LittleMonkeyGene.Core/Model/`:
  - `WriteHook{T}.cs`
  - `WrapHook{T}.cs`
  - `CommittedHook{T}.cs`
  - `WriteHooks.cs`
  - `WriteHooks{T}.cs`
- Modify:
  - `src/LittleMonkeyGene.Core/Model/EntityBinding.cs`: remove `HasUpdateHooks`, `HasDeleteHooks`, `HasInsertSteps`, `FirstUpdateHookType` and `FirstDeleteHookType`, and add three abstract `WriteHooks` properties.
  - `src/LittleMonkeyGene.Core/Model/EntityBinding{T}.cs`: replace the 12 write `OrderedHooks` properties, the aggregates and `FirstOf`. `Validators` becomes `OrderedHooks<WriteHook<T>>`.
  - `src/LittleMonkeyGene.Core/Model/EntityBuilder.cs`: the 13 direct and 13 base write and validate registrations, lines ~205–620.
  - `src/LittleMonkeyGene.Core/Pipeline/WriteOperation{T}.cs`: add the abstract `Hooks`; drop the four abstract stages and the `RunAsync`, `Nest` and `RunCommittedAsync` helpers; `ValidateAsync` stays.
  - `src/LittleMonkeyGene.Core/Pipeline/InsertOperation{T}.cs`, `ChangeOperation{T}.cs` and `DeleteOperation{T}.cs`: replace the four overrides with `Hooks`.
  - `src/LittleMonkeyGene.Core/Pipeline/WriteRunner.cs`: lines ~231, 248, 270, 382 and 439 call `operation.Hooks.*`.
  - `src/LittleMonkeyGene.Core/Validation/ApiModelValidator.cs`: lines ~261 and 307.
  - `tests/LittleMonkeyGene.Core.Tests/ApiModelRegistrationTests.cs` (lines 57–93) and `tests/LittleMonkeyGene.Core.Tests/ConfiguredApiTests.cs:593`: read the new members.
  - `tests/LittleMonkeyGene.Core.Tests/Architecture/CoreFolderDependencyTests.cs`, only if a pinned cause disappears.
- Delete these 13 files in `src/LittleMonkeyGene.Core/Model/`:
  - `BaseBeforeInsert{T,TBase}.cs`, `BaseAroundInsert{T,TBase}.cs`, `BaseAfterInsert{T,TBase}.cs`, `BaseAfterInsertCommitted{T,TBase}.cs`
  - `BaseBeforeUpdate{T,TBase}.cs`, `BaseAroundUpdate{T,TBase}.cs`, `BaseAfterUpdate{T,TBase}.cs`, `BaseAfterUpdateCommitted{T,TBase}.cs`
  - `BaseBeforeDelete{T,TBase}.cs`, `BaseAroundDelete{T,TBase}.cs`, `BaseAfterDelete{T,TBase}.cs`, `BaseAfterDeleteCommitted{T,TBase}.cs`
  - `BaseValidate{T,TBase}.cs`

**Interfaces:**
- Consumes: `OrderedHooks<THook>` unchanged (`Add(int, Type, Func<IServiceProvider, THook>)`, `Count`, `Entries`, `Resolve(IServiceProvider)`); `WriteContext<T>.As<TBase>()`; `WriteStep`; `Log.AfterCommitHookFailed`.
- Produces:
  - `internal delegate ValueTask<HookResult> WriteHook<T>(T item, WriteContext<T> context) where T : class;`
  - `internal delegate ValueTask<HookResult> WrapHook<T>(T item, WriteContext<T> context, WriteStep next) where T : class;`
  - `internal delegate ValueTask CommittedHook<T>(T item, WriteContext<T> context) where T : class;`
  - `internal abstract class WriteHooks` with:
    - `internal abstract bool Any { get; }`: any hook in any of the four stages.
    - `internal abstract bool HasSteps { get; }`: any before or around hook.
    - `internal abstract Type? FirstHookType { get; }`: the first entry's hook type of Before, then Around, then After, then Committed.
  - `internal sealed class WriteHooks<T> : WriteHooks where T : class` with:
    - `internal OrderedHooks<WriteHook<T>> Before { get; }`, `Around` (`OrderedHooks<WrapHook<T>>`), `After` (`OrderedHooks<WriteHook<T>>`), `Committed` (`OrderedHooks<CommittedHook<T>>`).
    - `internal ValueTask<HookResult> BeforeAsync(T target, WriteContext<T> context, IServiceProvider services)`
    - `internal WriteStep Wrap(T target, WriteContext<T> context, IServiceProvider services, WriteStep innermost)`
    - `internal ValueTask<HookResult> AfterAsync(T target, WriteContext<T> context, IServiceProvider services)`
    - `internal Task CommittedAsync(T target, WriteContext<T> context, IServiceProvider services, ILogger? logger)`
    - `internal static ValueTask<HookResult> RunAsync(OrderedHooks<WriteHook<T>> hooks, T target, WriteContext<T> context, IServiceProvider services)`: the shared before, after and validate loop.
  - On `EntityBinding`: `internal abstract WriteHooks InsertHooks { get; }`, `UpdateHooks` and `DeleteHooks`.
  - On `EntityBinding<T>`: covariant overrides `internal override WriteHooks<T> InsertHooks { get; } = new();`, and the same for `UpdateHooks` and `DeleteHooks`.
  - On `WriteOperation<T>`: `internal abstract WriteHooks<T> Hooks { get; }`. Insert returns `Binding.InsertHooks`; update and replace (`ChangeOperation<T>`) return `Binding.UpdateHooks`; delete returns `Binding.DeleteHooks`.

- [ ] **Step 1: Add the three delegate types and `WriteHooks` / `WriteHooks<T>`**

Move the bodies of `RunAsync`, `Nest` and `RunCommittedAsync` from `WriteOperation<T>` into `WriteHooks<T>`, keeping exactly how each resolves:
- **`RunAsync`:** `foreach` over `hooks.Resolve(services)`, which yields lazily.
- **`Wrap`:** `hooks.Resolve(services).Reverse()`, which buffers every wrapper before nesting.
- **`CommittedAsync`:** `foreach` over `Committed.Entries`, with `resolve(services)` inside the try. Keep the `#pragma warning disable CA1031` block and its comment, and log `hookType.Name`.

The per-operation `HasSteps` replaces `HasInsertSteps`; it is read only on the insert hooks.

- [ ] **Step 2: Switch `EntityBinding` / `EntityBinding<T>` to the hooks objects**

- Delete the 12 per-stage properties, the five aggregates and `FirstOf`.
- In `ApiModelValidator.cs`:
  - `entity.HasInsertSteps` becomes `entity.InsertHooks.HasSteps`.
  - `binding?.FirstDeleteHookType` becomes `binding?.DeleteHooks.FirstHookType`.
  - `binding?.FirstUpdateHookType` becomes `binding?.UpdateHooks.FirstHookType`.

- [ ] **Step 3: Rewrite the registrations in `EntityBuilder<T>`**

Direct registration:
```csharp
_binding.InsertHooks.Before.Add(order, typeof(THook), static services => services.GetRequiredService<THook>().BeforeInsert);
```

Base registration:
```csharp
_binding.InsertHooks.Before.Add(order, typeof(THook), static services =>
{
    var hook = services.GetRequiredService<THook>();
    return (item, context) => hook.BeforeInsert((TBase)(object)item, context.As<TBase>());
});
```

- Wrappers pass `next` through.
- Validators go to `_binding.Validators` with the same two shapes.
- Keep every XML doc comment and the `EnsureAssignableTo<TBase>` calls.
- The resolve lambda stays `static`; the inner lambda captures only `hook`.

- [ ] **Step 4: Point the pipeline at `Hooks`**

- In `WriteOperation<T>`, add `Hooks`. Remove the abstract `BeforeAsync`, `Wrap`, `AfterAsync` and `CommittedAsync`, and the three `private protected static` helpers. `ValidateAsync` becomes `WriteHooks<T>.RunAsync(Binding.Validators, target, context, services)`.
- In the three operation classes, delete the four overrides and add `Hooks`.
- In `WriteRunner.cs`, call `operation.Hooks.BeforeAsync(...)`, `.Wrap(...)`, `.AfterAsync(...)` and `.CommittedAsync(...)`. Fix the comment at ~246 if it names a removed member.

- [ ] **Step 5: Delete the 13 adapter files and update the tests that read internal storage**

- `ApiModelRegistrationTests`:
  - `binding.BeforeUpdate.Entries` becomes `binding.UpdateHooks.Before.Entries`.
  - `binding.AroundUpdate.Count` becomes `binding.UpdateHooks.Around.Count`, and likewise for the other stage counts.
  - `HasUpdateHooks` becomes `UpdateHooks.Any`, and `HasDeleteHooks` becomes `DeleteHooks.Any`.
  - Rename the test `A_binding_without_update_or_delete_hooks_reports_none` only if its meaning changes. It doesn't, so keep the name.
- `ConfiguredApiTests.cs:593`: `.HasDeleteHooks` becomes `.DeleteHooks.Any`.

- [ ] **Step 6: Build, then run the hook and architecture tests**

Run: `dotnet build -c Release` (expected: 0 warnings, 0 errors).

Run each of these and expect PASS:
- `dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*HookResolutionTests"`
- `--filter-class "*BaseHookTests"`
- `--filter-class "*ApiModelRegistrationTests"`
- `--filter-class "*CoreFolderDependencyTests"`

If `Every_known_cause_still_exists` fails, remove the causes it names that mention a deleted type, and remove an edge that is left with none.

- [ ] **Step 7: Run the whole Core test project**

Run: `dotnet test --project tests/LittleMonkeyGene.Core.Tests`
Expected: all pass. The insert, update, replace and delete pipeline tests and `ConcurrencyTests` are the behaviour pins.

- [ ] **Step 8: Commit**

```bash
git add -A src/LittleMonkeyGene.Core tests/LittleMonkeyGene.Core.Tests
git commit -m "core: write hooks are stored as delegates, one hooks object per write, and base-type hooks no longer need adapter classes"
```

---

### Task 3: Authorizers as delegates, one authorize loop, one hook-context factory; finish

**Files:**
- Create:
  - `src/LittleMonkeyGene.Core/Model/AuthorizeHook.cs`
  - `src/LittleMonkeyGene.Core/Model/Authorizers.cs`
  - `src/LittleMonkeyGene.Core/Contexts/HookContexts.cs`
- Modify:
  - `src/LittleMonkeyGene.Core/Model/EntityBinding{T}.cs`: the `Authorizers` property and `AuthorizeAsync` at ~78–105; `NewReadContext` at ~290–305 and its two callers, plus the read-context use at ~255.
  - `src/LittleMonkeyGene.Core/Model/EntityBuilder.cs`: `Authorize` and `BaseAuthorize`, lines ~22–44.
  - `src/LittleMonkeyGene.Core/Operations/Binding/OperationBinding{TOp}.cs`: `Authorizers`, `HasAuthorizers` and `AuthorizeAsync`.
  - `src/LittleMonkeyGene.Core/Operations/Binding/OperationBuilder{TOperation}.cs:25`
  - `src/LittleMonkeyGene.Core/Pipeline/WriteRunner.cs:345`
  - `CHANGELOG.md` (Unreleased)
  - `.github/workflows/ci.yml`: `--minimum-expected-tests` and the comment above it.
  - Any test that reads `.Authorizers`: `grep -rn "\.Authorizers" tests`.
- Delete: `src/LittleMonkeyGene.Core/Model/BaseAuthorize{T,TBase}.cs`.

**Interfaces:**
- Consumes: `OperationScope(IServiceProvider Services, DbContext DbContext, ClaimsPrincipal User)` with `Items` and `Invocation`.
- Produces:
  - `internal delegate ValueTask<HookResult> AuthorizeHook(AuthorizeContext context);`
  - `internal sealed class Authorizers` with:
    - `internal int Count { get; }`
    - `internal void Add(Func<IServiceProvider, AuthorizeHook> resolve)`
    - `internal ValueTask<Problem?> RunAsync(Type entityType, Operation operation, OperationScope scope, CancellationToken cancellationToken)`: returns `null` without building a context when `Count == 0`; resolves one authorizer at a time, in registration order; returns the first rejection's `Problem`.
  - `internal static class HookContexts` in Contexts with:
    - `internal static AuthorizeContext Authorize(OperationScope scope, Type entityType, Operation operation, CancellationToken cancellationToken)`
    - `internal static ReadContext Read(OperationScope scope, Type entityType, IReadOnlyList<NavigationHop> path, Operation operation, CancellationToken cancellationToken)`
    - `internal static WriteContext<T> Write<T>(OperationScope scope, Operation operation, CancellationToken cancellationToken) where T : class`
  - Each factory method sets `User`, `DbContext`, `EntityType` (`typeof(T)` for `Write`), `CancellationToken`, `Items` and `Invocation` from the scope, plus its own members. `WriteRunner`'s `db` is `scope.DbContext` (WriteRunner.cs:312), so `Write<T>` reads it from the scope.

- [ ] **Step 1: Add `AuthorizeHook`, `Authorizers` and `HookContexts`**

`Authorizers.RunAsync` builds its context with `HookContexts.Authorize`.

- [ ] **Step 2: Use them for entities and operations**

- `EntityBinding<T>.Authorizers` becomes `Authorizers`, and `AuthorizeAsync` becomes `=> Authorizers.RunAsync(typeof(T), operation, scope, cancellationToken)`.
- `EntityBuilder<T>.Authorize<THook>` adds `static services => services.GetRequiredService<THook>().Authorize`.
- `BaseAuthorize<TBase, THook>` adds the same method group. `IAuthorize<TBase>.Authorize` takes the non-generic `AuthorizeContext`, so no cast or view is needed.
- `OperationBinding<TOp>`:
  - It holds an `Authorizers`.
  - `HasAuthorizers` becomes `Authorizers.Count > 0`.
  - `AuthorizeAsync` becomes `=> Authorizers.RunAsync(OperationType, Operation.Invoke, scope, cancellationToken)`.
  - `OperationBuilder` adds the method group the same way.
- Replace `NewReadContext` with `HookContexts.Read`, and the object initializer at `WriteRunner.cs:345` with `HookContexts.Write<T>(scope, operation.Operation, ct)`.

- [ ] **Step 3: Delete `BaseAuthorize{T,TBase}.cs`, then build and run the authorization tests**

Run: `dotnet build -c Release` (0 warnings).

Run and expect PASS:
- `dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*BaseHookTests"`. Two base authorizer tests are pinned: the denial carries its problem, and a rejection stops the later authorizers.
- `--filter-class "*Authoriz*"`
- `--filter-class "*CoreFolderDependencyTests"`. Handle a vanished cause as in Task 2, Step 6.

- [ ] **Step 4: Check that no adapter or old aggregate remains**

Run: `grep -rnE "Base(Before|Around|After)(Insert|Update|Delete)(Committed)?<T, TBase>|BaseValidate<T, TBase>|BaseAuthorize<T, TBase>|HasUpdateHooks|HasDeleteHooks|HasInsertSteps|First(Update|Delete)HookType|new (AuthorizeContext|ReadContext|WriteContext<)" src tests --include=*.cs`

Expected: matches only inside `HookContexts.cs` (the three `new` expressions), in `WriteContext<T>.As<TBase>()`, and in tests that build contexts directly.

- [ ] **Step 5: Run the full solution with coverage, as CI does**

Run: `dotnet test -c Release --coverage --coverage-output-format cobertura --results-directory /tmp/lmg-cov`

Expected: all pass. The architecture test reads the embedded Core image, which must work under instrumentation. Note the total test count from the output.

- [ ] **Step 6: Update the CI floor and the CHANGELOG**

- In `.github/workflows/ci.yml`, set `--minimum-expected-tests` to (total − 10) and the comment's total to the total.
- In `CHANGELOG.md` Unreleased, add one entry in the style of the existing #37 entry: "Core: hooks registered against a base type or interface run through a delegate made at registration instead of fourteen adapter classes; order, resolution and logging are unchanged ([issue 38](https://github.com/NocoreNL/little-monkey-gene/issues/38))."

- [ ] **Step 7: Commit**

```bash
git add -A src/LittleMonkeyGene.Core tests .github/workflows/ci.yml CHANGELOG.md
git commit -m "core: authorizers are delegates with one shared loop, and hook contexts are built in one place"
```
