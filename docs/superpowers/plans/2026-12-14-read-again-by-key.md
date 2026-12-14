# Read Operation Results Once Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Reading entities again by their keys exists once, in Core, and an operation's entity result is read once (issue #34).

**Architecture:** today an entity result is read twice. Core's `EntityReread<T>` reads it as entities: filtered, tokens attached, hidden properties reset. The adapter then reads it again by key with a projection: OData's `EntityResult` when `$expand` is present, GraphQL's `ReadAgainAsync` when navigations are selected. After this plan:
- `OperationCall` gets two optional properties, `Selection` (an `EntitySelection`) and `CollectionLimit`. An adapter sets them only where it reads again today.
- `EntityReread<T>` is the one routine. It reads by key, in chunks of 100, with a balanced `OrElse` (`KeyPredicate.AnyOf`), returns rows in item order, and projects when the call has a selection. Without a selection it reads exactly as today, so in-process callers (`IApi`, the generated typed methods) get entities with tokens attached and hidden properties reset.
- The adapters drop their second read and their private copies (`AnyKey`, `KeyComparer`, chunk sizes). `IApiCaller.ReadAgain<T>()` loses its last users and is removed. `Compose` stays.
- After an action has committed, the GraphQL field still answers the committed entities without navigations when its selection cannot be read in full. Core falls back to the plain read when the selected read fails with a problem. When GraphQL's entity cap refuses the projected rows, GraphQL copies them without navigations.

There is no adapter-facing `ReadAgainByKey`. Nothing outside Core reads again, so the routine stays inside `EntityReread<T>`.

**Tech Stack:** C# / .NET 11, EF Core, xUnit with AwesomeAssertions, SQLite test databases (`tests/LittleMonkeyGene.Testing/TestDatabase.cs`).

**Spec:** GitHub issue #34 (`gh issue view 34`). The shared agent brief is `/tmp/lmg-brief.md`, which holds the project rules and the commit style. #32 has landed (`1924839`): `ODataRequest` is not generic and `request.Caller` is an `IApiCaller`.

## Global Constraints

- Response bodies stay the same. In-process results stay the same. The changes this plan accepts, each pinned by a test:
  1. Core's `OrElse` over keys becomes balanced, the adapters' shape.
  2. A selected result is read once, by Core, after the body (or after the commit). The adapters run no read of their own.
  3. A selected result is read from the entity set, as an unselected one is and as `docs/api/guides/query-sources.mdx` documents ("read again from the set, by key"). Today the adapters' second read starts from the type's `IQuerySource` (`ReadAgain` → `QuerySource<T>.Root` → `StartQuery(topLevelRead: true)`), which contradicts the guide.
  4. OData translates `$expand` before it invokes a function, so a refused `$expand` is `400` without the body running. Today the body runs first.
  5. GraphQL, after an action has committed: a server fault (not a problem) in the selected read fails the field. Today it answers the committed entities with an error. A server fault in Core's entity read already fails the field today.
- Without a selection, `EntityReread<T>` keeps its query and result exactly: `binding.Query(db)`, root filters for `Operation.Read` on the scope without the invocation, `EntityRow<T>` tokens, `TokenTable.Attach`, `HiddenValues.Reset`.
- A chunk holds at most 100 keys. Rows come back in the order of the items. A missing row is dropped, and an item given twice comes back twice.
- Everything new is `internal`. Every member has a complete XML doc comment. Update the doc comments this invalidates (`OperationHandler`, `OperationResolver`, `GraphQLEntitySet`, `IApiCaller`, `OperationOutcome`, `EntityBinding.RereadAsync`). Warnings are errors.
- Tests use AwesomeAssertions. Each SQL-count test fails first: run it before the change and see 3 (or 2) where it asserts 2 (or 1).

## Review Focus

- **In-process callers are untouched:** with no `Selection`, results are the same entities with tokens and hidden resets. Pinned by Core `FunctionTests`, `ActionTests` and `HiddenPropertyWriteTests`, which are not edited.
- **Read once:** SQL-count tests in OData (`$expand`), GraphQL functions and GraphQL actions (navigations).
- **After the commit:** `ActionFieldTests.Committed_*` stay green. The new Core test pins the denial fallback.
- **The set, not the source:** a selected result ignores `IQuerySource`, like an unselected one. This is accepted change 3, pinned in Core and OData.
- **Shape of the read:** tokens only when `EntitySelection.ReadsTokens`, the collection limit applied, order kept, duplicates kept, 250 items read in 3 chunks.

---

### Task 1: Core `KeyPredicate.AnyOf`; `EntityReread` uses it

**Files:**
- Modify: `src/LittleMonkeyGene.Core/Expressions/KeyPredicate.cs`: add `AnyOf`.
- Modify: `src/LittleMonkeyGene.Core/Pipeline/EntityReread{T}.cs`: drop its private left-deep `AnyOf`. Its private `KeyComparer` and `ChunkSize` stay, because Core is now their only user.
- Test: `tests/LittleMonkeyGene.Core.Tests/KeyPredicateTests.cs` (new).

**Interfaces:**
- Produces: `internal static Expression<Func<T, bool>> KeyPredicate.AnyOf<T>(IReadOnlyList<Expression<Func<T, bool>>> alternatives)`.
  - It inlines every alternative onto one shared parameter `e` with `ParameterReplacer.Inline`.
  - It pairs the alternatives level by level, so the depth is ⌈log2 n⌉.
  - It throws `ArgumentException` when the list is empty.

- [ ] **Step 1: Write the failing tests** in `KeyPredicateTests`:
  - `AnyOf_matches_any_of_the_keys`: five `e => e.Id == i` predicates over `Category` (i = 1..5). The compiled result is true for Ids 1–5 and false for 6.
  - `AnyOf_joins_alternatives_as_a_balanced_tree`: the maximum `OrElse` nesting depth is 3 for 5 alternatives, 3 for 8 and 4 for 9. Write a small recursive depth helper in the test.
  - `AnyOf_of_one_alternative_has_no_OrElse`.
  - `AnyOf_refuses_no_alternatives`: throws `ArgumentException`.
  - `AnyOf_matches_composite_keys`: use `KeyPredicate.For` over the Ledger `LineItem` key `(OrderNo, LineNo)` from a `LedgerDb` context's model. `(1,2)` and `(2,1)` match, and `(1,1)` does not.
- [ ] **Step 2: Run** `dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*KeyPredicateTests"`. Expected: build error, because `AnyOf` does not exist yet.
- [ ] **Step 3: Implement** `AnyOf`. Switch `EntityReread<T>` to one `KeyPredicate.For<T>(key, values)` per key, joined with `AnyOf`.
- [ ] **Step 4: Run** the new tests, then `dotnet test --project tests/LittleMonkeyGene.Core.Tests`. Expected: all pass, including `Operations/FunctionTests.Entity_list_result_keeps_order_and_drops_hidden` and `Entity_result_carries_its_concurrency_token`.
- [ ] **Step 5: Commit** `core: key predicates over many keys are one balanced tree` (Part of #34).

### Task 2: Core reads a selected result once, projected

**Files:**
- Modify: `src/LittleMonkeyGene.Core/Operations/Running/OperationCall.cs`:
  - add `Selection` and `CollectionLimit`;
  - `Validate` refuses a selection on a result that is not an entity or a list of entities, and a selection of another entity type.
- Modify: `src/LittleMonkeyGene.Core/Operations/Running/OperationOutcome.cs`: add `SelectionProblem`.
- Modify: `src/LittleMonkeyGene.Core/Operations/Running/FunctionRunner.cs`: in `ShapeAsync`, prepare the selection and pass it to the reread, with the action fallback.
- Modify: `src/LittleMonkeyGene.Core/Model/EntityBinding.cs` and `EntityBinding{T}.cs`: `RereadAsync` takes the prepared projection.
- Modify: `src/LittleMonkeyGene.Core/Pipeline/EntityReread{T}.cs`: the projected branch.
- Test: `tests/LittleMonkeyGene.Core.Tests/Operations/FunctionTests.cs`, `Operations/ActionTests.cs`, `QuerySourceTests.cs` and `ConfiguredApiTests.cs`. Build selections with the `SalesSelections` style: `new EntitySelection(create, members, navigations, readsTokens)`. Add small local helpers for `Product`/`Category` and the Ledger `Account`.

**Interfaces:**
- `OperationCall`:
  - `internal EntitySelection? Selection { get; init; }`: what to load of each result entity. Its type must be `Operation.ResultEntityType`. `null` (the default) reads entities as today.
  - `internal int? CollectionLimit { get; init; }`: the most elements of every collection the selection reaches, as `ApiQuery<T>.Project` takes it.
- `OperationOutcome(object? Value, ConcurrencyToken? Token = null, Problem? SelectionProblem = null)`.
  - `SelectionProblem` is set only for an action with a selection whose selected read failed with a problem after the commit.
  - `Value` then holds the entities read without the selection, as an unselected call gets them.
- `EntityBinding.RereadAsync(ApiModel model, IReadOnlyList<object?> items, OperationScope scope, int cap, string operationName, bool asArray, (EntitySelection Selection, GuardSession Session, int? CollectionLimit)? projection, CancellationToken cancellationToken)`.
  - With a projection, each chunk is `binding.ApplyFilters(binding.Query(db), filters)`, then `Where(AnyOf(keys))`, then `Select(ProjectionBuilder.Build<T>(selection, session, [], model, limit))`. There is no `EntityRow`, no token attach and no hidden reset. The projection reads tokens when `ReadsTokens` is set, and a selection cannot name a hidden property (`ProjectionBuilder.Analyse` refuses it).
  - Rows are keyed with the same `IProperty` getters. `Analyse` requires the key in the selection, so a projected row has it.
- `ShapeAsync`, when `call.Selection` is set:
  - It creates `new GuardSession(model, scope)` on the result scope, calls `ProjectionBuilder.Analyse(selection, session, [], model)` and then `session.PrepareAsync`, which authorizes the reads of the navigated types and collects their filters. It does not touch `T`, whose read `ShapeAsync` already authorizes.
  - A denial, or an `OperationProblemException` from preparing or reading, fails a function with that problem.
  - For an action (`call.Operation.Kind == OperationKind.Action`), it reads again without the selection and returns `OperationOutcome` with `SelectionProblem`.

- [ ] **Step 1: Write the failing tests.**
  - In `Operations/FunctionTests`:
    - `Selected_list_result_is_projected_in_the_order_of_the_body`: `ByIds` with Saw, Drill, Hammer and a selection of `Id`, `Name` and `Category { Id, Name }` gives Saw, Hammer. Each has `Category.Name` "Tools" and `Price` 0 (not selected).
    - `Selected_list_result_keeps_an_entity_returned_twice`: `ByIds` with Hammer, Hammer gives two rows.
    - `Selected_entity_result_hidden_by_the_filters_is_null`: `ById(Drill)` with a selection gives success with a `null` value.
    - `Selected_list_over_one_chunk_comes_back_complete_and_in_order`: seed 247 more products so there are 250 visible, then pass their Ids in descending order. All 250 come back in that order. Count the queries over the products table through a `ShopDb.CreateSeeded(log)` logger: the body's 1 plus 3 chunks.
    - `Selected_result_limits_its_collections`: a test-local function returning the Tools category, with `Products { Id }` and `CollectionLimit = 1`, gives one product.
    - `Selected_result_of_a_type_the_caller_may_not_read_fails_the_function`: deny `Category` reads. A selection with `Category` gives the denial; the same call without a selection succeeds.
    - `Selected_result_reads_tokens_only_when_the_selection_does` (Ledger `FirstAccount`): with `readsTokens: true`, `TokenTable.Find(account)` is `LedgerDb.FirstVersion`; with `false` it is `null`.
    - `Selection_for_a_result_that_is_not_entities_is_refused`: a `Selection` on `Cheap` (an `int` result), and a `Category` selection on `ByIds`, both throw `ArgumentException`.
  - In `Operations/ActionTests`:
    - `Selected_action_result_is_read_after_the_commit`: the projected row carries the committed value and its navigation.
    - `Selected_action_result_whose_selection_is_denied_answers_the_entities_with_the_problem`: deny the navigated type. The action commits, and `Value` is the full entity without its navigation, with its token attached. `SelectionProblem.Message` is the denial.
  - In `QuerySourceTests`: `Selected_function_result_is_read_from_the_set_not_its_source`. Use `ExpensiveOnly` and a list function returning the cheap Hammer. Hammer comes back, as it does without a selection.
  - In `ConfiguredApiTests`: `Selected_result_of_a_nested_only_type_is_read_through_its_filters`. A function returns `OrderLine`s, selected with `Order { Id }`. Only tenant 1's lines 1 and 3 come back. This test takes over from `Adapters_read_operation_results_again_in_a_nested_only_set_through_its_filters`, which Task 5 removes.
- [ ] **Step 2: Run** `dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*FunctionTests"`, then the same for `"*ActionTests"`, `"*QuerySourceTests"` and `"*ConfiguredApiTests"`. Expected: build error, because `Selection` does not exist yet.
- [ ] **Step 3: Implement** the interfaces above. `EntityReread<T>` keeps one loop for both branches. Only the per-chunk `Select` and the per-row finishing (attach and reset, or nothing) differ.
- [ ] **Step 4: Run** `dotnet test --project tests/LittleMonkeyGene.Core.Tests`. Expected: all pass, with no existing test edited.
- [ ] **Step 5: Commit** `core: an operation call can carry a selection, and its entity result is read once, projected` (Part of #34).

### Task 3: OData invokes with the `$expand` selection and reads nothing itself

**Files:**
- Modify: `src/LittleMonkeyGene.OData/Http/OperationHandler.cs`.
  - For `Entity`/`EntityList` shapes, `RunAsync` hands the whole call to `ResultSet(request, core).AcceptAsync(new EntityResult(request, call, expected, single))`. The visitor:
    1. builds `tree` with `ReadHandler.Expansion` (navigations 0, as today);
    2. invokes `call with { Selection = tree?.Selection }`, with no collection limit, as today's `.Project(tree.Selection)`;
    3. writes the outcome.
  - Writing: on a problem, `ODataErrors.WriteProblemAsync`. For a single entity that is missing or hidden, `204`. Without `tree`, or with an empty list, today's `Versioned`/`ResourceWriter` path. For a single entity with `tree`, `ExpandReader.WriteEntityAsync`. For a list with `tree`, `ExpandReader.WriteListAsync`.
  - Delete `AnyKey`, `KeyOf`, `KeyComparer`, `ChunkSize` and `EntityResult.KeyValues`.
- Modify: `src/LittleMonkeyGene.OData/Http/ReadHandler.cs`: `Expansion` takes what it uses, so no query is needed to call it. The read path passes its target's members.
- Modify: `src/LittleMonkeyGene.OData/Http/ExpandReader.cs`: split `WriteEntityAsync` out of `WriteSingleAsync`, which then calls it.
- Test: `tests/LittleMonkeyGene.OData.Tests/Http/ConfiguredApiTests.cs`, `FunctionTests.cs` and `QuerySourceTests.cs`.

**Interfaces:**
- `internal static ExpandTree? ReadHandler.Expansion<T>(ODataRequest request, ODataEntitySet<T> set, IEdmEntitySetBase edmSet, ODataReadEnd end, int navigations)`.
- `internal static Task ExpandReader.WriteEntityAsync<T>(ODataRequest request, ExpandTree tree, T item)`: the fit check and the expanded entity, as in `WriteSingleAsync` today.

- [ ] **Step 1: Write the failing tests.**
  - `ConfiguredApiTests.Function_result_with_expand_is_read_once_after_the_body` (`SalesHost`): `GET /odata/TopLines()?$expand=Item` gives `host.Sql` `HaveCount(2)`: the body's read, then one projected read. Today it is 3.
  - `QuerySourceTests.Function_result_with_expand_is_read_from_the_set_not_its_source`: register a list function on the source's type there. An entity the source leaves out but the set has is written with its expansion. Today it is missing.
  - `FunctionTests.Entity_result_with_expand_carries_its_etag` (`LedgerHost`, `FirstAccount`): `GET /odata/FirstAccount()?$expand=Postings`. Its `@odata.etag` equals the ETag of `GET /odata/Accounts(1)`. It passes before and after the change.
  - `FunctionTests.Missing_or_hidden_entity_result_is_204`: add `[InlineData("/odata/ProductNamed(name='Rake')?$expand=Category")]`. It passes before and after.
- [ ] **Step 2: Run** `dotnet test --project tests/LittleMonkeyGene.OData.Tests --filter-class "*ConfiguredApiTests"` and `--filter-class "*QuerySourceTests"`. Expected: the two new tests FAIL (3 commands; entity missing). The other two pass.
- [ ] **Step 3: Implement** as above. Build with zero warnings.
- [ ] **Step 4: Run** `dotnet test --project tests/LittleMonkeyGene.OData.Tests`. Expected: all pass. These pin behaviour that is kept:
  - `FunctionTests`: `Entity_result_with_select_and_expand`, `Entity_list_result_with_select_and_expand_keeps_the_function_order`, `Long_entity_list_result_with_expand_is_read_in_chunks_in_the_function_order` (150 items, 2 chunks), `Nested_next_link_of_an_operation_result_addresses_the_entity_set`, `Entity_result_carries_its_etag`, `Denied_result_type_is_403`;
  - `ConfiguredApiTests.Function_returning_nested_only_type_is_expanded_through_the_filters`, whose hidden navigation is still `400`, now before the body runs.
- [ ] **Step 5: Commit** `odata: a function result with $expand is read once, by Core, with the expansion's selection` (Part of #34).

### Task 4: GraphQL invokes with the field's selection and reads nothing itself

**Files:**
- Modify: `src/LittleMonkeyGene.GraphQL/Execution/OperationResolver.cs`, `EntitiesAsync`:
  - When `selection.Navigations.Count > 0`, invoke `call with { Selection = selection, CollectionLimit = ReadResolvers.CollectionLimit(schema) }`. Otherwise the call is unchanged, so a field without navigations reads as today.
  - Remove the `ReadAgainAsync` block.
  - For a mutation, `invoked.Value.SelectionProblem` sets `reason` and answers its entities.
  - Every committed fallback (the `reason` path and the cap `catch`) answers `entity.Set.WithoutNavigations(committed)` when the call had a selection.
  - Update the summaries of `Function`, `Action` and `EntitiesAsync`.
- Modify: `src/LittleMonkeyGene.GraphQL/Descriptors/GraphQLEntitySet.cs` and `GraphQLEntitySet{T}.cs`:
  - delete `ReadAgainAsync`, `AnyKey`, `KeyValues`, `KeyComparer` and `ReadAgainChunkSize`;
  - add `WithoutNavigations`.
- Modify: `src/LittleMonkeyGene.Core/Writes/TokenTable.cs`: add `Copy`.
- Test: `tests/LittleMonkeyGene.GraphQL.Tests/Http/FunctionFieldTests.cs` and `ActionFieldTests.cs`.

**Interfaces:**
- `internal abstract IReadOnlyList<object> GraphQLEntitySet.WithoutNavigations(IReadOnlyList<object> rows)`.
  - It gives a new entity per row from the set's factory, with every writable property copied through its `GraphQLProperty<T>` descriptor, and the row's token values kept.
  - The navigations stay unset, so a reference reads `null` and a collection reads empty, as on the entities Core read without a selection.
- `internal static void TokenTable.Copy(object from, object to)`: attaches the token values of `from` to `to`, or nothing when `from` has none.

- [ ] **Step 1: Write the failing tests.**
  - `FunctionFieldTests.Entity_results_with_navigations_are_read_once_after_the_body` (Ledger host): `{ allAccounts { id postings { amount } } }` gives `host.Commands` `HaveCount(2)`. Today it is 3.
  - `FunctionFieldTests.Entity_result_with_navigations_gives_its_concurrency_token`: `firstAccount { concurrencyToken postings { amount } }` equals the `concurrencyToken` of `account(id: 1)`. It passes before and after.
  - `ActionFieldTests.Committed_entity_with_navigations_is_read_once_after_the_commit`: `discontinueProduct(...) { id category { name } }`. After the last `UPDATE`, exactly 1 command reads the products table (`SqlPatterns.IdentifierPattern`). Today it is 2. It runs on all three container variants.
- [ ] **Step 2: Run** `dotnet test --project tests/LittleMonkeyGene.GraphQL.Tests --filter-class "*FunctionFieldTests"` and `--filter-class "*ActionFieldTests"`. Expected: the two count tests FAIL with today's counts.
- [ ] **Step 3: Implement** as above. Build with zero warnings.
- [ ] **Step 4: Run** `dotnet test --project tests/LittleMonkeyGene.GraphQL.Tests`. Expected: all pass. These pin behaviour that is kept:
  - `FunctionFieldTests`: `Entity_results_are_read_again_with_their_selection`, `Entity_results_without_navigations_are_answered_as_read`, `Denied_result_type_is_AUTH_NOT_AUTHORIZED`;
  - `ActionFieldTests`: `Discontinue_through_the_mutation`, `Too_deep_selection_is_refused_before_the_action_runs`, and the three `Committed_*` tests (`Committed_entity_over_the_field_cap_is_answered_with_an_error`, `Committed_entity_does_not_answer_an_auto_included_hidden_navigation`, `Committed_entity_list_over_the_field_cap_is_answered_with_an_error`);
  - `ConfiguredApiTests.Function_returning_a_list_of_nested_only_type_is_read_again_for_its_navigations`;
  - the `Parity` tests.
- [ ] **Step 5: Commit** `graphql: an operation result with navigations is read once, by Core, with the field's selection` (Part of #34).

### Task 5: `IApiCaller.ReadAgain` goes; docs and CI

**Files:**
- Modify: `src/LittleMonkeyGene.Core/InProcess/IApiCaller.cs`, `ApiCaller.cs` and `Operations/Running/UnitCaller.cs`: remove `ReadAgain<T>()`.
- Modify: `tests/LittleMonkeyGene.Core.Tests/ConfiguredApiTests.cs`: delete `Adapters_read_operation_results_again_in_a_nested_only_set_through_its_filters`. It is obsolete: it tested the removed entry point, and Task 2's `Selected_result_of_a_nested_only_type_is_read_through_its_filters` pins what it protected. Say so in the commit body.
- Modify: `docs/api/guides/operations.mdx`, around lines 161 and 284: add one sentence. With OData `$expand` or GraphQL navigations, this same read loads what is selected, and the result is not read a second time. `query-sources.mdx` line 57 is now true for every result; leave it.
- Modify: `.github/workflows/ci.yml`: raise `--minimum-expected-tests`, and the total in its comment, by the net number of tests added. As listed, that is 5 + 12 + 4 + (2 + 3) − 1 = 25. Use the counts from the run.

- [ ] **Step 1: Remove** `ReadAgain` and the obsolete test. Build with zero warnings.
- [ ] **Step 2: Check** with grep:
  - `ReadAgain` has no match in `src/` or `tests/`;
  - `ChunkSize`, `class KeyComparer` and `AnyKey` match only in `src/LittleMonkeyGene.Core/Pipeline/EntityReread{T}.cs`.
- [ ] **Step 3: Run** the full `dotnet build` and `dotnet test`. Expected: 0 warnings and 0 failed, with the total raised by the net count.
- [ ] **Step 4: Commit** `core: adapters no longer read operation results again, so IApiCaller.ReadAgain goes` (Fixes #34).
