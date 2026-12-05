# Update and Delete, Plan 1: Core and Generator Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Core runs update, replace and delete with the full hook contract and optimistic concurrency (shadow tokens included), the in-process caller offers `UpdateAsync`, `ReplaceAsync` and `DeleteAsync`, and the generator wires the eight new hook interfaces.

**Architecture:** The transaction loop of `InsertOperation<T>` becomes one `WriteRunner` driven by a per-operation `WriteOperation<T>`; insert moves onto it first, unchanged in behaviour. Update, replace and delete are three more `WriteOperation<T>` subclasses that locate their target through the root filters on a tracked query. Concurrency tokens are opaque `ConcurrencyToken` values read with `EF.Property<object>` beside each entity. Plan 2 (OData) and plan 3 (GraphQL) follow on the interfaces this plan ships.

**Tech Stack:** .NET 11 (SDK from `global.json`), EF Core 11 with SQLite in tests, Roslyn incremental generators (netstandard2.0), xUnit v3 on Microsoft.Testing.Platform, AwesomeAssertions.

**Spec:** the vault note *Update and Delete Design* (`~/Library/Mobile Documents/iCloud~md~obsidian/Documents/little-monkey-gene-vault/Update and Delete Design.md`, approved 2026-12-05). Background: *Hook Pipeline Design* ("Steps", "Wrappers", "Pipeline stages", "What the design must keep possible").

## Global Constraints

- Branch `feature/update-delete` from `main` (9a49342).
- Warnings are errors, StyleCop applies, every member of a `src` project has XML documentation. `dotnet build` ends with 0 warnings after every task.
- No reflection on a request path: no `MakeGenericMethod`, `MakeGenericType` or `Expression.Lambda(body, params)` without a closed delegate type. `build/check-publish-warnings.sh` must stay clean on the trimmed and AOT publish of the sample.
- Core stays free of OData, Hot Chocolate and ASP.NET Core types.
- A hidden target and a missing key give the same `Problem`: kind `NotFound`, message `"There is no {SetName} with key {key}."` (one helper, used by update, replace and delete).
- Every write keeps insert's guarantees: refuses a context with pending changes (`InvalidOperationException`), runs inside the execution strategy with one explicit transaction, restores the change tracker after a rejection or exception, runs after-commit hooks outside the transaction and logs their failures.
- Save failures, for every write including insert: `DbUpdateConcurrencyException` → `ProblemKind.PreconditionFailed`, message `"The entity was changed by someone else since it was read."`; any other `DbUpdateException` → `ProblemKind.Conflict`, message `"The change conflicts with data the database holds, such as a duplicate key or a row that still refers to this one."`. Both are logged with the exception through the pipeline logger.
- Tests: xUnit v3 with AwesomeAssertions, SQLite in memory. Run one class with `dotnet test --project tests/<Project> --filter-class "*<Class>"`; the whole suite with `dotnet test`.
- Commit messages: a lower-case area, a colon, a sentence; "(breaking: …)" where a public type or signature changes.
- `docs/api/` is generated; do not edit it.

## Review Focus

1. **An update that changes nothing the database stores** (an empty change list, or setting a value to what it already is). It must still authorize, locate and run the hooks, save nothing, and return the row with an unchanged token, never throw. Pinned in task 5 (`Empty_change_list_runs_hooks_and_saves_nothing`).
2. **A hook that edits a second entity during an update or delete** (an audit row in an after-step, a counter in a before-step). It is saved in the same transaction and rolled back with it on any later rejection. Pinned in task 5 (`After_step_changes_roll_back_with_a_later_rejection`).
3. **A key of the wrong type or arity** (`"5"` for an `int` key, one value for a composite key). It must be an `ArgumentException` naming the set and the expected key types, before any hook runs. Pinned in task 4 (`Key_of_wrong_type_throws`, `Key_of_wrong_arity_throws`).
4. **The same caller writing twice in a row with the token from the first write** (edit, then edit again). The token returned by the first update must be accepted by the second. Pinned in task 8 (`Token_from_an_update_is_accepted_by_the_next`).
5. **A delete wrapper that skips `next` but changes the target (soft delete) on an entity with a concurrency token.** The flag is saved, the token is still checked, and a stale token rejects it as `PreconditionFailed`. Pinned in task 8 (`Soft_delete_checks_the_token`).

## File Structure

| File | Change | Responsibility |
|---|---|---|
| `src/LittleMonkeyGene.Core/Pipeline/WriteRunner.cs` | Create | The shared transaction loop (moved out of `InsertOperation{T}.cs`) |
| `src/LittleMonkeyGene.Core/Pipeline/WriteOperation{T}.cs` | Create | What each write supplies to the runner |
| `src/LittleMonkeyGene.Core/Pipeline/InsertOperation{T}.cs` | Modify | Insert as a `WriteOperation<T>` |
| `src/LittleMonkeyGene.Core/Pipeline/UpdateOperation{T}.cs`, `ReplaceOperation{T}.cs`, `DeleteOperation{T}.cs` | Create | The three new writes |
| `src/LittleMonkeyGene.Core/Pipeline/TargetLocator{T}.cs` | Create | Tracked, filtered lookup by key; derived-type refusal |
| `src/LittleMonkeyGene.Core/Pipeline/WriteResult.cs`, `Log.cs` | Modify | Token in the result; new log events |
| `src/LittleMonkeyGene.Core/Writes/Changes{T}.cs`, `PropertyChange.cs`, `ConcurrencyToken.cs`, `Versioned{T}.cs`, `ConcurrencyTokens.cs` | Create | Public change list, token, versioned row; internal token reading |
| `src/LittleMonkeyGene.Core/Hooks/IBeforeUpdate.cs` … `IAfterDeleteCommitted.cs` (8 files) | Create | The new hook interfaces |
| `src/LittleMonkeyGene.Core/Contexts/WriteContext.cs` | Modify | `OriginalValues`, `ChangedProperties` |
| `src/LittleMonkeyGene.Core/Results/ProblemKind.cs` | Modify | `PreconditionFailed` |
| `src/LittleMonkeyGene.Core/Model/EntityBinding.cs`, `EntityBinding{T}.cs`, `EntityBuilder.cs`, `ApiModel.cs` | Modify | Hook lists, registration methods, write entry points |
| `src/LittleMonkeyGene.Core/InProcess/ApiCaller.cs`, `IApiCaller.cs`, `ApiQuery.cs`, `VersionedQuery{T}.cs` (new), `ApiResult.cs` | Modify / Create | The public surface |
| `src/LittleMonkeyGene.Core/Validation/ApiModelValidator.cs` | Modify | The cascade rule |
| `src/LittleMonkeyGene.OData/Http/ODataErrors.cs`, `InsertHandler.cs`; `src/LittleMonkeyGene.GraphQL/Execution/ProblemErrors.cs`, `GraphQLErrorCodes.cs`, `InsertResolver.cs` | Modify | Map `PreconditionFailed`; drop their own `DbUpdateException` handlers |
| `src/LittleMonkeyGene.Generators/Models/HookKind.cs`, `KnownNames.cs`, `Emitter.cs`, `Analyzers/CallerChainAnalyzer.cs` | Modify | New hook kinds, new terminals |
| `tests/LittleMonkeyGene.Core.Tests/Ledger/*` | Create | Fixture with tokens, owned reference, derived set, cascades |
| `tests/LittleMonkeyGene.Core.Tests/EfTranslationTests.cs`, `UpdatePipelineTests.cs`, `ReplacePipelineTests.cs`, `DeletePipelineTests.cs`, `ConcurrencyTests.cs`, `InProcessUpdateDeleteTests.cs`, `ChangesTests.cs`, `ConcurrencyTokenTests.cs` | Create | Tests per task |

---

### Task 0: Gate: key lookup and token reading translate without runtime generics

The design requires this probe before anything builds on it. The tests stay as regression tests.

**Files:**
- Create: `tests/LittleMonkeyGene.Core.Tests/Ledger/Model.cs`, `LedgerDb.cs`
- Create: `tests/LittleMonkeyGene.Core.Tests/EfTranslationTests.cs`
- Create: `src/LittleMonkeyGene.Core/Writes/ConcurrencyTokens.cs` (internal), `src/LittleMonkeyGene.Core/Pipeline/KeyPredicate.cs` (internal)

**Interfaces:**
- Produces, the fixture (namespace `LittleMonkeyGene.Core.Tests.Ledger`):
  - `Account { int Id; string Name; decimal Balance; Guid Version /* IsConcurrencyToken */; Address Address /* owned reference: string City */; List<Posting> Postings }`
  - `SavingsAccount : Account { decimal Rate }` with its own `DbSet<SavingsAccount> Savings` (TPH)
  - `Posting { int Id; int AccountId; decimal Amount }` with a shadow `long` property `"Stamp"` marked `IsConcurrencyToken()`; `Account.Postings` cascades (`Cascade`)
  - `LineItem { int OrderNo; int LineNo; string Text }` with composite key `(OrderNo, LineNo)`
  - `Branch { int Id; string Name; List<Account> Accounts }`; `Account.BranchId` with `DeleteBehavior.Restrict`
  - `LedgerContext : DbContext` with `Accounts`, `Savings`, `Postings`, `LineItems`, `Branches`; `LedgerDb.CreateSeeded()` / `NewContext(bool retrying = false)` as `ShopDb` does (same `RetryOnTransientTestException`).
- Produces, Core internals:
  - `static Expression<Func<T, bool>> KeyPredicate.For<T>(IReadOnlyList<IProperty> key, IReadOnlyList<object> values) where T : class`
  - `static IReadOnlyList<IProperty> ConcurrencyTokens.Of(IEntityType type)` — token properties in model order (`IProperty.IsConcurrencyToken`), shadow included
  - `static Expression<Func<T, object?[]>> ConcurrencyTokens.Reader<T>(IReadOnlyList<IProperty> tokens) where T : class` — `e => new object?[] { EF.Property<object>(e, "n1"), … }`

- [ ] **Step 1: Write the failing tests** in `EfTranslationTests`:
  - `Key_predicate_finds_by_int_key` — `Accounts.Where(KeyPredicate.For<Account>(key, [2]))` returns the account with `Id == 2`, and the logged SQL has a `WHERE` on `Id` (the predicate runs in the database, not on the client).
  - `Key_predicate_finds_by_composite_key` — `LineItems` with `[1, 2]` returns `Text == "1-2"`.
  - `Key_predicate_with_a_filter_on_top` — adding `Where(a => a.Name != "Second")` and key 2 returns nothing.
  - `Token_reader_reads_a_clr_token` — `Accounts.Select(ConcurrencyTokens.Reader<Account>(tokens))` returns the seeded `Version` of each row.
  - `Token_reader_reads_a_shadow_token` — the same for `Postings` returns the seeded `Stamp` values.
  - `Token_reader_beside_a_projection` — `Postings.Select(p => new { p.Id, Tokens = <reader body inlined> })` (built with the existing `ParameterReplacer.Inline`) returns both.
- [ ] **Step 2: Run them to see them fail** — `dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*EfTranslationTests"`; expected: compile errors for `KeyPredicate` and `ConcurrencyTokens`.
- [ ] **Step 3: Implement.** `KeyPredicate.For`: one `Expression.Equal` per key part between `Expression.Convert(EF.Property<object>(e, name), property.ClrType)` and `Expression.Constant(value, property.ClrType)`, joined with `AndAlso`, as `Expression.Lambda<Func<T, bool>>`. Reuse the closed `EF.Property<object>` `MethodInfo` taken from a C# template, as `KeyOrdering` does (move it to a shared internal `EfProperty` holder so both use one). `ConcurrencyTokens.Reader`: `Expression.NewArrayInit(typeof(object), …)` of `EF.Property<object>` calls.
- [ ] **Step 4: Run the tests.** Expected: PASS. If `Convert(EF.Property<object>)` does not translate, try `EF.Property<object>(e, n) == Constant((object)value)` (object equality) and keep whichever passes all six. If no form translates the shadow token, stop and report to Jan-Willem before task 8 (the design says so); tasks 1 to 7 do not depend on shadow tokens.
- [ ] **Step 5: Run the trimmed publish check locally** — `dotnet publish samples/LittleMonkeyGene.Samples.Shop -c Release -r osx-arm64 --self-contained -p:PublishTrimmed=true -o /tmp/lmg-trim 2>&1 | tee /tmp/lmg-trim.log && build/check-publish-warnings.sh /tmp/lmg-trim.log`. Expected: "No trim or AOT warnings."
- [ ] **Step 6: Commit** — `core: key predicates and concurrency-token readers built from closed EF.Property calls`.

### Task 1: The shared write runner, with insert on it

A pure refactor: no behaviour changes, no test changes.

**Files:**
- Create: `src/LittleMonkeyGene.Core/Pipeline/WriteRunner.cs`, `WriteOperation{T}.cs`
- Modify: `src/LittleMonkeyGene.Core/Pipeline/InsertOperation{T}.cs`
- Test: `tests/LittleMonkeyGene.Core.Tests/InsertPipelineTests.cs` (unchanged; it is the guard)

**Interfaces:**
- Produces (all internal):

```csharp
internal abstract class WriteOperation<T> where T : class
{
    protected WriteOperation(EntityBinding<T> binding, Operation operation);
    internal EntityBinding<T> Binding { get; }
    internal Operation Operation { get; }

    // Before authorization; no database access. Insert: the item-only rule.
    internal virtual Problem? Check(DbContext db) => null;

    // Once per attempt, inside the transaction. Insert: resets generated values and returns the item.
    internal abstract Task<(Problem? Problem, T? Target)> LocateAsync(WriteContext<T> context, OperationScope scope, CancellationToken ct);

    // Applies the caller's change to the located target (update, replace); fills context.OriginalValues/ChangedProperties.
    internal virtual void Apply(T target, WriteContext<T> context) { }

    internal abstract ValueTask<HookResult> BeforeAsync(T target, WriteContext<T> context, IServiceProvider services);
    internal abstract bool Validates { get; }
    internal abstract HookResult StageInnermost(T target, DbContext db);
    internal abstract WriteStep Wrap(T target, WriteContext<T> context, IServiceProvider services, WriteStep innermost);

    // Called before saving when the wrappers did not reach the innermost step.
    internal virtual void Unstaged(T target, DbContext db) { }

    internal abstract ValueTask<HookResult> AfterAsync(T target, WriteContext<T> context, IServiceProvider services);
    internal abstract Task CommittedAsync(T target, WriteContext<T> context, IServiceProvider services, ILogger? logger);
}

internal static class WriteRunner
{
    internal static Task<WriteResult> RunAsync<T>(WriteOperation<T> operation, OperationScope scope, ILogger? logger, CancellationToken ct) where T : class;
}
```

- `BeforeAsync`, `AfterAsync` and `CommittedAsync` loop over the operation's ordered hooks, stopping at the first rejection; one private helper per shape in `WriteOperation<T>` avoids writing the loop four times.

- [ ] **Step 1: Run the guard first** — `dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*InsertPipelineTests"`. Expected: PASS (baseline). Also run `--filter-class "*InProcessInsertTests"`.
- [ ] **Step 2: Move the loop.** `WriteRunner.RunAsync` holds what `InsertOperation<T>.RunAsync` does today, in this order: pending-changes check → `Check` → authorize with `operation.Operation` → build `WriteContext<T>` → capture tracker → execution strategy { transaction; `LocateAsync`; `Apply`; `BeforeAsync`; validators if `Validates`; wrappers around `StageInnermost`, tracking whether the innermost ran and calling `Unstaged` if not; save; `AfterAsync`; extra save if changes; commit } → `CommittedAsync`. Keep the comments of the current code where the code moves with them. `InsertOperation<T>` becomes `sealed class InsertOperation<T> : WriteOperation<T>`; `EntityBinding<T>.InsertAsync` calls `WriteRunner.RunAsync(new InsertOperation<T>(this, entity), …)`.
- [ ] **Step 3: Run the guard** — both classes from step 1, then `dotnet test`. Expected: PASS, the same test count as before.
- [ ] **Step 4: Commit** — `core: one write runner, with insert as its first operation`.

### Task 2: `PreconditionFailed` and save failures as problems

**Files:**
- Modify: `src/LittleMonkeyGene.Core/Results/ProblemKind.cs`, `Pipeline/WriteRunner.cs`, `Pipeline/Log.cs`
- Modify: `src/LittleMonkeyGene.OData/Http/ODataErrors.cs`, `Http/InsertHandler.cs`, `Edm/ODataLog.cs`
- Modify: `src/LittleMonkeyGene.GraphQL/Execution/ProblemErrors.cs`, `GraphQLErrorCodes.cs`, `InsertResolver.cs`
- Test: `tests/LittleMonkeyGene.Core.Tests/InsertPipelineTests.cs`, existing OData and GraphQL duplicate-key tests

**Interfaces:**
- Produces: `ProblemKind.PreconditionFailed` (appended after `Conflict`); OData maps it to `412` with code `"PreconditionFailed"`; GraphQL to `GraphQLErrorCodes.PreconditionFailed = "PRECONDITION_FAILED"`.

- [ ] **Step 1: Write the failing tests** in `InsertPipelineTests`:
  - `Duplicate_key_is_a_conflict` — insert a `Product` with `Id = 1` (seeded): `result.Problem!.Kind` is `Conflict`, the message is the `Conflict` message from Global Constraints, nothing stored, and the `RecordingLogger` has one error entry carrying a `DbUpdateException`.
  - `Concurrency_exception_at_save_is_precondition_failed` — a wrapper hook (`ThrowConcurrencyAround`, new in `Shop/InsertHooks.cs`) that throws `new DbUpdateConcurrencyException("x")` after `next`: kind `PreconditionFailed`, nothing stored.
- [ ] **Step 2: Run them** — expected: FAIL (the exception escapes today).
- [ ] **Step 3: Implement.** In `WriteRunner`, catch `DbUpdateConcurrencyException` and `DbUpdateException` around the attempt, after restoring the tracker, and return the problems; a new `Log.SaveFailed(logger, exception, setName)` event. In OData and GraphQL, add the mappings and remove the `catch (DbUpdateException …)` blocks and their now unused log methods.
- [ ] **Step 4: Run** `dotnet test`. Expected: PASS, including the adapters' existing duplicate-key tests (they assert `409`/`CONFLICT`; update any that assert the old adapter message to the constraint's message).
- [ ] **Step 5: Commit** — `core: save failures become Conflict or PreconditionFailed problems for every write (breaking: new ProblemKind)`.

### Task 3: The update and delete hook interfaces and their registration

**Files:**
- Create: `src/LittleMonkeyGene.Core/Hooks/IBeforeUpdate.cs`, `IAroundUpdate.cs`, `IAfterUpdate.cs`, `IAfterUpdateCommitted.cs`, `IBeforeDelete.cs`, `IAroundDelete.cs`, `IAfterDelete.cs`, `IAfterDeleteCommitted.cs`
- Modify: `src/LittleMonkeyGene.Core/Contexts/WriteContext.cs`, `Model/EntityBinding{T}.cs`, `Model/EntityBuilder.cs`
- Test: `tests/LittleMonkeyGene.Core.Tests/ApiModelRegistrationTests.cs`

**Interfaces:**
- Produces: the hook shapes of *Hook Pipeline Design* ("Steps", "Wrappers"), e.g. `ValueTask<HookResult> BeforeUpdate(T item, WriteContext<T> context)`, `ValueTask<HookResult> AroundDelete(T item, WriteContext<T> context, WriteStep next)`, `ValueTask AfterDeleteCommitted(T item, WriteContext<T> context)`.
- `WriteContext<T>` gains `public PropertyValues? OriginalValues { get; init; }` (null on insert) and `public IReadOnlySet<string> ChangedProperties { get; init; }` (empty set by default; owned members as `"Address.City"`).
- `EntityBinding<T>` gains `OrderedHooks<…>` lists `BeforeUpdate`, `AroundUpdate`, `AfterUpdate`, `AfterUpdateCommitted`, `BeforeDelete`, `AroundDelete`, `AfterDelete`, `AfterDeleteCommitted`, and overrides `internal abstract bool HasDeleteHooks` / `HasUpdateHooks` declared on `EntityBinding` (any of the four lists non-empty; used by task 10).
- `EntityBuilder<T>` gains `BeforeUpdate<THook>(int order = 0)` … `AfterDeleteCommitted<THook>(int order = 0)`, same pattern as `BeforeInsert`.

- [ ] **Step 1: Write the failing test** `Update_and_delete_hooks_are_registered_in_order` in `ApiModelRegistrationTests`: register two `IBeforeUpdate<Product>` hooks with orders 1 and 0 and one of each other kind; the binding's lists hold them in order 0, 1 and one each.
- [ ] **Step 2: Run it** — expected: compile error.
- [ ] **Step 3: Implement** the interfaces (XML docs follow `IBeforeInsert` and say which operation and stage they run in), the context members and the registration methods.
- [ ] **Step 4: Run** `dotnet test --project tests/LittleMonkeyGene.Core.Tests`. Expected: PASS.
- [ ] **Step 5: Commit** — `core: hook interfaces and registration for update and delete`.

### Task 4: Change lists, tokens and locating the target

**Files:**
- Create: `src/LittleMonkeyGene.Core/Writes/Changes{T}.cs`, `PropertyChange.cs`, `ConcurrencyToken.cs`, `Versioned{T}.cs`
- Create: `src/LittleMonkeyGene.Core/Pipeline/TargetLocator{T}.cs`
- Test: `tests/LittleMonkeyGene.Core.Tests/ChangesTests.cs`, `ConcurrencyTokenTests.cs`, `TargetLocatorTests.cs`

**Interfaces:**
- Consumes: `KeyPredicate.For<T>`, `ConcurrencyTokens.Of` (task 0); `EntityBinding<T>.CollectFiltersAsync` and `ApplyFilters`.
- Produces:

```csharp
public sealed class Changes<T> where T : class
{
    public Changes<T> Set<TValue>(Expression<Func<T, TValue>> member, TValue value);
    internal IReadOnlyList<PropertyChange> List { get; }
}
internal sealed record PropertyChange(IReadOnlyList<string> Path, object? Value);   // ["Price"] or ["Address", "City"]

public sealed class ConcurrencyToken : IEquatable<ConcurrencyToken>
{
    public override string ToString();                       // stable string encoding
    public static ConcurrencyToken Parse(string value);      // FormatException on a malformed value
    public static bool TryParse([NotNullWhen(true)] string? value, [NotNullWhen(true)] out ConcurrencyToken? token);
    internal static ConcurrencyToken From(IReadOnlyList<object?> values);
}

public sealed record Versioned<T>(T Item, ConcurrencyToken? Token);

internal static class TargetLocator<T> where T : class
{
    // Validates the key, then loads the tracked target through the root filters with ReadContext.Operation = operation.
    // path: the place of the write for the filters; empty (root) for every write in this plan, kept for navigated writes later.
    internal static Task<(Problem? Problem, T? Target)> LocateAsync(EntityBinding<T> binding, object key, IReadOnlyList<NavigationHop> path, Operation operation, OperationScope scope, ApiModel model, CancellationToken ct);
    internal static IReadOnlyList<object> KeyValues(object key, IEntityType type, string setName);   // ArgumentException on arity or type
    internal static Problem NotFound(string setName, object key);
}
```

- **Key.** `object key` is the single key value; a composite key is an `object[]` in EF key order (the convention of `DbSet.FindAsync`). Each value's runtime type must equal the key property's `ClrType` (nullable unwrapped); otherwise `ArgumentException` naming the set and the expected types.
- **Token encoding.** Each value as an invariant string (`byte[]` base64, `DateTime`/`DateTimeOffset` round-trip `"O"`, `Guid` `"D"`, numbers `IFormattable` invariant, `string` as is, `null` as JSON null), written as a JSON array of strings with `Utf8JsonWriter`, then base64url. Two tokens are equal when their encodings are equal. Parse validates the shape only.
- **Derived type.** After loading, if the target's runtime type is not `T` and `ApiModel.FindEntity(target.GetType())` is not null, return `Invalid` `"The entity with key {key} is a {Derived}; change it through the set of {Derived}."`.

- [ ] **Step 1: Write the failing tests.**
  - `ChangesTests`: `Set_records_path_and_value` (`p => p.Price`, `["Price"]`); `Set_on_an_owned_member_records_the_path` (`a => a.Address.City`, `["Address", "City"]`); `Set_twice_throws` (`ArgumentException`); `Set_with_a_method_call_throws` (`p => p.Name.Trim()`); `Set_on_a_captured_variable_throws`.
  - `ConcurrencyTokenTests`: `Round_trips_through_its_string` for a `Guid`, a `long`, a `byte[]` and a `null`; `Equal_values_give_equal_tokens`; `Parse_rejects_garbage` (`"%%"` → `FormatException`); `TryParse_of_null_is_false`.
  - `TargetLocatorTests` (Ledger): `Locates_by_key_and_tracks`; `Composite_key_locates`; `Missing_key_is_not_found`; `Filtered_out_row_is_not_found_with_the_same_message` (the two problems are equal); `Filter_sees_the_write_operation` (a filter records `ReadContext.Operation == Operation.Update`); `Key_of_wrong_type_throws` (`"5"`); `Key_of_wrong_arity_throws` (`[1]` for `LineItems`); `Derived_row_with_its_own_set_is_invalid` (locate a `SavingsAccount` through `Accounts`).
- [ ] **Step 2: Run them** — expected: compile errors.
- [ ] **Step 3: Implement** to the interfaces above. `Changes<T>.Set` accepts only a chain of `MemberExpression`s ending in the lambda's parameter; the property-level checks against `IModel` happen in task 5, which has the model.
- [ ] **Step 4: Run** the three classes. Expected: PASS.
- [ ] **Step 5: Commit** — `core: change lists, concurrency tokens and filtered lookup of a write target`.

### Task 5: Update

**Files:**
- Create: `src/LittleMonkeyGene.Core/Pipeline/UpdateOperation{T}.cs`
- Modify: `src/LittleMonkeyGene.Core/Model/EntityBinding.cs`, `EntityBinding{T}.cs`, `Pipeline/WriteResult.cs`
- Create: `tests/LittleMonkeyGene.Core.Tests/Shop/UpdateHooks.cs`, `tests/LittleMonkeyGene.Core.Tests/UpdatePipelineTests.cs`

**Interfaces:**
- Consumes: tasks 1, 3, 4.
- Produces:
  - `internal abstract Task<WriteResult> UpdateAsync(object key, IReadOnlyList<PropertyChange> changes, ConcurrencyToken? expected, OperationScope scope, ILogger? logger, CancellationToken ct)` on `EntityBinding` (and the override on `EntityBinding<T>`).
  - `WriteResult` becomes `record WriteResult(Problem? Problem, object? Item, ConcurrencyToken? Token = null)`; every write fills `Token` after commit from the tracked entry's token values when the type has tokens.
- **Check (before authorization), `Invalid` naming the property as `"'{Path}' of '{SetName}' cannot be changed: {reason}."`** for: an unknown or unmapped member, a key property, `ValueGenerated` not `Never`, `IsConcurrencyToken`, a navigation, a property whose CLR property has no setter.
- **Apply.** Set each change with `entry.Property(name).CurrentValue` (owned: through `entry.Reference(owned).TargetEntry`); then `OriginalValues = entry.OriginalValues.Clone()` and `ChangedProperties` = paths whose current value differs from the original.
- **Innermost step:** nothing to do (the target is already modified). **`Unstaged`:** for the target and its owned entries, `CurrentValues.SetValues(OriginalValues)` and state `Unchanged`.
- Validators run (`Validates = true`) with `Operation.Update`.

- [ ] **Step 1: Write the failing tests** in `UpdatePipelineTests` (pattern of `InsertPipelineTests`, `Update(configure, key, changes, …)` helper):
  - `Update_without_hooks_persists` — price of `Hammer` to 11; stored 11; `result.Item` is the `Product`.
  - `Stages_run_in_order` — `["before", "validate", "around-in", "around-out", "after", "committed"]`.
  - `Before_sees_original_and_changed` — a before-hook records `OriginalValues["Price"]` (10) and `ChangedProperties` (`["Price"]`).
  - `Validate_sees_before_changes`, `Before_rejection_stops_everything`, `After_rejection_rolls_back`, `After_exception_rolls_back`, `Committed_failure_does_not_change_result` — as their insert counterparts.
  - `After_step_changes_roll_back_with_a_later_rejection` — an after-update hook adds a `Category`, a second after-hook rejects: neither the update nor the category is stored.
  - `Wrapper_that_skips_next_leaves_the_row_unchanged` — stored price still 10, and nothing tracked as modified afterwards.
  - `Empty_change_list_runs_hooks_and_saves_nothing` — events recorded, no `UPDATE` in the logged SQL.
  - `Denied_update_is_forbidden` — an authorizer that denies `Operation.Update` (and allows read).
  - `Read_denial_does_not_block_update` — an authorizer that denies only `Operation.Read`: the update succeeds.
  - `Hidden_row_is_not_found` — a tenant filter hides `Drill`.
  - `Changing_the_key_is_invalid`, `Changing_a_navigation_is_invalid`, `Changing_a_token_is_invalid` (Ledger `Version`), `Changing_an_owned_member_persists` (Ledger `Address.City`).
  - `Retry_relocates_the_target` — with the retrying context and a before-hook that throws `TransientTestException` once: `["before", "failed", "before"]` and the update stored once.
  - `Pending_changes_throw` — a context with a modified entity throws `InvalidOperationException`.
- [ ] **Step 2: Run** — `--filter-class "*UpdatePipelineTests"`; expected: compile errors.
- [ ] **Step 3: Implement** `UpdateOperation<T>` to the interfaces.
- [ ] **Step 4: Run** the class, then `dotnet test`. Expected: PASS.
- [ ] **Step 5: Commit** — `core: update through the hook pipeline`.

### Task 6: Replace

**Files:**
- Create: `src/LittleMonkeyGene.Core/Pipeline/ReplaceOperation{T}.cs`
- Modify: `src/LittleMonkeyGene.Core/Model/EntityBinding.cs`, `EntityBinding{T}.cs`, `ApiModel.cs`
- Test: `tests/LittleMonkeyGene.Core.Tests/ReplacePipelineTests.cs`

**Interfaces:**
- Produces: `internal abstract Task<WriteResult> ReplaceAsync(object item, ConcurrencyToken? expected, OperationScope scope, ILogger? logger, CancellationToken ct)` on `EntityBinding`; `ApiModel.RequireInsertedAsOwnType` renamed to `RequireOwnType(Type declared, object item, string operation)` with the operation in its message.
- **Key** from the item's key properties (read through the EF entry of a detached snapshot: `db.Entry(item)` must not attach it; read values with `IProperty.GetGetter().GetClrValue(item)`).
- **Copied:** every scalar CLR property that is not a key, not generated, not a token, not shadow, has a setter; and the same for members of owned references (creating the owned instance if the target had none). **Kept:** everything else, owned collections and complex properties included. The item-only rule (`FindRelatedEntity`) moves from insert into a shared helper and runs in `Check`.
- Otherwise exactly as update (`Operation.Update`, the update hooks, `ChangedProperties` from the copy).

- [ ] **Step 1: Write the failing tests:** `Replace_sets_every_settable_property` (a `Product` with `Discontinued` false where the stored one is true: stored false); `Replace_keeps_generated_and_token_values` (Ledger `Version` kept); `Replace_keeps_shadow_values` (`Posting.Stamp` kept); `Replace_runs_the_update_hooks` (events `["before", "validate", "around-in", "around-out", "after", "committed"]` and `context.Operation == Update`); `Replace_of_a_missing_key_is_not_found`; `Replace_with_a_related_entity_is_invalid`; `Replace_does_not_attach_the_item` (the caller's instance is `Detached` afterwards and `result.Item` is another instance).
- [ ] **Step 2: Run** — expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** the class and `dotnet test`. Expected: PASS.
- [ ] **Step 5: Commit** — `core: replace through the update hooks`.

### Task 7: Delete

**Files:**
- Create: `src/LittleMonkeyGene.Core/Pipeline/DeleteOperation{T}.cs`, `tests/LittleMonkeyGene.Core.Tests/Shop/DeleteHooks.cs`
- Modify: `src/LittleMonkeyGene.Core/Model/EntityBinding.cs`, `EntityBinding{T}.cs`
- Test: `tests/LittleMonkeyGene.Core.Tests/DeletePipelineTests.cs`

**Interfaces:**
- Produces: `internal abstract Task<WriteResult> DeleteAsync(object key, ConcurrencyToken? expected, OperationScope scope, ILogger? logger, CancellationToken ct)`; `WriteResult.Item` is the deleted entity.
- Innermost step: `db.Remove(target)`. No validators. `Unstaged`: nothing (the target was never marked deleted).

- [ ] **Step 1: Write the failing tests:** `Delete_without_hooks_removes`; `Stages_run_in_order` (`["before", "around-in", "around-out", "after", "committed"]`); `Before_rejection_keeps_the_row`; `After_rejection_rolls_back`; `Soft_delete_wrapper_keeps_the_row_and_saves_the_flag` (a wrapper sets `Discontinued = true` and skips `next`); `Hidden_row_is_not_found`; `Denied_delete_is_forbidden`; `Row_still_referenced_is_a_conflict` (delete Ledger `Branch` 1, which accounts refer to through `Restrict`: kind `Conflict`, the row remains).
- [ ] **Step 2: Run** — expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** the class and `dotnet test`. Expected: PASS.
- [ ] **Step 5: Commit** — `core: delete through the hook pipeline`.

### Task 8: Concurrency on update, replace and delete

**Files:**
- Modify: `src/LittleMonkeyGene.Core/Pipeline/UpdateOperation{T}.cs`, `ReplaceOperation{T}.cs`, `DeleteOperation{T}.cs` (one shared check in `TargetLocator<T>`)
- Test: `tests/LittleMonkeyGene.Core.Tests/ConcurrencyTests.cs`

**Interfaces:**
- Consumes: `ConcurrencyToken`, `ConcurrencyTokens.Of`.
- **Rule.** With `expected` on a type without tokens: `ArgumentException`. After locating, before `Apply` and any hook: compare `ConcurrencyToken.From(current token values)` with `expected`; unequal → `PreconditionFailed` with the global message. Without `expected`, no comparison (EF still checks what was loaded).

- [ ] **Step 1: Write the failing tests** (Ledger; client-managed tokens are renewed by a test `IBeforeUpdate`/`IBeforeDelete` hook that sets a new `Guid`, and `Stamp` + 1 through `context.DbContext.Entry(item).Property("Stamp")`):
  - `Matching_token_updates`, `Stale_token_is_precondition_failed_before_any_hook` (no events recorded), same pair for replace and delete.
  - `Shadow_token_is_checked` (Postings).
  - `Token_from_an_update_is_accepted_by_the_next` — `result.Token` of the first update passes as `expected` to the second.
  - `Concurrent_change_between_load_and_save_is_precondition_failed` — a before-hook writes the same row through a second context; the save fails with kind `PreconditionFailed` and the first change is not stored.
  - `Soft_delete_checks_the_token` — the soft-delete wrapper with a stale token: `PreconditionFailed`, flag not saved.
  - `Token_on_a_type_without_tokens_throws` (Shop `Product`).
- [ ] **Step 2: Run** — expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** the class and `dotnet test`. Expected: PASS.
- [ ] **Step 5: Commit** — `core: optimistic concurrency on update, replace and delete`.

### Task 9: The in-process surface

**Files:**
- Modify: `src/LittleMonkeyGene.Core/InProcess/ApiCaller.cs`, `IApiCaller.cs`, `ApiQuery.cs`, `ApiResult.cs`
- Create: `src/LittleMonkeyGene.Core/InProcess/VersionedQuery{T}.cs`
- Modify: `src/LittleMonkeyGene.Generators/Analyzers/CallerChainAnalyzer.cs`
- Test: `tests/LittleMonkeyGene.Core.Tests/InProcessUpdateDeleteTests.cs`, `tests/LittleMonkeyGene.Generators.Tests/AnalyzerTests.cs`

**Interfaces:**
- Produces, on `ApiCaller<TContext>` (and the same members on `IApiCaller`, which adapters use):

```csharp
public Task<ApiResult<Versioned<T>>> UpdateAsync<T>(object key, Action<Changes<T>> changes, ConcurrencyToken? expected = null, CancellationToken cancellationToken = default) where T : class;
public Task<ApiResult<Versioned<T>>> ReplaceAsync<T>(T item, ConcurrencyToken? expected = null, CancellationToken cancellationToken = default) where T : class;
public Task<ApiResult> DeleteAsync<T>(object key, ConcurrencyToken? expected = null, CancellationToken cancellationToken = default) where T : class;
public ConcurrencyToken ConcurrencyTokenOf<T>(T entity) where T : class;   // InvalidOperationException for shadow tokens, naming WithConcurrencyTokens; ArgumentException for a type without tokens
```

  - `public readonly struct ApiResult` (non-generic): `IsSuccess`, `Problem`, `internal static Success()` / `Failure(Problem)`.
  - `public VersionedQuery<T> ApiQuery<T>.WithConcurrencyTokens()` (`ArgumentException` for a type without tokens); `VersionedQuery<T>` has `ToListAsync` → `ApiResult<IReadOnlyList<Versioned<T>>>` and `FirstOrDefaultAsync` → `ApiResult<Versioned<T>?>`, and works after the internal `Project(...)` (plan 2 and 3 rely on that: the token reader is applied beside the projection, never through the entity).
- `CallerChainAnalyzer.IsTerminal` also accepts `UpdateAsync`, `ReplaceAsync`, `DeleteAsync` on `ApiCaller`, and `ToListAsync` / `FirstOrDefaultAsync` on `VersionedQuery`.

- [ ] **Step 1: Write the failing tests** in `InProcessUpdateDeleteTests` (pattern of `InProcessInsertTests`, through `IApi<TContext>` and a caller): `Update_through_the_caller`; `Replace_through_the_caller`; `Delete_through_the_caller`; `Caller_context_classes_run_for_writes` (a tenant set by a caller context class hides `Drill`: update of `Drill` is `NotFound`); `Reading_with_tokens_returns_shadow_tokens` (Postings); `Reading_with_tokens_after_a_hop`; `ConcurrencyTokenOf_reads_a_clr_token`; `ConcurrencyTokenOf_refuses_a_shadow_token`; `Replace_of_a_derived_item_through_the_base_type_throws` (`ArgumentException`, as insert). In `AnalyzerTests`: `LMG017_reports_a_missing_value_on_UpdateAsync`.
- [ ] **Step 2: Run** — expected: compile errors.
- [ ] **Step 3: Implement.** Each write follows `InsertAsync` (analyse: no set → `NotFound`; execute through `_runner.RunAsync`).
- [ ] **Step 4: Run** both classes and `dotnet test`. Expected: PASS.
- [ ] **Step 5: Commit** — `core: UpdateAsync, ReplaceAsync, DeleteAsync and reading with concurrency tokens on the caller`.

### Task 10: Cascades in the startup check

**Files:**
- Modify: `src/LittleMonkeyGene.Core/Validation/ApiModelValidator.cs`
- Test: `tests/LittleMonkeyGene.Core.Tests/ApiModelValidatorTests.cs`

**Interfaces:**
- Consumes: `EntityBinding.HasDeleteHooks` / `HasUpdateHooks` (task 3).
- **Rule.** For every foreign key in `IModel` (`IEntityType.GetForeignKeys()`): if `DeleteBehavior` is `Cascade` or `ClientCascade`, follow it to the dependent and on through the dependent's own cascading relationships (visited set, so cycles end); any reached entity type with delete hooks is reported. If `DeleteBehavior` is `SetNull` or `ClientSetNull` and the dependent has update hooks, report it. Message: `"Deleting a {Principal} {cascades to|sets the foreign key of} {Dependent} (relationship {Principal}.{Navigation or FK name}) without running the {delete|update} hooks of {Dependent} ({HookType}). Use DeleteBehavior.Restrict or NoAction, or move the hook."`. Reported through the existing `ApiModelValidationException` with every problem listed.

- [ ] **Step 1: Write the failing tests:** `Cascade_onto_a_type_with_delete_hooks_is_reported`; `Cascade_chain_onto_a_type_with_delete_hooks_is_reported` (A → B → C, hook on C); `SetNull_onto_a_type_with_update_hooks_is_reported`; `Cascade_onto_a_type_without_hooks_passes`; `Restrict_with_delete_hooks_passes`; `Cascade_cycle_terminates`.
- [ ] **Step 2: Run** — expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** the class and `dotnet test` (the OData and GraphQL startup tests run the check too; their models must still pass). Expected: PASS.
- [ ] **Step 5: Commit** — `core: the startup check refuses cascades that skip delete or update hooks`.

### Task 11: The generator wires the new hooks

**Files:**
- Modify: `src/LittleMonkeyGene.Generators/Models/HookKind.cs`, `KnownNames.cs`, `Emitter.cs`
- Test: `tests/LittleMonkeyGene.Generators.Tests/ApiGeneratorTests.cs`, `AnalyzerTests.cs`

**Interfaces:**
- `HookKind` gains `BeforeUpdate, AroundUpdate, AfterUpdate, AfterUpdateCommitted, BeforeDelete, AroundDelete, AfterDelete, AfterDeleteCommitted`; `KnownNames.TryGetHookKind` maps the interface names; the `Emitter` case that emits `.{Kind}<{Type}>({order})` includes them. `HookClassAnalyzer`'s LMG009 (step on a base type) then covers them through `HookKind`; confirm with a test, no code change expected there.

- [ ] **Step 1: Write the failing tests:** `Emits_update_and_delete_hooks_with_their_order` (a hook class implementing `IBeforeUpdate<Product>` with `[HookOrder(2)]` and one `IAroundDelete<Product>`: generated text contains `.BeforeUpdate<global::Shop.UpdateHook>(2)` and `.AroundDelete<global::Shop.DeleteHook>(0)`); `LMG009_reports_a_delete_step_on_a_base_type`; `Generated_registration_runs_an_update_hook` (end-to-end in `ApiGeneratorTests`' runtime harness, if it has one; otherwise in `tests/LittleMonkeyGene.EndToEnd.Tests/InProcessEndToEndTests.cs` with a hook added to `Hooks.cs`).
- [ ] **Step 2: Run** — expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** `dotnet test`. Expected: PASS.
- [ ] **Step 5: Commit** — `generators: wire update and delete hooks`.

### Task 12: Sample, docs and status

**Files:**
- Modify: `samples/LittleMonkeyGene.Samples.Shop/*` (add a soft-delete wrapper on one entity and an in-process update in its startup demo, if it has one), `README.md` (writes section)
- Modify (vault): *Update and Delete Design* status `core built (plan 1)`, *Hook Pipeline Design* status table row "Update and delete, and filters when locating a write target", *In-Process API Design* "Update and delete" lines

- [ ] **Step 1:** Add the sample hook; run the sample's smoke list locally (`dotnet run --project samples/LittleMonkeyGene.Samples.Shop` and the commands in `.github/workflows/ci.yml` job `publish-trimmed`). Expected: unchanged smoke output, the app starts (the cascade check passes on the sample model).
- [ ] **Step 2:** Run the trimmed publish check from task 0, step 5. Expected: "No trim or AOT warnings."
- [ ] **Step 3:** Update the README and the vault notes; full `dotnet build` (0 warnings) and `dotnet test`.
- [ ] **Step 4: Commit** — `docs, samples: update and delete in Core` (the vault commit separately in the vault repository).

---

## After this plan

- **Plan 2, OData:** `PATCH` / `PUT` / `DELETE` routing, `PUT` as a full change list over exposed properties, ETags (`@odata.etag`, `ETag`, `If-Match`, `412`), the `OptimisticConcurrency` annotation, `Prefer: return=representation`, OpenAPI.
- **Plan 3, GraphQL:** `update{Entity}` / `delete{Entity}` mutations, absent versus `null` fields, the version field at any depth, `PRECONDITION_FAILED`.
- Both are written once this plan is merged, against the interfaces of tasks 4 and 9.
