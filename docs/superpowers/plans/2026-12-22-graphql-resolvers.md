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
  - A root resolver receives the state from `Root` and has no reason to fetch it itself, so it cannot skip the count by accident.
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
- An independent review checked this plan against the code before execution. Its corrections are folded in.

## Global Constraints

- **The public API does not change.** The public types are `GraphQLOptions`, `GraphQLBadRequestException`, `AddGraphQLApi<TContext>` and `MapGraphQLApi<TContext>`. Everything this plan touches is internal.
- **The generated schema is client-visible API.**
  - Names, types and nullability stay identical.
  - Descriptions stay identical, except for Task 4's change C3, which the owner approved.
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
6. **Snapshots on every provider.** CI runs GT on sqlserver and postgres, and the generated input types depend on EF metadata. Task 1 checks that the SDL is the same on each.
3. **Variables.** Task 3 reads the lookup key from the argument literal instead of `ArgumentValue`. A lookup and an update whose key arrives as a variable must answer as before. Task 1 pins both.
4. **The committed fallback** and the payload's separate `{lookup}` field. Their exact messages are pinned in `ActionFieldTests` and `CommittedFallbackTests`, and they must survive Task 2's gate helper.
5. **Filter limits before filter errors.** A single classification must not merge the two passes.

---

### Task 1: Pin today's behaviour (tests only)

**Files:**
- Create:
  - GT `Http/SchemaSnapshotTests.cs`
  - GT `Http/Snapshots/shop.graphql`, `shop-actions.graphql` and `ledger.graphql`
  - GT `Http/RootFieldLimitTests.cs`
  - GT `Http/ResolverOrderTests.cs`
- Modify: GT `LittleMonkeyGene.GraphQL.Tests.csproj` (copy the snapshots to the output) and GT `Http/LedgerHost.cs` (an `SdlAsync()` helper).

- [ ] **Step 1: `SchemaSnapshotTests`.**
  - `Shop_schema_is_unchanged` fetches `/graphql?sdl` from `GraphQLTestHost.StartAsync(environment: "Production", introspection: false)`, as `SchemaDocumentTests` does.
  - `Shop_schema_with_entity_actions_is_unchanged` does the same for the Shop host with the `RenameSupplier` operation added, as `ActionFieldTests.StartRenameSupplierAsync` adds it. It pins an entity-bound action's key and `concurrencyToken` input fields.
  - `Ledger_schema_is_unchanged` uses a new `LedgerHost.SdlAsync()` helper, which issues `GET /graphql?sdl`.
  - Each compares the whole text with the checked-in snapshot, after normalising line endings.
  - Add `<None Include="Http/Snapshots/*.graphql" CopyToOutputDirectory="PreserveNewest" />` to the csproj and read the snapshots from `AppContext.BaseDirectory`. Do **not** use `[CallerFilePath]`: CI builds set `ContinuousIntegrationBuild`, which maps source paths to `/_/`.
  - Write the snapshots from today's output. If the SDL order is not stable between runs, stop and report.
  - Before committing, run `SchemaSnapshotTests` with `LMG_TEST_PROVIDER=sqlserver` and with `postgres` (Testcontainers, on Podman). If the SDL differs by provider, stop and report.
- [ ] **Step 2: `RootFieldLimitTests`**, with `MaxRootFieldsPerRequest` set through the host's `options`. Each test asserts the exact message `The request has more than {n} root fields of the API, the most one request may have; send fewer fields or aliases.`, code `INVALID_ARGUMENT`, and the path of the refused field. Mutation root fields run serially, so the order is deterministic.
  - `Third_insert_is_refused_and_the_first_two_commit` (limit 2): three aliased `createX` mutations. The first two rows exist afterwards; the third does not.
  - `A_refused_insert_still_uses_a_root_field` (limit 2): the first insert fails on `name: null`, so the third is refused.
  - `Update_delete_and_action_count_as_root_fields` (limit 3): an update, a delete and a Shop action such as `discontinueProduct`, then a fourth field. The fourth is refused and the first three are applied.
  - `A_refused_lookup_still_uses_a_root_field` (limit 1): `{ a: products { nodes { id } } b: product(id: 1) { <selection deeper than MaxSelectionDepth> } }`. `b` gets the root-field message, not the depth error, which shows the count comes before the resolver's own checks.
- [ ] **Step 3: `ResolverOrderTests`.** Each row pins today's winner: exact message, code and path.
  - **D1a.** An insert with a selection deeper than `MaxSelectionDepth` and `name: null` gives the depth error.
  - The only value Hot Chocolate accepts but the adapter refuses by conversion alone is a `Float` too large for a `float` property, such as `1e39`. Every other adapter scalar is range-checked by Hot Chocolate. `InputLiterals.Read` accepts it; Core's `NumberConversion` refuses it.
  - **D1b.** An entity-returning action with a too-deep selection and a refused parameter gives the parameter error.
    - Use a test action bound to `Product` that returns `Product` and takes a `float` parameter, given `1e39`. Build it like `ActionFieldTests.StartRenameSupplierAsync`, with `model:`, `operations:` and a `ParameterEntry` of type `float`.
  - **D1c.** The same kind of action (entity-bound, with concurrency, e.g. a test action on `Supplier`) with a bad `concurrencyToken` and a refused `float` parameter gives the parameter error. The token is read after the arguments.
  - **D2a.** A failing values callback with an insert of `name: null` gives the null message.
    - The failing callback is the default host (`tenantCallback: true`) with `host.Client(tenant: "x")`. Its message is `X-Tenant must be a positive number.`.
  - **D2b.** The same failing callback with a lookup whose selection is too deep gives the callback's message.
  - **D2c.** A failing callback with an update whose `float` value is `1e39` gives the callback's message today.
    - It needs a small host for the `Sample` model (`GT/Models/Scalars.cs`, property `Single`) with a values callback that throws `GraphQLBadRequestException` on a header, as `GraphQLTestHost` does.
  - **D2d.** On the same `Sample` host, if `Sample` has concurrency: an update with a bad `concurrencyToken` and `single: 1e39` gives the token error. If `Sample` has no concurrency, leave D2d out and say so in the report.
  - **V1.** `query($id: Int!) { product(id: $id) { name } }` with a variable answers the product.
  - **V2.** An update whose `input` is a variable answers the updated payload.
  - A lookup key that Hot Chocolate accepts but that does not convert is not reachable: every key scalar is range-checked. Task 3's change C2 is therefore not observable over HTTP.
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
  - Create also G `Execution/RootResolver.cs` (one type per file).
  - Fix the crefs this breaks: `EntityBudget.cs` ~111 names `ReadResolvers.CountEntities`, and `OperationResolver.cs` ~79 names `ReadResolvers.ResolveAsync`.

**Interfaces:**
- `delegate Task<object?> RootResolver(IResolverContext context, GraphQLRequestState state)` lives in its own file, `Execution/RootResolver.cs`.
- `static FieldResolverDelegate FieldResolution.Root(GraphQLSchemaModel schema, ILogger logger, RootResolver resolve)` is `NestedAsync` with `state.EnterRootField(schema.Options.MaxRootFieldsPerRequest)` as the first statement of its delegate. `GraphQLRequestState.Get`, the count and `resolve` all run inside the one `try`, so a missing request state is still the logged `INTERNAL` error that `ReadTests` pins. It maps exceptions exactly as `ReadResolvers.ResolveAsync` does today.
- `static ValueTask<object?> FieldResolution.NestedAsync(IResolverContext context, ILogger logger, Func<GraphQLRequestState, Task<object?>> resolve)` is today's `ResolveAsync`, used by `MutationPayloads.ReRead`, which is not a root field.
- `static Task<T> OperationGate.RequireAsync<T>(IResolverContext context, GraphQLRequestState state, Func<Task<ApiResult<T>>> operation)`:
  - it runs `RunAsync` with `context.RequestAborted`;
  - it returns `result.Value`, or throws `new GraphQLException(ProblemErrors.ToError(result.Problem!, state.User, context.Path))`.
- `static Task OperationGate.RequireAsync(IResolverContext context, GraphQLRequestState state, Func<Task<ApiResult>> operation)` is the non-generic overload for delete: `DeleteAsync` returns the non-generic `ApiResult`.
- `static GraphQLException OperationGate.Refused(Problem problem, GraphQLRequestState state, IResolverContext context)` is the one mapping. `RequireAsync` uses it, and so does `EntitiesAsync`, which keeps its committed-fallback `try`/`catch`.
- `EntityLoads` holds `CountEntities` and `CollectionLimit`, moved from `ReadResolvers`. It also has one `LoadAsync`, which wraps `state.Entities.LoadAsync(wanted, CountEntities…, schema.Options.MaxEntitiesPerField, load)` for the three budget sites: `FindAsync`, `PageAsync` and `EntitiesAsync`.
  - Choose the signature from those three call sites.
  - The tuple each one unpacks today must come out unchanged.
- `FieldCapExceeded` moves into `EntityBudget`, its only user.

- [ ] **Step 1: Implement.**
  - Every root field's `Resolver` in the three type factories is built with `FieldResolution.Root`, including list, lookup, insert, update, delete, function and action. The six `state.EnterRootField` calls and `OperationResolver.RootField` are deleted.
  - Seven gate sites use `RequireAsync`, delete through its non-generic overload. `EntitiesAsync` uses `Refused` after its `try`/`catch`.
  - Keep each resolver's statement order after `EnterRootField` exactly as it is.
- [ ] **Step 2: Run GT; expect all to pass, with Task 1 unchanged.** `RootFieldLimitTests.A_refused_lookup_still_uses_a_root_field` shows that the count still comes first.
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
  1. `MutationPayloads.CheckSelection`, for insert and update only (delete has no entity field)
  2. `MutationInputs.Object`
  3. the key, read and converted, for update and delete
  4. the values, read (`InsertValues` / `Values`), for insert and update
  5. the token, when `entity.HasConcurrency`, for update and delete
  6. the conversion: `CreateItem` for insert, `Changes` for update, and `EntityKeys.Pack` for update and delete
  7. `state.Caller`
  8. `OperationGate.RequireAsync`
  9. the payload (`MutationPayloads.Of`, or the input key for delete, as today)

  Insert keeps today's order exactly, since it has no key and no token. Update and delete differ from today only as C1 says.
- `MutationInputs` is the one reader:
  - `Values(Entity entity, ObjectValueNode input)` keeps its signature and behaviour for update; `MutationInputsTests` calls it.
  - `InsertValues(Entity entity, ObjectValueNode input)` is new. It skips nothing and uses `InsertInputs`/`InsertInputTypeName`.
  - Both go through one private reader, which gets:
    - the input scalars
    - the input type name
    - whether to skip the key fields and the token
  - `Key(Entity entity, Func<string, IValueNode?> field, Func<GraphQLSchemaModel.Scalar, string> required)` returns `IReadOnlyList<(EntityProperty Property, object? Value)>`, as today's `Key` does, converted with `ClrValue(InputLiterals.Read(...))`. It is used by:
    - update and delete (`required` gives `The key field '{f}' of {Type} is required.`)
    - actions
    - bound functions (`required` gives today's `The key argument '{f}' of {operationField} is required.`)
    - the lookup (whose arguments are non-null, so `required` is unreachable; pass the mutation wording)
  - `Token(ObjectValueNode input)` is unchanged. `OperationInputs.Read` returns the input node it read, and `ActionCall` passes that node to `Token` **after** `CreateArgs`, as today, so it no longer reads the literal a second time.
  - `MutationInputs.Object` drops its `entity` parameter, which it uses only for a null check: `Object(IValueNode input, string typeName)`. `OperationInputs.Read` uses it for its input-object check, with `op.InputTypeName`, and the message stays the same. Unbound actions that have an input, such as `restockAll`, have no entity, so they need this.
- `MutationInputs.Argument` is the one name for `"input"`. `InsertResolver.Input` goes away.

**Deliberate changes.**
- **C1. Update converts its values and packs its key after the token is read, before the caller is fetched and outside the operation lock, as insert already converts. Delete packs its key before the lock.**
  - This can be seen only when the values callback failed and a value is refused by conversion alone: the conversion error now wins (row D2c).
  - A bad token still wins over a value that conversion refuses (row D2d), because conversion comes after the token.
  - The lock is also held for a shorter time.
  - `2026-12-14-shared-descriptors.md` kept the conversion inside the gate only to avoid changing anything in that refactor; this reverses it on purpose.
  - The CHANGELOG names this in Task 6.
- **C2. The lookup reads its key from the argument literal, as the mutations do, and converts it before the selection depth check and the budget reservation.** A key that does not convert would now be refused in the adapter's words. No key scalar can reach that, so it is not observable over HTTP and is not in the CHANGELOG. Variables answer as before (V1).

- [ ] **Step 1: Update row D2c to its new answer (the conversion error).**
  - Add `MutationInputsTests` cases:
    - `InsertValues` keeps key fields of a non-generated key, such as `StockLevel`'s composite key;
    - `InsertValues` keeps `concurrencyToken` as an ordinary value on an entity without concurrency;
    - `Key` refuses a missing key with each `required` wording.
  - Run; expect FAIL.
- [ ] **Step 2: Implement, and delete the three resolver files.**
- [ ] **Step 3: Run GT; expect all to pass.** Apart from D2c, every Task 1 row and every existing test keeps its answer.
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
  - description `The {key.FieldName} of the {entity.TypeName}.` (update, delete and action inputs alike)
- `InputFields.KeyArguments(Entity entity)` returns the same name, type and description as `ArgumentConfiguration`s, and replaces `AddKeyArguments`.
- `InputFields.Token(Entity entity, string refused)` returns the nullable `String` `concurrencyToken` field. Its description is today's text, with `refused` being "the update is refused", "the delete is refused" or "the action is refused".
- `MutationWording` is a record with three static instances, `Insert`, `Update` and `Delete`. It holds every description the three mutations differ in:
  - each whole sentence as a `Func<Entity, string>`, since the three field descriptions are built differently: the field, the argument, the input type, the value field, the payload, the payload key field and the payload entity field;
  - the `written` word.
  - One `Payload(entity, wording)`, one `Field(entity, wording, …)` and one `InputType(entity, wording, …)` builder use it.
  - Every string stays verbatim. Delete has no value fields and no entity field.
- `AddKeyFields` (payload output keys) and the entity's output `concurrencyToken` field stay as they are.

**Deliberate change (approved by the owner).**
- **C3.** The key fields of the update and delete inputs now carry the description `The {key} of the {T}.`, as action inputs and key arguments already do. Before, they had none.

- [ ] **Step 1: Update the snapshots** so the update and delete input key fields carry that description, and nothing else changes. Run; expect FAIL.
- [ ] **Step 2: Implement.** The input and payload field order stays as today: update input keys, then values, then the token; action input keys, then parameters, then the token; lookup and bound function key arguments first.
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
  - `IReadOnlyList<(string Name, string Description)> For(string scalarTypeName)`, with today's descriptions verbatim, lists eq and neq always; gt, gte, lt and lte when `GraphQLScalars.HasOrder`; contains, startsWith and endsWith when the type is `String`.
  - `bool Offers(string scalarTypeName, string op)` is the matching test.
  - `FilterInputFactory.Operations` builds its fields from `For`, in today's field order. `WhereTranslator.Operations` checks `Offers` before it dispatches.
  - The translator's `access.Type == typeof(string)` becomes the `String` test, which is equivalent today because only CLR `string` maps to `String`.
  - `GraphQLSchemaModel` is unaffected, and the operator and quantifier names stay the existing constants in `GraphQLArguments`.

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
- **Both lists are computed on first read, or in `Build` after construction, never in the constructor:** `NestedOnly` is an `init` property, set after the constructor runs.
- `Entity.Mutations` (`IReadOnlyList<MutationKind>`) is empty when `NestedOnly`. Otherwise it holds Insert when `CanInsert`, Update when `CanUpdate`, and always Delete.
  - `MutationKind` is a new enum.
  - `MutationTypeFactory.Create`, `GraphQLSchemaBuilder.MutationFields` and the reservations in `Build` all iterate it, and no longer test the conditions themselves.
- `Entity.ReservedTypeNames` (`IReadOnlyList<(string Name, string What)>`) holds the string names `Build` reserves today for that entity, in today's order. That is 6 (connection, edge, filter, reference filter, list filter, sort), plus 2 for each mutation the entity has (input, then payload). The entity type itself keeps its CLR-type reservation.
  - Each entry has the same `what` text, so the clash messages and `SchemaModelTests`' fragments are unchanged.
  - `Build` iterates the list in order and calls `CheckPayloadFields` right after it reserves the insert or update payload name, as today, so the same clash wins.
  - The reference-filter, list-filter and sort names stay reserved even when their types are not created. Changing that is out of scope.
- `Entity` lookups, backed by dictionaries:
  - `ScalarByField(string fieldName)` and `NavigationByField(string fieldName)`; the navigation dictionary is built in `SetNavigations`.
  - `NavigationByClrName(string clrName)`
  - `InsertInput(string fieldName)` and `UpdateInput(string fieldName)`
  - `IsKeyField(string fieldName)`

  Each returns null or false for an unknown name. Callers that use `First` today, such as `ReadResolvers.Count`, keep throwing on a missing name (`?? throw`). They replace request-time scans 5–17 of the facts. Build-time scans may stay.

- [ ] **Step 1:** Add `SchemaModelTests.Reserved_names_cover_the_created_types`.
  - Use a model with insert, update, delete, nested-only and navigation-target entities.
  - For each entity, the names of the types that `GraphQLTypeFactory.Create`, `FilterInputFactory.Create`, `SortInputFactory.Create` and `MutationTypeFactory.Create` produce for it, except its object type, are a subset of `entity.ReservedTypeNames`.
  - The `Mutation` fields named after the entity equal `entity.Mutations` mapped to field names, and a nested-only entity has none.
  - If calling the factories without a host is impractical, build the schema in a host and compare the type names with the `Entity` names instead.
  - Run; expect FAIL to compile.
- [ ] **Step 2: Implement.**
- [ ] **Step 3: Run the whole solution as CI does; expect all to pass.**
  - Run: `dotnet test -c Release --coverage --coverage-output-format cobertura --results-directory /private/tmp/lmg-cov`
- [ ] **Step 4: Finish.**
  - Set the CI floor to the total minus 10, and the comment's total to the total.
  - Add under Unreleased, written to match its neighbours: "GraphQL: an update converts its values and packs its key before the caller is built and outside the operation lock, as an insert already converted its values, and a delete packs its key there too; so when the host's caller values fail, a value that does not convert is now refused in its own words. Every root field is counted, mapped and gated by one helper, and the three mutation resolvers, the input readers, the key and token input fields and the filter dispatch are each written once. The key fields of the update and delete inputs now have a description ([issue 41](https://github.com/NocoreNL/little-monkey-gene/issues/41))."
- [ ] **Step 5: Commit** with `graphql: the entity model lists its generated names and finds its fields by name`.
