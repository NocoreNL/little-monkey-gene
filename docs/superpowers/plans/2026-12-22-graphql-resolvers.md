# GraphQL Resolver Plumbing Implementation Plan (issue #41)

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Each piece of the GraphQL adapter's plumbing is written once, so that no resolver can skip the gate or the root-field count:
- the root-field count, the error mapping, the gate and the entity budget;
- the mutation resolvers;
- input and key reading;
- the key and token input fields;
- the filter dispatch;
- the generated names;
- by-name lookups.

**Architecture:**
- Root resolvers become `(IResolverContext, GraphQLRequestState) → Task<object?>` functions.
  - The schema factories wrap them with `FieldResolution.Root`, which counts the root field and maps errors.
  - A resolver cannot reach the request state any other way, so it cannot skip the count.
- `OperationGate.RequireAsync` runs an operation under the gate and either returns its value or throws the mapped problem.
- `EntityLoads` holds the entity-budget plumbing that three resolvers repeat.
- `MutationResolver` replaces the insert, update and delete resolver files.
- `MutationInputs` becomes the one reader of input values and keys. Mutations, actions, bound functions and the lookup all use it.
- Schema side:
  - `InputFields` builds the key and `concurrencyToken` fields.
  - One wording record drives the insert, update and delete payload and field builders.
  - `WhereTranslator` classifies a filter field once, for both walks.
  - `FilterOperators` is shared by the filter schema and the translator.
  - `Entity` lists its generated names and mutations, and finds its fields by name through dictionaries.

**Tech Stack:** .NET 11, ASP.NET Core, Hot Chocolate (built with `*Configuration` + `CreateUnsafe`, no code-first reflection), xUnit v3 on Microsoft.Testing.Platform, AwesomeAssertions.

**Spec:** GitHub issue #41 (`gh issue view 41 -R NocoreNL/little-monkey-gene`), as corrected by exploration at main 0aa0cc9:
- **`IGraphQLSetVisitor` and `GraphQLEntitySet` no longer exist.** Commit 2cbd676 removed them. Today `OperationResolver.Composed` uses Core's `IEntitySetVisitor`, which it needs to close `T` for AOT. **That issue item is dropped.**
- **The method is `ReadResolvers.CountEntities`**, not `CheckEntityCount`.
- **13 type names per entity** are reserved, not 16, plus 5 field names.
- **The operator-level filter dispatch exists once in the translator.** Its mirror is the schema's `FilterInputFactory.Operations`. What is written twice is the field-level dispatch (`Filter` vs `Limits.Filter`).
- **There are 23 by-name scans.** Only the request-time ones over model lists matter.

Conventions:
- "G" means `src/LittleMonkeyGene.GraphQL/` and "GT" means `tests/LittleMonkeyGene.GraphQL.Tests/`. Line numbers are approximate; the code is the authority.
- The API reference under `docs/api/api-reference` is generated from XML docs and is not tracked.

## Global Constraints

- **The public API does not change.** The public types are `GraphQLOptions`, `GraphQLBadRequestException`, `AddGraphQLApi<TContext>` and `MapGraphQLApi<TContext>`. Everything this plan touches is internal.
- **The generated schema is client-visible API.**
  - Names, types and nullability stay identical.
  - Descriptions stay identical except for Task 4's named change.
  - Task 1's SDL snapshots pin all of this.
- **Every error code, message, path and extension stays verbatim.** The exception is the deliberate changes Task 3 names.
- **Which error wins when a request has several problems** stays as today. The two exceptions are named in Task 3. In particular:
  - the root field is counted first, even when the field is then refused;
  - insert and update check selection depth before input, while actions and functions check it after (D1);
  - each resolver fetches the caller where it does today (D2);
  - the filter's limit pass runs before the build pass (`WhereTranslatorTests.Limits_are_checked_before_anything_is_built`).
- **The committed fallback for actions** (`The action {Name} has committed, but its selection could not be read in full: {reason}`) and the insert/update key-only payload behave as today.
- **Trimming and AOT.**
  - No reflection, `MakeGenericType` or `Activator`. Entity `T` is closed only through `IEntitySetVisitor`.
  - A new generic over the entity type carries `[DynamicallyAccessedMembers(Trimming.EntityMembers)]`.
  - Expressions stay in the shapes the guard rewriter accepts (see the `WhereTranslator` remarks).
- **Build rules.** Warnings are errors and StyleCop applies. Every new member gets XML docs. One type per file.
- **Tests and commits.**
  - Tests use AwesomeAssertions.
  - Commits end with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
  - CI `--minimum-expected-tests` is the solution total minus 10, and the comment above it names the total. At plan time the total is 3438 and the floor 3428. Only Task 6 changes them.
- **GT run at plan time:** 839 total, 819 passed, 20 skipped, 0 failed.

## Review Focus

1. **A request with two problems.** Examples: a too-deep selection plus a null for a non-null property; a failing caller callback plus a bad input. Task 1 pins today's winners, and every later task keeps them, apart from Task 3's two named changes.
2. **Mutations and actions against `MaxRootFieldsPerRequest`.** No test covers them today. Task 1 pins them, including that a refused field still uses a slot and that the first fields still commit.
3. **Variables.** Task 3 reads the lookup key from the argument literal instead of `ArgumentValue`. A lookup and an update whose key arrives as a variable must answer as before. Task 1 pins both.
4. **The committed fallback** and the payload's separate `{lookup}` field. Their exact messages are pinned in `ActionFieldTests` and `CommittedFallbackTests`, and they must survive Task 2's gate helper.
5. **Filter limits before filter errors.** A single classification must not merge the two passes.

---

### Task 1: Pin today's behaviour (tests only)

**Files:** Create:
- GT `Http/SchemaSnapshotTests.cs`
- GT `Http/Snapshots/shop.graphql`
- GT `Http/Snapshots/ledger.graphql`
- GT `Http/RootFieldLimitTests.cs`
- GT `Http/ResolverOrderTests.cs`

- [ ] **Step 1: `SchemaSnapshotTests`.**
  - `Shop_schema_is_unchanged` fetches `/graphql?sdl` from `GraphQLTestHost.StartAsync(environment: "Production", introspection: false)`, as `SchemaDocumentTests` does.
  - `Ledger_schema_is_unchanged` does the same for the `LedgerHost` model.
  - Each compares the whole text with the checked-in snapshot, after normalising line endings.
  - Read the snapshot through a path relative to `[CallerFilePath]`, so it needs no copy-to-output.
  - Write the snapshots from today's output. If the SDL order is not stable between runs, stop and report.
- [ ] **Step 2: `RootFieldLimitTests`**, with `MaxRootFieldsPerRequest = 2` through the host's `options`. Each test asserts the exact message `The request has more than 2 root fields of the API, the most one request may have; send fewer fields or aliases.`, code `INVALID_ARGUMENT`, and the path of the refused field.
  - `Third_insert_is_refused_and_the_first_two_commit`: three aliased `createX` mutations. The first two rows exist afterwards; the third does not.
  - `A_refused_insert_still_uses_a_root_field`: the first insert fails on `name: null`, so the third is refused.
  - `Update_delete_and_action_count_as_root_fields`: one of each, then a fourth field. A Ledger action, or a Shop action such as `discontinueProduct`.
- [ ] **Step 3: `ResolverOrderTests`.** Each row pins today's winner: exact message, code and path.
  - **D1a.** An insert with a selection deeper than `MaxSelectionDepth` and `name: null` gives the depth error.
  - **D1b.** An entity-returning action with a too-deep selection and an input the adapter refuses gives the input error.
    - Use an input the adapter refuses but Hot Chocolate accepts, e.g. a value that fails `InputLiterals.Read`.
    - If no such input exists, pin the action's depth error alone and say so in the report.
  - **D2a.** A failing values callback (`tenantCallback` that throws `GraphQLBadRequestException`) with an insert of `name: null` gives the null message.
  - **D2b.** The same callback with a lookup whose selection is too deep gives the callback's message.
  - **D2c.** The same callback with an update whose value is refused only by conversion gives today's winner, which is expected to be the callback's message.
    - A value refused only by conversion is one that passes `InputLiterals.Read` but fails Core's `Convert`.
    - If no such value is reachable over HTTP, leave D2c out and say so in the report. Task 3 then documents that its change C1 is unobservable over HTTP.
  - **V1.** `query($id: Int!) { product(id: $id) { name } }` with a variable answers the product.
  - **V2.** An update whose `input` is a variable answers the updated payload.
  - **V3.** A lookup whose key variable holds a value that Hot Chocolate accepts but Core cannot convert, if one exists, pins today's message.
- [ ] **Step 4: Run GT; expect all to pass.**
  - Run: `dotnet test --project tests/LittleMonkeyGene.GraphQL.Tests`
  - Commit with `graphql: pin the schema, the root-field limit on mutations and which error wins before the resolvers are merged`.

---

### Task 2: One root-field wrapper, one gate result, one budget load (no behaviour change)

**Files:**
- Create: G `Execution/FieldResolution.cs` and G `Execution/EntityLoads.cs`.
- Modify:
  - `Execution/OperationGate.cs`, `Execution/EntityBudget.cs` and `Execution/ReadResolvers.cs`
  - `Execution/InsertResolver.cs`, `Execution/UpdateResolver.cs` and `Execution/DeleteResolver.cs` (only their wrappers change; Task 3 merges them)
  - `Execution/OperationResolver.cs` and `Execution/MutationPayloads.cs`
  - `Schema/GraphQLTypeFactory.cs`, `Schema/MutationTypeFactory.cs` and `Schema/OperationTypeFactory.cs`

**Interfaces:**
- `delegate Task<object?> RootResolver(IResolverContext context, GraphQLRequestState state)` lives in `FieldResolution.cs`; a nested delegate is fine if StyleCop allows it.
- `static FieldResolverDelegate FieldResolution.Root(GraphQLSchemaModel schema, ILogger logger, RootResolver resolve)`. It calls `GraphQLRequestState.Get`, then `state.EnterRootField(schema.Options.MaxRootFieldsPerRequest)` first, then `resolve`. It maps exceptions exactly as `ReadResolvers.ResolveAsync` does today.
- `static ValueTask<object?> FieldResolution.NestedAsync(IResolverContext context, ILogger logger, Func<GraphQLRequestState, Task<object?>> resolve)` is today's `ResolveAsync`, used by `MutationPayloads.ReRead`, which is not a root field.
- `static Task<T> OperationGate.RequireAsync<T>(IResolverContext context, GraphQLRequestState state, Func<Task<ApiResult<T>>> operation)`:
  - it runs `RunAsync` with `context.RequestAborted`;
  - it returns `result.Value`, or throws `new GraphQLException(ProblemErrors.ToError(result.Problem!, state.User, context.Path))`.
- `static GraphQLException OperationGate.Refused(Problem problem, GraphQLRequestState state, IResolverContext context)` is the one mapping. `RequireAsync` uses it, and so does `EntitiesAsync`, which keeps its committed-fallback `try`/`catch`.
- `EntityLoads` holds `CountEntities` and `CollectionLimit`, moved from `ReadResolvers`. It also has one `LoadAsync`, which wraps `state.Entities.LoadAsync(wanted, CountEntities…, schema.Options.MaxEntitiesPerField, load)` for the three budget sites: `FindAsync`, `PageAsync` and `EntitiesAsync`.
  - Choose the signature from those three call sites.
  - The tuple each one unpacks today must come out unchanged.
- `FieldCapExceeded` moves into `EntityBudget`, its only user.

- [ ] **Step 1: Implement.**
  - Every root field's `Resolver` in the three type factories is built with `FieldResolution.Root`, including list, lookup, insert, update, delete, function and action. The six `state.EnterRootField` calls and `OperationResolver.RootField` are deleted.
  - All eight gate sites use `RequireAsync`, or `Refused` in `EntitiesAsync`.
  - Keep each resolver's statement order after `EnterRootField` exactly as it is.
- [ ] **Step 2: Run GT; expect all to pass, with Task 1 unchanged.**
  - Add `FieldResolutionTests` (GT `Query/`) to show the count comes first. A `Root` resolver that throws `GraphQLBadRequestException` on a request already over the limit gets the root-field message, not its own.
  - Commit with `graphql: every root field is counted and every gate is answered by one helper`.

---

### Task 3: One mutation resolver and one input reader

**Files:**
- Create: G `Execution/MutationResolver.cs`.
- Delete: `Execution/InsertResolver.cs`, `UpdateResolver.cs` and `DeleteResolver.cs`.
- Modify:
  - `Execution/MutationInputs.cs` and `Execution/OperationInputs.cs`
  - `Execution/OperationResolver.cs` and `Execution/ReadResolvers.cs` (the lookup key)
  - `Schema/MutationTypeFactory.cs`
- Test: GT `MutationInputsTests.cs` and GT `Http/ResolverOrderTests.cs`.

**Interfaces:**
- `static RootResolver MutationResolver.Insert(GraphQLSchemaModel schema, GraphQLSchemaModel.Entity entity)`, plus `Update(...)` and `Delete(...)` with the same parameters. They share one body, which runs:
  1. `MutationPayloads.CheckSelection`, for insert and update only
  2. `MutationInputs.Object`
  3. the key, for update and delete
  4. the values, for insert and update, converted with `CreateItem` / `Changes`
  5. the token, when `entity.HasConcurrency`, for update and delete
  6. `state.Caller`
  7. `OperationGate.RequireAsync`
  8. the payload (`MutationPayloads.Of`, or the input key for delete, as today)
- `MutationInputs` is the one reader:
  - `Values(Entity entity, ObjectValueNode input)` keeps its signature and behaviour for update; `MutationInputsTests` calls it.
  - `InsertValues(Entity entity, ObjectValueNode input)` is new. It skips nothing and uses `InsertInputs`/`InsertInputTypeName`.
  - Both go through one private reader, which gets:
    - the input scalars
    - the input type name
    - whether to skip the key fields and the token
  - `Key(Entity entity, Func<string, IValueNode?> field, Func<GraphQLSchemaModel.Scalar, string> required)` returns `IReadOnlyList<(EntityProperty Property, object? Value)>`, as today's `Key` does,, converted with `ClrValue(InputLiterals.Read(...))`. It is used by:
    - update and delete (`required` gives `The key field '{f}' of {Type} is required.`)
    - actions
    - bound functions (`required` gives today's `The key argument '{f}' of {operationField} is required.`)
    - the lookup (whose arguments are non-null, so `required` is unreachable; pass the mutation wording)
  - `Token(ObjectValueNode input)` is unchanged. The action reads the input literal once and passes the same node to `Token`, so `ActionCall` no longer reads it a second time.
  - `OperationInputs.Read` uses `MutationInputs.Object` for its input-object check. The message stays the same, with `op.InputTypeName`.
- `MutationInputs.Argument` is the one name for `"input"`. `InsertResolver.Input` goes away.

**Deliberate changes. Both go in the CHANGELOG in Task 6.**
- **C1. Update converts its values and packs its key before the caller is fetched and outside the operation lock, as insert already does. Delete packs its key before the lock.**
  - This can be seen only when the values callback failed and a value is refused by conversion alone. The conversion error then wins (row D2c, if Task 1 could pin it).
  - The lock is also held for a shorter time.
- **C2. The lookup reads its key from the argument literal, as the mutations do.** A key that Hot Chocolate accepts but that does not convert is refused with the adapter's message, which names the GraphQL field, type and scalar (`InputLiterals`/`ClrValue`). Before, it got Core's message, which names the CLR property and type (row V3, if Task 1 could pin it). Variables answer as before (V1).

- [ ] **Step 1: Update rows D2c and V3 to their new answers, if Task 1 pinned them.**
  - Add `MutationInputsTests` cases:
    - `InsertValues` keeps key fields of a non-generated key, such as `StockLevel`'s composite key;
    - `InsertValues` keeps `concurrencyToken` as an ordinary value on an entity without concurrency;
    - `Key` refuses a missing key with each `required` wording.
  - Run; expect FAIL.
- [ ] **Step 2: Implement, and delete the three resolver files.**
- [ ] **Step 3: Run GT; expect all to pass.** Apart from D2c and V3, every Task 1 row and every existing test keeps its answer.
  - Commit with `graphql: one resolver for the three mutations, and one reader for their inputs and every key`.

---

### Task 4: Key and token input fields, and mutation wording, built once

**Files:**
- Create: G `Schema/InputFields.cs` and G `Schema/MutationWording.cs`.
- Modify: `Schema/MutationTypeFactory.cs`, `Schema/OperationTypeFactory.cs` and `Schema/GraphQLTypeFactory.cs`.
- Test: the Task 1 snapshots.

**Interfaces:**
- `InputFields.Keys(Entity entity)` returns the key `InputFieldConfiguration`s:
  - name `key.FieldName`
  - type `key.TypeName + "!"`
  - description `The {key.FieldName} of the {entity.TypeName}.`
- `InputFields.KeyArguments(Entity entity)` returns the same name, type and description as `ArgumentConfiguration`s, and replaces `AddKeyArguments`.
- `InputFields.Token(Entity entity, string refused)` returns the nullable `String` `concurrencyToken` field. Its description is today's text, with `refused` being "the update is refused", "the delete is refused" or "the action is refused".
- `MutationWording` is a record of every string in the §1.5 table of the facts, with three static instances: `Insert`, `Update` and `Delete`.
  - It covers the field description, the precondition clause, the argument and input type descriptions, the value-field description, the payload description, the payload key and entity field descriptions, and the `written` word.
  - One `Payload(entity, wording)`, one `Field(entity, wording, …)` and one `InputType(entity, wording, …)` builder use it.
  - Every string stays verbatim. Delete has no value fields and no entity field.
- `AddKeyFields` (payload output keys) and the entity's output `concurrencyToken` field stay as they are.

**Deliberate change.**
- **C3.** The key fields of the update and delete inputs now carry the description `The {key} of the {T}.`, as action inputs and key arguments already do. Before, they had none. This changes only the snapshots' descriptions.

- [ ] **Step 1: Update the two snapshots** so the update and delete input key fields carry that description, and nothing else changes. Run; expect FAIL.
- [ ] **Step 2: Implement.**
- [ ] **Step 3: Run GT; expect all to pass.** Commit with `graphql: key and token input fields and the mutation wording are written once`.

---

### Task 5: One filter-field dispatch, and filter operators shared with the schema (no behaviour change)

**Files:**
- Create: G `Execution/FilterStep.cs` and G `Schema/FilterOperators.cs`.
- Modify: `Execution/WhereTranslator.cs` and `Schema/FilterInputFactory.cs`.
- Test: GT `Query/WhereTranslatorTests.cs`.

**Interfaces:**
- `FilterStep` is the classification of one field of a filter object. Its cases follow today's branch order:
  1. `ReferenceCompare` (`reference && name is eq or neq`)
  2. `Skip` (a null value)
  3. `Logical(bool and)`
  4. `Scalar(GraphQLSchemaModel.Scalar)`
  5. `Navigation(GraphQLSchemaModel.Navigation)`
  6. `Unknown(string typeName)`, where the type name is the reference or plain filter type name, as today
- `WhereTranslator` has one `static FilterStep Classify(Entity entity, string name, IValueNode value, bool reference)`.
  - The build walk and `Limits.Filter` both switch over its result.
  - Each keeps its own per-case work, so counting stays as it is (every operator field counted, non-objects ignored).
  - The two passes stay separate, and the limit pass runs first.
- `FilterOperators`:
  - `IReadOnlyList<string> For(string scalarTypeName)` lists eq and neq always; gt, gte, lt and lte when `GraphQLScalars.HasOrder`; contains, startsWith and endsWith when the type is `String`.
  - `bool Offers(string scalarTypeName, string op)` is the matching test.
  - `FilterInputFactory.Operations` builds its fields from `For`, in today's field order. `WhereTranslator.Operations` checks `Offers` before it dispatches.
  - The translator's `access.Type == typeof(string)` becomes the `String` test, which is equivalent today because only CLR `string` maps to `String`.
  - The quantifier names (`some`, `all`, `none`) become constants in `FilterOperators`, used by `FilterInputFactory.List` and `WhereTranslator.Quantifiers`.

- [ ] **Step 1:** Add `WhereTranslatorTests.Every_offered_operator_translates`: for each scalar type the test models use, every name in `FilterOperators.For` translates without an `UnknownField` error. Run; expect FAIL to compile.
- [ ] **Step 2: Implement.**
- [ ] **Step 3: Run GT; expect all to pass,** with `Limits_are_checked_before_anything_is_built` unchanged. Commit with `graphql: a filter field is classified once for both walks, and the operators come from one list`.

---

### Task 6: The entity model lists its generated names and finds its fields by name; finish

**Files:**
- Modify:
  - `Schema/GraphQLSchemaModel.cs` (`Entity`), `Schema/GraphQLSchemaBuilder.cs`, `Schema/MutationTypeFactory.cs` and `Schema/GraphQLTypeFactory.cs`
  - the request-time scans in `Execution/MutationInputs.cs`, `Execution/WhereTranslator.cs`, `Execution/SelectionBuilder.cs`, `Execution/ReadResolvers.cs` and `Schema/SortInputFactory.cs`
  - `CHANGELOG.md` and `.github/workflows/ci.yml`
- Test: GT `SchemaModelTests.cs`.

**Interfaces:**
- `Entity.Mutations` (`IReadOnlyList<MutationKind>`) is empty when `NestedOnly`. Otherwise it holds Insert when `CanInsert`, Update when `CanUpdate`, and always Delete.
  - `MutationKind` is a new enum.
  - `MutationTypeFactory.Create`, `GraphQLSchemaBuilder.MutationFields` and the reservations in `Build` all iterate it, and no longer test the conditions themselves.
- `Entity.ReservedTypeNames` (`IReadOnlyList<(string Name, string What)>`) holds exactly the 12 string names `Build` reserves today. The entity type itself keeps its CLR-type reservation.
  - Each entry has the same `what` text, so the clash messages and `SchemaModelTests`' fragments are unchanged.
  - The reference-filter, list-filter and sort names stay reserved even when their types are not created. Changing that is out of scope.
- `Entity` lookups, backed by dictionaries:
  - `Scalar(string fieldName)` and `Navigation(string fieldName)`; `Navigation`'s dictionary is built in `SetNavigations`.
  - `NavigationNamed(string clrName)`
  - `InsertInput(string fieldName)` and `UpdateInput(string fieldName)`
  - `IsKeyField(string fieldName)`

  Each returns null or false for an unknown name. They replace request-time scans 5–17 of the facts. Build-time scans may stay.

- [ ] **Step 1:** Add `SchemaModelTests.Reserved_names_match_the_built_schema`. For a model with insert, update, delete, nested-only and navigation-target entities, every name a built type or root field has is in `Entity.ReservedTypeNames`, `Entity.Mutations`' fields or the query fields. Run; expect FAIL to compile.
- [ ] **Step 2: Implement.**
- [ ] **Step 3: Run the whole solution as CI does; expect all to pass.**
  - Run: `dotnet test -c Release --coverage --coverage-output-format cobertura --results-directory /private/tmp/lmg-cov`
- [ ] **Step 4: Finish.**
  - Set the CI floor to the total minus 10, and the comment's total to the total.
  - Add under Unreleased, written to match its neighbours: "GraphQL: an update converts its values and packs its key before the caller is built, outside the operation lock, as an insert already did, and a delete packs its key there too. A lookup reads its key from the argument as the mutations do, so a key that does not convert is refused in the adapter's words, naming the GraphQL field and scalar. The key fields of the update and delete inputs now have a description. Every root field is counted, mapped and gated by one helper, and the three mutation resolvers, the input readers and the filter dispatch are each written once ([issue 41](https://github.com/NocoreNL/little-monkey-gene/issues/41))."
  - Drop any clause whose row Task 1 found unreachable, and say so in the report.
- [ ] **Step 5: Commit** with `graphql: the entity model lists its generated names and finds its fields by name`.
