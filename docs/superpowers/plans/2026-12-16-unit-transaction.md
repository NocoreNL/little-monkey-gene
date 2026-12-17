# One Unit-Transaction Driver Implementation Plan (issue #39)

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Write the transaction protocol once, for both actions and standalone writes. Make the tracker snapshot a real type. Make `FunctionRunner` and `ActionRunner` peers over shared operation steps. Give `OperationRunner` a scope-source strategy instead of two nullable fields.

**Architecture:**
- **Tracker snapshot.** `TrackerSnapshot` (Pipeline) replaces `WriteRunner.Snapshot`/`Restore` and the bare `List<(EntityEntry, PropertyValues)>`.
- **Transaction driver.** `UnitTransaction<TResult>` (Pipeline) is an abstract template-method class. It holds the protocol:
  - snapshot, execution strategy, and per attempt: restore, reset the unit, begin the transaction, run the attempt, rethrow a swallowed poison, resolve the problem, then either roll back or save, complete and commit;
  - map a `DbUpdateException`;
  - after commit: the queued write hooks, the subclass's committed step, then the queued leaves.
- **Who uses the driver.**
  - An action subclasses it, in Operations.
  - A standalone write runs as a unit of one write: `WriteRunner` keeps its preamble (pending-changes rule, check, authorization, context) and runs its unit body inside a write subclass of the driver.
  - A write inside an action still runs the unit body directly.
- **Shared operation steps.** `OperationSteps` (Operations/Running) holds the steps both runners use. An `OperationMode` value replaces the `action ? … : …` branches.
- **Scope source.** `OperationRunner` delegates to a `ScopeSource`, either `OwnedScopes` or `RequestScope`, in InProcess.

**Tech Stack:** .NET 11, C#, EF Core (execution strategies, transactions), xUnit on Microsoft.Testing.Platform, AwesomeAssertions.

**Spec:** GitHub issue #39, "The transaction protocol is written twice, in WriteRunner and ActionRunner" (`gh issue view 39 -R NocoreNL/little-monkey-gene`). Line numbers below are approximate (main after #38); the code is the authority.

## Global Constraints

- **No observable behaviour changes.** The retry and rollback tests must pass unchanged. In particular these, in `tests/LittleMonkeyGene.Core.Tests`:
  - `UnitWriteTests`, `ActionTests`, `ActionRetryTests`, `ActionApiWriteTests`
  - `InsertPipelineTests`, `UpdatePipelineTests`, `ReplacePipelineTests`, `DeletePipelineTests`
  - `ConcurrencyTests`, `HookResolutionTests`, `HiddenPropertyWriteTests`, `RequestScopeTests`, `InProcessInsertTests`

  A test may change only where it reaches an internal member this plan renames or removes. That change must leave its assertions intact.
- **Pending changes.** The rule stays as it is.
  - A standalone write refuses pending changes before `Check` and authorization, with `"The database context has pending changes, which {phrase} '{SetName}' would save without their hooks. Save or discard them before the {noun}."`.
  - A write inside a unit calls `ThrowIfPoisoned`, then flushes through the poisoning save.
  - An action refuses after its authorization, with `"The DbContext has pending changes. Save or discard them before invoking the action {name}."`.
- **Order after commit.** Queued write hooks run in write order, then the action's callbacks (each in try/log `AfterCommitCallbackFailed`), then the queued leaves, then shaping.
  - For a standalone write: committed hooks, then `Leave`.
  - On a rollback, nothing queued runs.
- **Problem precedence in an attempt.** The body's problem, then `unit.FailedProblem`, then the action's result authorization.
  - A save failure the body swallowed (`unit.PoisonedWith`) is rethrown with `ExceptionDispatchInfo` only when the body returned no problem.
  - A rejection is returned, never thrown, so it is never retried.
- **Save failures.** A `DbUpdateException` is mapped once, after the strategy gives up, through `WriteRunner.SaveFailed(exception, unit.PoisonedBy ?? <direct-changes name>, logger)`.
  - The direct-changes name is `$"the direct changes of action {name}"` for an action and the set name for a standalone write.
  - The exception is logged exactly once. The tests assert single log entries.
- **Authorization runs outside the retried lambda.** A write's `Check` and authorization run once per write; an action's operation authorization runs once per invocation. Locate, `AuthorizeTouchedAsync` and the action's result authorization run per attempt, as today.
- **Retry state.** Each attempt starts by restoring the snapshot and then calling `unit.ResetAttempt()`, in that order.
  - The `WriteContext<T>` is still built once per write, outside the strategy, with the outer token.
  - The attempt runs with the strategy's attempt token.
- **Loggers are unchanged.**
  - Standalone writes use the logger they are given.
  - Writes inside an action get `null` from `UnitCaller`.
  - The action uses `IOperationCaller.Logger`, and `FunctionRunner` uses `scope.Logger`.
- **Core folder architecture test.** It lives in `tests/LittleMonkeyGene.Core.Tests/Architecture/CoreFolderDependencyTests.cs`.
  - No new upward folder edge, and no new *target type* on an existing upward edge.
  - When code moves between types, a cause may be renamed: for example `"FunctionRunner -> IApiCaller"` becomes `"OperationSteps -> IApiCaller"`. Each rename is listed in the task report.
  - A cause that disappears is removed. An edge left with no causes is removed.
- **Trimming and AOT.** No reflection and no `MakeGenericType`. Annotate with `[DynamicallyAccessedMembers(Trimming.EntityMembers)]` where the compiler asks (IL2091).
- **Build rules.** Warnings are errors; StyleCop applies. XML docs are required on every new or changed member. One type per file, and a generic type's file name is `Name{T}.cs`.
- **Tests and commits.** Tests use AwesomeAssertions. Commits end with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. CI `--minimum-expected-tests` stays at the total minus 10, and the comment above it names the total.

## Review Focus

1. **A standalone write retried by the execution strategy.** Its authorizers must run once, not once per attempt. Its committed hooks run once, after the final attempt, and nothing is logged for the transient failure. Task 1 adds a pinning test for the authorizer count. `Transient_save_failure_is_retried_before_it_becomes_a_problem` covers the log.
2. **A standalone insert retried with a generated key.** The key is reset per attempt by two mechanisms: `LocateAsync` re-running, and the unit's `OnRetry`. The result must still be one row with the generated key. This is pinned by `Retry_does_not_reuse_generated_key` and `Retried_insert_stores_the_step_value_and_returns_the_default`.
3. **A standalone write whose insert is refused for pending changes, before the locate.** The caller's object must stay untouched (`CallerItem` is null), and no transaction is opened. This is pinned by `Insert_refused_for_pending_changes_leaves_the_hosts_object_untouched`. Task 1 adds a test that the authorizer did not run.
4. **An action retried after its body swallowed a failed save.** It must rethrow the original exception type, so that a transient one is retried, and the log must name the poisoning set. Pinned by `Body_that_catches_a_failed_save_cannot_go_on_and_answers_the_save_failure`. Task 1 adds a test that an action's operation authorizers run once across a retry.
5. **A write's committed hook that starts an action on the same context.** The reentrancy case named in the remarks at `WriteRunner.cs:42-51`: `Leave` must still run after that hook returns, not before. The driver's order of committed hooks, then committed step, then leaves keeps this, and the task review checks it.

---

### Task 1: Pin authorization counts across retries and the pending-changes ordering

Characterization tests only. They must pass on the current code. No production change.

**Files:**
- Create: `tests/LittleMonkeyGene.Core.Tests/TransactionProtocolTests.cs`
- Read for fixtures:
  - `tests/LittleMonkeyGene.Core.Tests/InsertPipelineTests.cs` (`Retry_does_not_reuse_generated_key`, with `retrying: true`)
  - `tests/LittleMonkeyGene.Core.Tests/Operations/ActionRetryTests.cs` (the retrying action fixture)
  - `tests/LittleMonkeyGene.Core.Tests/RequestScopeTests.cs` (pending changes)

**Interfaces:**
- Consumes: the public `EntityBuilder` registrations and the operation and action registration the fixtures above use.
- Produces: nothing later tasks call.

- [ ] **Step 1: Write the tests.** Count with a per-test recorder in the container, never with static state.
  - `A_standalone_write_retried_by_the_strategy_authorizes_once`. Fixture: retrying context, an `Authorize<…>` that records `"authorize"`, and a before-insert step that throws `TransientTestException` on the first attempt only (as in `InsertPipelineTests`). Insert succeeds. Assert: the recorder has exactly one `"authorize"`, and the committed hook (`AfterInsertCommitted`) recorded once.
  - `A_standalone_update_retried_by_the_strategy_authorizes_once`: the same, for an update.
  - `An_action_retried_by_the_strategy_authorizes_its_operation_once`. Fixture: the retrying action fixture of `ActionRetryTests`, plus an operation authorizer that records. Assert: the body ran twice, and `"authorize"` was recorded once.
  - `A_write_refused_for_pending_changes_runs_no_authorizer`. Fixture: an authorizer that records, and a host change left pending on the context. Assert: the write throws `InvalidOperationException` with the message `*pending changes*`, and the recorder is empty.
  - `An_action_refused_for_pending_changes_has_already_authorized`. Fixture: an operation authorizer that records, and a pending host change. Assert: the action throws with the exact message `"The DbContext has pending changes. Save or discard them before invoking the action {name}."` (with the test's action name), and the recorder holds one `"authorize"`. This pins the deliberate difference.

- [ ] **Step 2: Run on current code and expect PASS.**

  Run: `dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*TransactionProtocolTests"`

  Expected: all pass. If one fails, the test is wrong about today's behaviour: fix the test.

- [ ] **Step 3: Commit.**

```bash
git add tests/LittleMonkeyGene.Core.Tests/TransactionProtocolTests.cs
git commit -m "test: pin how often writes and actions authorize across retries, and where pending changes are refused"
```

---

### Task 2: `TrackerSnapshot`

**Files:**
- Create: `src/LittleMonkeyGene.Core/Pipeline/TrackerSnapshot.cs`
- Create: `tests/LittleMonkeyGene.Core.Tests/TrackerSnapshotTests.cs`
- Modify:
  - `src/LittleMonkeyGene.Core/Pipeline/WriteRunner.cs`: remove `Snapshot` (lines ~103-104) and `Restore` (~113-130), and update their uses at ~354, 362, 369, 382, 404 and 409.
  - `src/LittleMonkeyGene.Core/Operations/Running/ActionRunner.cs`: lines ~86, 175, 202 and 220. Its `AttemptAsync` takes `TrackerSnapshot`, not the list.

**Interfaces:**
- Produces: `internal sealed class TrackerSnapshot` with:
  - `internal static TrackerSnapshot Take(DbContext db)`: clones `CurrentValues` of every tracked entry, as `Snapshot` does today.
  - `internal void Restore()`: the body of today's `Restore`. It detaches entries not in the snapshot (by reference equality on the entity), and sets each snapshot entry's current and original values to the snapshot values, with state `Unchanged`.

  The XML remarks keep today's statement that the snapshot is taken when every entry is `Unchanged`.

- [ ] **Step 1: Write `TrackerSnapshotTests`.** Use the `ShopDb` fixture.
  - `Restore_detaches_what_was_added_after_the_snapshot`. Take a snapshot, add a new entity, restore. Assert: the context's `ChangeTracker.Entries()` does not contain it.
  - `Restore_puts_changed_values_back_and_marks_the_entry_unchanged`. Load an entity, take a snapshot, change a property, restore. Assert: the property has its old value and the state is `Unchanged`.
  - `Restore_brings_back_an_entry_deleted_after_the_snapshot`. Load, snapshot, `Remove`, restore. Assert: state `Unchanged`.

- [ ] **Step 2: Run them and expect a compile failure** (`TrackerSnapshot` does not exist).

  Run: `dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*TrackerSnapshotTests"`

- [ ] **Step 3: Implement `TrackerSnapshot`** and switch both runners to it.

- [ ] **Step 4: Run the new tests and the pins.** Expect PASS:
  - `dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*TrackerSnapshotTests"`
  - `--filter-class "*UnitWriteTests"`
  - `--filter-class "*ActionTests"`
  - `--filter-class "*RequestScopeTests"`

- [ ] **Step 5: Commit.**

```bash
git add -A src/LittleMonkeyGene.Core tests/LittleMonkeyGene.Core.Tests
git commit -m "core: the tracker snapshot is a type of its own"
```

---

### Task 3: Shared operation steps; `FunctionRunner` and `ActionRunner` as peers

**Files:**
- Create: `src/LittleMonkeyGene.Core/Operations/Running/OperationSteps.cs`
- Create: `src/LittleMonkeyGene.Core/Operations/Running/OperationMode.cs`
- Modify:
  - `src/LittleMonkeyGene.Core/Operations/Running/FunctionRunner.cs`
  - `src/LittleMonkeyGene.Core/Operations/Running/ActionRunner.cs`
  - `src/LittleMonkeyGene.Core/InProcess/QuerySource.cs:194`, only if `RunBodyAsync` moves. It stays on `FunctionRunner`.
  - `tests/LittleMonkeyGene.Core.Tests/Architecture/CoreFolderDependencyTests.cs`: cause renames only.

**Interfaces:**
- Produces: `internal sealed class OperationMode` with two static instances, `Function` and `Action`. Its properties replace every `action ? … : …` branch and every `call.Operation.Kind == OperationKind.Action` check in `BoundTarget` and `ShapeAsync`:
  - `internal OperationKind Kind { get; }`
  - `internal string Noun { get; }`: `"function"` or `"action"`, used in messages.
  - `internal Operation Place { get; }`: `Operation.Read` or `Operation.Update`.
  - `internal bool TracksTarget { get; }`: false or true. It drives `tracked:`, `AsTracking`, and `topLevelRead: !TracksTarget`.
  - `internal bool AnswersWithoutSelection { get; }`: false or true. This is today's branch at `FunctionRunner.cs:~319`, where an action answers without the selection plus a `SelectionProblem`.
  - `internal static OperationMode Of(OperationKind kind)`
- Produces: `internal static class OperationSteps`. These members move here from `FunctionRunner` with their bodies; their signatures are unchanged unless listed:
  - `AuthorizeAsync(ApiModel, OperationScope, OperationBinding, Operation boundOperation, CancellationToken)`
  - `Open(ApiModel, OperationScope, OperationState)`
  - `FindTargetAsync(…)`: gains a final `OperationMode mode` parameter before the token.
  - `AuthorizeTouchedAsync(…)`
  - `AuthorizeResultAsync(…)`
  - `ShapeAsync(ApiModel, OperationScope, OperationCall, object? value, bool resultAuthorized, CancellationToken)`: reads `OperationMode.Of(call.Operation.Kind)`.
  - `ResultBinding`
  - The nested visitors `BoundTarget`, which takes the mode, and `Reread`.
  - The shared entry: `internal static Task<ApiResult<OperationOutcome>> RunAsync(IOperationCaller outer, OperationCall call, OperationKind kind, Func<ApiModel, OperationScope, CancellationToken, Task<ApiResult<OperationOutcome>>> execute, CancellationToken cancellationToken)`. It does the null checks, the kind check with the message `"The operation {Name} is not a {noun}."`, `call.Validate()`, `outer.RunAsync(static (_, _) => null, …)` and the result mapping.

  Use the exact return type that today's `ExecuteAsync` methods return. Each runner keeps its own extra checks before calling it: the function keeps the `ResultShape.Query` refusal, and the action keeps capturing `outer.Logger` into its execute lambda.
- `FunctionRunner` keeps `RunAsync`, `RunBodyAsync` and `ExecuteAsync`. `ActionRunner` keeps `RunAsync`, `ExecuteAsync`, `AttemptAsync`, `RunBodyAsync` and `CommittedToken`. Neither calls a member of the other.

- [ ] **Step 1: Add `OperationMode`, move the shared members into `OperationSteps`, and point both runners at it.** Keep every message text and every ordering exactly as it is.

- [ ] **Step 2: Build.**

  Run: `dotnet build -c Release`. Expected: 0 warnings.

- [ ] **Step 3: Run the architecture test and update the causes.**

  Run: `dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*CoreFolderDependencyTests"`

  Rename the causes whose source type changed, for example `FunctionRunner -> …` to `OperationSteps -> …`. Remove causes that disappeared. The set of target types on `Operations -> InProcess` must not grow; if it would, stop and report NEEDS_CONTEXT. List every rename in the report.

- [ ] **Step 4: Run the operation tests.** Expect PASS:
  - `dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*FunctionTests"`
  - `--filter-class "*ActionTests"`
  - `--filter-class "*ActionRetryTests"`
  - `--filter-class "*ComposableFunctionTests"`
  - `--filter-class "*InvocationContextTests"`

  Then run the whole Core test project once. Expected: all pass.

- [ ] **Step 5: Commit.**

```bash
git add -A src/LittleMonkeyGene.Core tests/LittleMonkeyGene.Core.Tests
git commit -m "core: functions and actions share their operation steps, and neither runner calls the other"
```

---

### Task 4: `UnitTransaction<TResult>`: one transaction driver for actions and standalone writes

**Files:**
- Create: `src/LittleMonkeyGene.Core/Pipeline/UnitTransaction{TResult}.cs`
- Create: `src/LittleMonkeyGene.Core/Pipeline/WriteTransaction{T}.cs`
- Create: `src/LittleMonkeyGene.Core/Operations/Running/ActionTransaction.cs`
- Modify:
  - `src/LittleMonkeyGene.Core/Pipeline/WriteRunner.cs`: split `RunWriteAsync` into its preamble and its unit body, and delete the standalone branch (~381-432).
  - `src/LittleMonkeyGene.Core/Operations/Running/ActionRunner.cs`: `ExecuteAsync` uses `ActionTransaction`, and `AttemptAsync` goes.
- Test: no new tests. Tasks 1 and 2 and the Global Constraints list are the pins.

**Interfaces:**
- Consumes:
  - `TrackerSnapshot` (Task 2)
  - `UnitOfWork`: `ResetAttempt`, `PoisonedWith`, `PoisonedBy`, `FailedProblem`, `AfterCommit` (`List<Func<ILogger?, Task>>`), `Leaving` (`List<Action>`)
  - `WriteRunner.SaveFailed(DbUpdateException, string, ILogger?)`
- Produces: `internal abstract class UnitTransaction<TResult> where TResult : class`, in Pipeline.
  - `protected UnitTransaction(DbContext db, UnitOfWork unit, ILogger? logger)`
  - `protected abstract string DirectChanges { get; }`: the name a failed save that no write poisoned is logged under.
  - `protected abstract Task<(Problem? Problem, TResult? Result)> AttemptAsync(CancellationToken attemptToken)`: one attempt's work inside the transaction, before the final save.
  - `protected virtual ValueTask<Problem?> AuthorizeResultAsync(CancellationToken attemptToken)`: defaults to `null`. It runs only when neither the attempt nor the unit has a problem.
  - `protected virtual Task<TResult> CompleteAsync(TResult result, CancellationToken attemptToken)`: defaults to returning `result`. It runs after the final save and before the commit; the action reads its bound target's token here.
  - `protected virtual Task CommittedAsync(TResult result, CancellationToken cancellationToken)`: defaults to a completed task. It runs after the queued write hooks and before the queued leaves; the action runs its callbacks here, with the outer token.
  - `internal async Task<(Problem? Problem, TResult? Result)> RunAsync(CancellationToken cancellationToken)`. The protocol:
    1. `var snapshot = TrackerSnapshot.Take(db)`.
    2. `db.Database.CreateExecutionStrategy().ExecuteAsync(async attemptToken => …, cancellationToken)`. Each attempt runs:
       - `snapshot.Restore()`
       - `unit.ResetAttempt()`
       - `await using var transaction = await db.Database.BeginTransactionAsync(attemptToken)`
       - inside `try`:
         - `(problem, result) = await AttemptAsync(attemptToken)`.
         - If `problem is null && unit.PoisonedWith is { } swallowed`, then `ExceptionDispatchInfo.Throw(swallowed)`.
         - `problem ??= unit.FailedProblem ?? await AuthorizeResultAsync(attemptToken)`.
         - If there is a problem: `await transaction.RollbackAsync(attemptToken)`, `snapshot.Restore()`, and return `(problem, null)`.
         - If `db.ChangeTracker.HasChanges()`, then `await db.SaveChangesAsync(attemptToken)`. This plain save does not poison.
         - `result = await CompleteAsync(result!, attemptToken)`, then `await transaction.CommitAsync(attemptToken)`, and return `(null, result)`.
       - `catch`: `snapshot.Restore()` and rethrow.
    3. `catch (DbUpdateException exception)` around the strategy returns `(WriteRunner.SaveFailed(exception, unit.PoisonedBy ?? DirectChanges, logger), null)`.
    4. With a problem, return it.
    5. Otherwise:
       - `foreach (var committed in unit.AfterCommit) await committed(logger)`
       - `await CommittedAsync(result!, cancellationToken)`
       - `foreach (var leave in unit.Leaving) leave()`
       - return `(null, result)`

    This order is the action's protocol today. A standalone write keeps its own observable order, because its unit has exactly one write, and that write's committed hook and leave are queued.
- Produces: `internal sealed class WriteTransaction<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T> : UnitTransaction<WriteResult> where T : class`, in Pipeline.
  - It is built from the operation, the `WriteContext<T>`, the scope with the unit set, the logger, and the unit.
  - `DirectChanges` is `operation.Binding.SetName`.
  - `AttemptAsync` runs the unit body from WriteRunner (below) with the attempt token and returns `(result.Problem, result)`.

  `WriteResult` is a sealed record, so it satisfies `class`.
- Produces: `internal sealed class ActionTransaction : UnitTransaction<…>`, in Operations/Running. It holds today's `AttemptAsync` body steps (run the body, read the token, authorize the result) and its callbacks:
  - `DirectChanges` is `$"the direct changes of action {operation.Name}"`.
  - `AttemptAsync` is `RunBodyAsync`.
  - `AuthorizeResultAsync` is `OperationSteps.AuthorizeResultAsync`.
  - `CompleteAsync` reads the bound target's token through `CommittedToken` when the body has a target.
  - `CommittedAsync` runs the body's callbacks, each in try/catch, logging `Log.AfterCommitCallbackFailed`.

  `ActionRunner.ExecuteAsync` keeps authorization, the pending-changes refusal and shaping, in today's order around `new ActionTransaction(…).RunAsync(ct)`.
- WriteRunner after this task:
  - `RunWriteAsync` does the preamble unchanged: pending-changes rule (refuse without a unit, flush with one), `Check`, `AuthorizeAsync`, then `HookContexts.Write`.
  - With a unit, it runs the unit body directly, as today: per-write snapshot, `RunUntilCommitAsync`, restore on a rejection or exception, and queue the committed hook and `Leave`.
  - Without a unit, it creates `new UnitOfWork(operation.Binding.SetName)`, runs `new WriteTransaction<T>(operation, context, scope with { Unit = unit }, logger, unit).RunAsync(ct)`, and maps the outcome to a `WriteResult`.
  - The unit body becomes a private method: `RunInUnitAsync<T>(WriteOperation<T> operation, WriteContext<T> context, OperationScope scope, CancellationToken ct) → Task<WriteResult>`, with `scope.Unit` non-null. Both paths call it.
  - `Leave` and `LeaveCallerItem` stay. `RunAsync`'s handling of the caller's object stays.

- [ ] **Step 1: Add `UnitTransaction<TResult>` and `WriteTransaction<T>`, and rework `WriteRunner`.** Build, then run these and expect PASS:
  - `dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*InsertPipelineTests"`
  - `--filter-class "*UpdatePipelineTests"`
  - `--filter-class "*ReplacePipelineTests"`
  - `--filter-class "*DeletePipelineTests"`
  - `--filter-class "*ConcurrencyTests"`
  - `--filter-class "*UnitWriteTests"`
  - `--filter-class "*TransactionProtocolTests"`
  - `--filter-class "*HookResolutionTests"`
  - `--filter-class "*RequestScopeTests"`
  - `--filter-class "*HiddenPropertyWriteTests"`

- [ ] **Step 2: Add `ActionTransaction` and move `ActionRunner` onto it.** Run these and expect PASS:
  - `--filter-class "*ActionTests"`
  - `--filter-class "*ActionRetryTests"`
  - `--filter-class "*ActionApiWriteTests"`
  - `--filter-class "*TransactionProtocolTests"`
  - `--filter-class "*HiddenPropertyWriteTests"`
  - `--filter-class "*CoreFolderDependencyTests"`

  For the architecture test, handle a renamed or vanished cause as in Task 3.

- [ ] **Step 3: Check that the protocol is written once.**

  Run: `grep -rn "CreateExecutionStrategy\|BeginTransactionAsync" src --include=*.cs`

  Expected: one match each, both in `UnitTransaction{TResult}.cs`.

- [ ] **Step 4: Run the whole Core test project.** Expected: all pass.

- [ ] **Step 5: Commit.**

```bash
git add -A src/LittleMonkeyGene.Core tests/LittleMonkeyGene.Core.Tests
git commit -m "core: actions and standalone writes run through one unit-transaction driver"
```

---

### Task 5: A scope source for `OperationRunner`; finish

**Files:**
- Create in `src/LittleMonkeyGene.Core/InProcess/`:
  - `ScopeSource.cs`
  - `OwnedScopes.cs`
  - `RequestScope.cs`
- Modify:
  - `src/LittleMonkeyGene.Core/InProcess/OperationRunner.cs`
  - `CHANGELOG.md` (Unreleased)
  - `.github/workflows/ci.yml`: `--minimum-expected-tests` and the comment above it.

**Interfaces:**
- Produces: `internal abstract class ScopeSource` with:
  - `internal abstract IServiceScopeFactory ScopeFactory { get; }`: for `ReadEntityModel`.
  - `internal abstract Task<TResult> RunAsync<TResult>(object runner, ClaimsPrincipal user, IReadOnlyList<(Type Type, object Value)> values, Func<IServiceProvider, Task<TResult>> run)`
  - `internal abstract IServiceProvider Enter(object runner, ClaimsPrincipal user, IReadOnlyList<(Type Type, object Value)> values)`
- `OwnedScopes(IServiceScopeFactory scopes)`:
  - `RunAsync` creates an async scope, runs inside `await using`, and disposes it.
  - `Enter` throws `InvalidOperationException("Only a runner of a request scope can enter it.")`.
  - `ScopeFactory` is `scopes`.
- `RequestScope(IServiceProvider requestServices)`:
  - `RunAsync` calls `RequestCallers.Enter(requestServices, runner, user, values)`, then `run(requestServices)`, and never disposes.
  - `Enter` calls `RequestCallers.Enter(…)` and returns `requestServices`.
  - `ScopeFactory` is `requestServices.GetRequiredService<IServiceScopeFactory>()`.
- `OperationRunner<TContext>` keeps both constructors with their signatures and XML docs; each one sets a single `private readonly ScopeSource _source`.
  - `RunAsync` becomes `_source.RunAsync(this, user, values, services => RunInScopeAsync(services, …))`.
  - `EnterAsync` becomes `var services = _source.Enter(this, user, values); await ApplyCallerContextsAsync(services, …)`.
  - `ReadEntityModel` uses `_source.ScopeFactory`.
  - No other branch on the mode remains.

- [ ] **Step 1: Add the three types and switch `OperationRunner` to them.**

- [ ] **Step 2: Build, then run the scope and request tests.** Expect PASS:
  - `dotnet build -c Release`
  - `dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*RequestScopeTests"`
  - `--filter-class "*InProcessInsertTests"`
  - `--filter-class "*CoreFolderDependencyTests"`

- [ ] **Step 3: Run the full solution with coverage, as CI does.**

  Run: `dotnet test -c Release --coverage --coverage-output-format cobertura --results-directory /tmp/lmg-cov`

  Expected: all pass. Note the total.

- [ ] **Step 4: Update the CI floor and the CHANGELOG.**
  - Set the floor to the total minus 10, and set the comment's total.
  - Add one CHANGELOG entry under Unreleased, in the style of the #38 entry: "Core: actions and standalone writes share one transaction driver (snapshot, execution strategy, transaction, rollback, save-failure mapping, after-commit hooks); functions and actions share their operation steps; behaviour is unchanged ([issue 39](https://github.com/NocoreNL/little-monkey-gene/issues/39))."

- [ ] **Step 5: Commit.**

```bash
git add -A src/LittleMonkeyGene.Core .github/workflows/ci.yml CHANGELOG.md
git commit -m "core: the operation runner gets its scopes from a scope source"
```
