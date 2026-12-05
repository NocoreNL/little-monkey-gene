# Update and Delete, Plan 3: GraphQL Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The GraphQL adapter offers `update{Entity}` and `delete{Entity}` mutations through Core's `UpdateAsync` and `DeleteAsync`, and every entity type with concurrency gets a `concurrencyToken` field, readable at any depth, that the mutations take back as the expected token.

**Architecture:** GraphQL reads project into new entity objects at every depth, so a shadow token has nowhere to live on the object. Core therefore gains a token side table: when an `EntitySelection` asks for tokens, `ProjectionBuilder` wraps that level's construction in a call to `TokenTable.Attach(entity, tokens)`. EF evaluates the call on the client as it materializes each row, the table keeps the values weakly keyed by the object, and the `concurrencyToken` resolver looks the object up. Mutations mirror `create{Entity}`: an input type, a payload with the key fields and the entity re-read through the API, `OperationGate` around the write.

**Tech Stack:** .NET 11, Hot Chocolate 16.7.8 (`ObjectTypeConfiguration`, `InputObjectTypeConfiguration`, `IValueNode` literals), EF Core 11 with SQLite, xUnit v3 on Microsoft.Testing.Platform, AwesomeAssertions.

**Spec:** the vault note *Update and Delete Design* (`~/Library/Mobile Documents/iCloud~md~obsidian/Documents/little-monkey-gene-vault/Update and Delete Design.md`), sections "GraphQL", "Concurrency" ("Every token kind is supported") and "Testing". Plan 1 built the Core surface, plan 2 (`docs/superpowers/plans/2026-12-05-update-delete-2-odata.md`) the OData side and the sample's versioned, soft-deleted `Supplier`.

## Global Constraints

- Branch `feature/update-delete-adapters`, after plan 2.
- Warnings are errors, StyleCop applies, every member of a `src` project has XML documentation. `dotnet build` ends with 0 warnings after every task.
- No reflection on a request path (no `MakeGenericMethod`, `MakeGenericType`, untyped `Expression.Lambda`); method infos are taken from C# expression templates, as `EfProperty` and `ConcurrencyTokens` do. `build/check-publish-warnings.sh` stays clean on the trimmed and the Native AOT publish of the sample (both run in task 0 and task 4).
- Core stays free of Hot Chocolate types.
- The field and input field that carry the token are named `concurrencyToken`, type `String`, the same name across the schema (Claude's call within "left to the builder": `version` clashes with the common CLR token property `Version`). An entity type with concurrency that already has a field of that name fails at startup.
- A hidden row and a missing key answer the same: error code `NOT_FOUND`, the `Problem` message Core returns (`"There is no {SetName} with key {key}."`), whatever token was sent.
- Stale token: `PRECONDITION_FAILED` (mapped by plan 1 in `ProblemErrors`).
- Token properties are never input fields; GraphQL replace is out (spec "Non-goals").
- Tests: `dotnet test --project tests/LittleMonkeyGene.GraphQL.Tests --filter-class "*<Class>"` (Core: `tests/LittleMonkeyGene.Core.Tests`), `dotnet test` for all.
- Commit messages: a lower-case area, a colon, a sentence; "(breaking: …)" where a public type or signature changes.
- `docs/api/` is generated; do not edit it.

## Review Focus

1. **`concurrencyToken` selected twice for one entity type** (under two aliases, or at the root and again in a nested list of the same type). Each level reads its tokens once and every alias answers the same string. Pinned in task 1 (`Aliased_token_fields_answer_the_same`).
2. **A field absent from the input versus set to `null`, through variables** (`$input` without `note`, then with `note: null`). Absent leaves the value, `null` clears it, `null` for a non-nullable property is `INVALID_ARGUMENT`. Pinned in task 3 (`Absent_and_null_through_variables`).
3. **The token of one mutation used by the next** (`updateAccount` selects `account { concurrencyToken }`, a second `updateAccount` sends it). Accepted. Pinned in task 3 (`Token_from_the_payload_is_accepted_by_the_next_update`).
4. **A hidden row with a token** (another tenant's row, or one a filter hides, with a stale token). `NOT_FOUND` with the missing-key message, never `PRECONDITION_FAILED`. Pinned in task 2 (`Hidden_row_with_a_token_is_not_found_like_a_missing_key`) and task 3 (`Update_of_a_hidden_row_is_not_found`).
5. **Two updates of one row in one request, the second with the token both read before** (a stale token by the time it runs). The first succeeds, the second alone fails with `PRECONDITION_FAILED`, and `data` holds the first payload and `null` for the second. Pinned in task 3 (`Second_mutation_with_the_stale_token_fails_alone`).

## File Structure

| File | Change | Responsibility |
|---|---|---|
| `src/LittleMonkeyGene.Core/Writes/TokenTable.cs` | Create | Tokens of projected entities, weakly keyed by the object |
| `src/LittleMonkeyGene.Core/Writes/ConcurrencyTokens.cs` | Modify | A non-generic reader body |
| `src/LittleMonkeyGene.Core/Projection/EntitySelection.cs`, `ProjectionBuilder.cs`, `Guards/GuardSession.cs` | Modify | `ReadsTokens`; wrapping each level that asks; `TokensOf` |
| `tests/LittleMonkeyGene.Core.Tests/Ledger/Model.cs` | Modify | `Posting.Account` reference |
| `src/LittleMonkeyGene.GraphQL/Schema/GraphQLSchemaModel.cs`, `GraphQLSchemaBuilder.cs`, `GraphQLNames.cs` | Modify | Concurrency, the new names, exposure and clash checks |
| `src/LittleMonkeyGene.GraphQL/Schema/GraphQLTypeFactory.cs` | Modify | The `concurrencyToken` field |
| `src/LittleMonkeyGene.GraphQL/Execution/SelectionBuilder.cs` | Modify | Sets `ReadsTokens` |
| `src/LittleMonkeyGene.GraphQL/Schema/MutationTypeFactory.cs` | Modify | Update and delete fields, inputs, payloads |
| `src/LittleMonkeyGene.GraphQL/Execution/UpdateResolver.cs`, `DeleteResolver.cs`, `MutationInputs.cs` | Create | The resolvers; reading key, values and token from an input literal |
| `src/LittleMonkeyGene.GraphQL/Descriptors/GraphQLEntitySet.cs`, `GraphQLEntitySet{T}.cs`, `GraphQLProperty{T}.cs`, `GraphQLProperty{T,TValue}.cs` | Modify | `UpdateAsync`, `DeleteAsync`, `ClrValue` |
| `tests/LittleMonkeyGene.Core.Tests/TokenProjectionTests.cs` | Create | The gate |
| `tests/LittleMonkeyGene.GraphQL.Tests/Models/Ledger.cs`, `Http/LedgerHost.cs` | Create | Fixture with tokens and a composite key |
| `tests/LittleMonkeyGene.GraphQL.Tests/Models/Odd.cs`, `Models/DescriptorTables.cs` | Modify | A model whose member clashes with `concurrencyToken` |
| `tests/LittleMonkeyGene.GraphQL.Tests/Http/InsertTests.cs` | Modify | The mutation field list grows |
| `tests/LittleMonkeyGene.GraphQL.Tests/Http/ConcurrencyTokenFieldTests.cs`, `DeleteTests.cs`, `UpdateTests.cs` | Create | Tests per task |
| `tests/LittleMonkeyGene.GraphQL.Tests/Parity/WriteParityTests.cs`, `Smoke/SmokeScenarios.cs` | Create / Modify | Parity of the three entry points, smoke |

---

### Task 0: Gate: tokens read inside a projection at any depth

The mechanism must translate before anything builds on it. The tests stay as regression tests.

**Files:**
- Create: `src/LittleMonkeyGene.Core/Writes/TokenTable.cs`, `tests/LittleMonkeyGene.Core.Tests/TokenProjectionTests.cs`
- Modify: `src/LittleMonkeyGene.Core/Writes/ConcurrencyTokens.cs`, `Projection/EntitySelection.cs`, `Projection/ProjectionBuilder.cs`, `Guards/GuardSession.cs`
- Modify: `tests/LittleMonkeyGene.Core.Tests/Ledger/Model.cs` (`Posting` gains `public Account Account { get; set; } = null!;`, mapped as `HasMany(a => a.Postings).WithOne(p => p.Account)`; the Core suite must stay green)

**Interfaces:**
- Produces (all internal, Core):
  - `EntitySelection(NewExpression create, IReadOnlyList<LambdaExpression> members, IReadOnlyList<NavigationSelection> navigations, bool readsTokens = false)` and `bool ReadsTokens { get; }`
  - `static class TokenTable { static object Attach(object entity, TokenValues? tokens); static ConcurrencyToken? Find(object entity); }` — a `ConditionalWeakTable<object, TokenValues?>`; `Attach` stores with `AddOrUpdate` (never `Add`, which throws on a key it holds) and returns `entity`; `Find` gives `ConcurrencyToken.From(values.ToList())` or `null` for an object never attached. Read and written from many requests at once.
  - `IReadOnlyList<IProperty> GuardSession.TokensOf(Type entityType)` — `ConcurrencyTokens.Of` of the type found through the session's own `EntityModelIndex` (built from `scope.DbContext.Model`). Not `ApiModel.EntityModel`: that is filled lazily, only by `ConcurrencyTokenOf`, and is null on an ordinary read.
  - `static Expression ConcurrencyTokens.Body(Expression entity, IReadOnlyList<IProperty> tokens)` — the `TokenValues` chain of `Reader<T>` over any expression; `Reader<T>` becomes a lambda over it.
  - `ProjectionBuilder`: a level whose selection has `ReadsTokens` is shaped as `(TEntity)TokenTable.Attach(<member init>, <Body(source, tokens)>)`, with `Attach`'s `MethodInfo` taken from a C# expression template. The tokens are those of the selection's entity type, from `session.TokensOf`. `Shape` returns `Expression` instead of `MemberInitExpression`. `Analyse` throws `InvalidOperationException` (`"{Type} has no concurrency token, so there is none to read."`) for a selection that asks for tokens of a type without any.

- [ ] **Step 1: Write the failing tests** in `TokenProjectionTests`, on the `Ledger` fixture of `Core.Tests` (accounts with the CLR token `Version`, postings with the shadow token `Stamp`), each through `caller.Query<…>().Project(selection)`:
  - `Root_level_tokens_are_attached` — accounts with `readsTokens: true`: `TokenTable.Find(account)` equals the token `WithConcurrencyTokens()` gives for the same row.
  - `Shadow_tokens_are_attached` — the same for postings.
  - `Nested_collection_tokens_are_attached` — accounts, not asking, with `Postings` asking: every posting has its token, `Find(account)` is `null`.
  - `Nested_collection_tokens_with_a_collection_limit` — as above with `collectionLimit: 1` (the database-side `Take` path).
  - `Nested_reference_tokens_are_attached` — postings with the `Account` reference asking; an account hidden by a filter reads as `null` and attaches nothing.
  - `First_or_default_attaches` — `FirstOrDefaultAsync` with a key predicate.
  - `Tokens_on_a_level_that_holds_a_collection` — accounts asking, with `Postings` asking too: EF must populate the collection inside `Attach`'s argument. Both levels attached; repeated with `collectionLimit: 1`.
  - `Reference_inside_a_collection_asks` — accounts, `Postings` not asking, each posting's `Account` asking: every nested account attached with account 1's token.
  - `Asking_for_tokens_of_a_type_without_any_throws` — line items with `readsTokens: true` → `InvalidOperationException` with the message above.
  - `Attach_is_safe_in_parallel` — `TokenTable.Attach` and `Find` from 32 tasks at once on distinct and shared objects, without EF (the fixture's single in-memory SQLite connection cannot serve concurrent queries): every `Find` correct.
- [ ] **Step 2: Run them** — `dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*TokenProjectionTests"`. Expected: compile errors for `TokenTable` and the new constructor parameter.
- [ ] **Step 3: Implement** as the Interfaces block says.
- [ ] **Step 4: Run the tests.** Expected: PASS. If EF refuses the client call inside a nested collection or a conditional reference, stop and report to Jan-Willem before task 1 (the spec's alternative, "a per-type accessor built from `IProperty.ClrType` through a closed generic visitor", is then the next thing to try); tokens at the root alone are not enough for the spec.
- [ ] **Step 5: Run the publish checks** — trimmed: `dotnet publish samples/LittleMonkeyGene.Samples.Shop -c Release -r osx-arm64 --self-contained -p:PublishTrimmed=true -o /tmp/lmg-trim 2>&1 | tee /tmp/lmg-trim.log && build/check-publish-warnings.sh /tmp/lmg-trim.log`; Native AOT: the same with `-p:PublishAot=true -o /tmp/lmg-aot` and `/tmp/lmg-aot.log` (the flags of the `publish-aot` job in `.github/workflows/ci.yml`). Expected: "No trim or AOT warnings." for both.
- [ ] **Step 6: Commit** — `core: a projection can attach each entity's concurrency token, at any depth`.

### Task 1: The `concurrencyToken` field

**Files:**
- Create: `tests/LittleMonkeyGene.GraphQL.Tests/Models/Ledger.cs`, `Http/LedgerHost.cs`, `Http/ConcurrencyTokenFieldTests.cs`
- Modify: `src/LittleMonkeyGene.GraphQL/Schema/GraphQLSchemaModel.cs`, `GraphQLSchemaBuilder.cs`, `GraphQLNames.cs`, `GraphQLTypeFactory.cs`, `Execution/SelectionBuilder.cs`
- Modify: `tests/LittleMonkeyGene.GraphQL.Tests/Models/Odd.cs`, `Models/DescriptorTables.cs` (a `ClashContext` whose entity has a token and a property `ConcurrencyToken`, and one whose navigation is named `ConcurrencyToken`)
- Test: `tests/LittleMonkeyGene.GraphQL.Tests/SchemaModelTests.cs` (add)

**Interfaces:**
- Consumes: `EntitySelection(..., readsTokens)`, `TokenTable.Find` (task 0).
- Produces, the fixture (namespace `LittleMonkeyGene.GraphQL.Tests.Models`), the same shape as plan 2's OData ledger: `Account { int Id; string Name; string? Note; int Balance; Guid Version /* token */; List<Posting> Postings }`, `Posting { int Id; int AccountId; int Amount; Account Account }` with shadow `long "Stamp"` token, `LineItem { int OrderNo; int LineNo; string Text }` keyed `(OrderNo, LineNo)` in that order, `Memo { int Id; string Text }` without a token, `Branch { int Id; string Name; List<Account> Accounts }` with `Account.BranchId int?` restricting (`DeleteBehavior.Restrict`), branch 1 "Main" holding account 1; hooks `AccountVersionStamp`, `PostingStamp`, `HiddenAccountFilter`; the same seed (account 1 "First" with `Note` "n" and postings 1 and 2, account 2 "Hidden", line items (1, 2, "1-2") and (2, 1, "2-1"), memo 1). Here `Account.Note` is exposed. `LedgerGraphQL.Sets` hand-written as `DescriptorTables.cs` does.
- Produces, `LedgerHost`: `static Task<LedgerHost> StartAsync(Action<ApiModelBuilder>? model = null)`, `Task<GraphQLResponse> QueryAsync(string query, object? variables = null)`, `IReadOnlyList<string> Commands` (the executed SQL, cleared after seeding, as `GraphQLTestHost` keeps it), `Task<T> InScopeAsync<T>(Func<LedgerContext, Task<T>> read)`, `IAsyncDisposable`. Registration as `RegistrationTests.Schema_is_built_when_the_host_starts`: the `ApiModel` singleton, `AddDbContext<LedgerContext>` on a shared in-memory SQLite database, `AddGraphQLApi<LedgerContext>(() => LedgerGraphQL.Sets)`, the hooks as scoped services, `MapGraphQLApi<LedgerContext>("graphql")`.
- Produces, `GraphQLSchemaModel.Entity`: `bool HasConcurrency`, `IReadOnlySet<string> ConcurrencyTokenNames` (EF property names). The existing `Entity.Keys` is already in EF primary-key order (`ExposedModelBuilder` builds it from `key.Properties`) and is what the mutations use; every exposed set has a key (keyless types are left out earlier).
- Produces, `GraphQLNames.ConcurrencyToken = "concurrencyToken"`.

- [ ] **Step 1: Write the failing tests** in `ConcurrencyTokenFieldTests` (against `LedgerHost`):
  - `Lookup_gives_the_token` — `{ account(id: 1) { concurrencyToken } }` gives the string `ConcurrencyToken.ToString()` of `caller.Query<Account>().WithConcurrencyTokens()` for account 1 (read in a host scope).
  - `Shadow_token_is_readable` — `{ posting(id: 1) { concurrencyToken } }` and posting 2: non-null, different.
  - `Token_in_nodes_and_edges` — `{ accounts { nodes { concurrencyToken } edges { node { concurrencyToken } } } }`: the same string in both places.
  - `Token_at_depth` — `{ account(id: 1) { postings { concurrencyToken account { concurrencyToken } } } }`: every posting's token equals its lookup's, and the nested account's equals account 1's.
  - `Aliased_token_fields_answer_the_same` — `{ account(id: 1) { a: concurrencyToken b: concurrencyToken postings { concurrencyToken } } accounts { nodes { concurrencyToken } } }`: `a == b`, and equal to the account's token in `accounts`.
  - `Token_not_selected_reads_no_tokens` — `{ account(id: 1) { name } }` logs one SQL command with no `Version` column (the host's command log, as `GraphQLTestHost` keeps one).
  - `Only_types_with_concurrency_have_the_field` — by introspection: `Account` and `Posting` have `concurrencyToken: String!`, `Memo` and `LineItem` do not.
  - `Create_payload_gives_the_token` — `createMemo` cannot (no token); `createAccount(input: { name: "N", balance: 0 }) { account { concurrencyToken } }` gives a non-null token.
  - In `SchemaModelTests`: `HasConcurrency_follows_the_tokens` (`Account`, `Posting` true; `Memo`, `LineItem` false); `Field_named_concurrencyToken_fails_at_startup` — a set whose entity has a property `ConcurrencyToken` and a token → `InvalidOperationException` with message `"Entity type {Type} has concurrency, and its member '{Member}' has the field name 'concurrencyToken' the token field takes; rename the member."`, for the property and for the navigation of `ClashContext`.
- [ ] **Step 2: Run them** — `--filter-class "*ConcurrencyTokenFieldTests"`. Expected: compile errors until the fixture is in, then the field is missing.
- [ ] **Step 3: Implement.** `GraphQLSchemaBuilder` fills the new `Entity` members from `ExposedEntity.EntityType` and runs the clash check after `BuildNavigations`, so that navigation fields count. The resolver's XML docs say that an entity object a host-added field returns outside the projection has no token, and its `concurrencyToken` is an `INTERNAL` error. `GraphQLTypeFactory` adds the non-null `String` field to each entity type with concurrency, with a pure resolver `TokenTable.Find(parent)?.ToString() ?? throw new InvalidOperationException(...)` (a missing token is a bug in the selection, not a client error). `SelectionBuilder.Collect` sets `readsTokens` for a level when any of its merged selections asks for the field.
- [ ] **Step 4: Run the tests** — the classes from step 1, then `dotnet test --project tests/LittleMonkeyGene.GraphQL.Tests`. Expected: PASS. After plan 2 the sample's `Supplier` has a token, so `GraphQLTestHost`'s `Supplier` gains the field; no existing test lists its fields.
- [ ] **Step 5: Commit** — `graphql: a concurrencyToken field on every entity type with concurrency, readable at any depth`.

### Task 2: `delete{Entity}`

**Files:**
- Create: `src/LittleMonkeyGene.GraphQL/Execution/DeleteResolver.cs`, `Execution/MutationInputs.cs`, `tests/LittleMonkeyGene.GraphQL.Tests/Http/DeleteTests.cs`
- Modify: `src/LittleMonkeyGene.GraphQL/Schema/MutationTypeFactory.cs`, `GraphQLSchemaModel.cs`, `GraphQLSchemaBuilder.cs`, `Descriptors/GraphQLEntitySet.cs`, `GraphQLEntitySet{T}.cs`, `GraphQLProperty{T}.cs`, `GraphQLProperty{T,TValue}.cs`, `tests/LittleMonkeyGene.GraphQL.Tests/Http/InsertTests.cs`

**Interfaces:**
- Consumes: `Entity.Keys`, `HasConcurrency` (task 1); `IApiCaller.DeleteAsync<T>(object key, ConcurrencyToken? expected, CancellationToken)` (plan 1).
- Produces:
  - `Entity`: `DeleteField = "delete" + TypeName`, `DeleteInputTypeName = "Delete" + TypeName + "Input"`, `DeletePayloadTypeName = "Delete" + TypeName + "Payload"`, every exposed entity gets `delete` (each has a key). The builder reserves the two type names, and `CheckRootFields` is extended to check every mutation field name (`create`, `update`, `delete` of every entity) against each other.
  - Mutation fields are ordered per entity, in entity order: `create{T}` (when it can insert), `update{T}` (task 3), `delete{T}`. `InsertTests.Entity_types_get_an_insert_mutation_with_input_and_payload_types` asserts the exact list and is updated here to `createCategory, deleteCategory, createProduct, deleteProduct, createStockLevel, deleteStockLevel, createSupplier, deleteSupplier`.
  - `GraphQLProperty<T>.ClrValue(object? value) : object?` (abstract; `GraphQLProperty<T,TValue>` returns its private `Convert(value)` boxed).
  - `GraphQLEntitySet.DeleteAsync(IApiCaller caller, IReadOnlyList<(IGraphQLProperty Property, object? Value)> key, ConcurrencyToken? expected, CancellationToken ct) : Task<ApiResult>` — key values in `Keys` order, converted with `ClrValue`; one value for a one-part key, an `object[]` otherwise.
  - `MutationInputs` (internal static): `ObjectValueNode Object(GraphQLSchemaModel.Entity entity, IValueNode input, string typeName)`; `IReadOnlyList<(IGraphQLProperty, object?)> Key(GraphQLSchemaModel.Entity entity, ObjectValueNode input)` (values read with `InputLiterals.Read`); `ConcurrencyToken? Token(ObjectValueNode input)` (absent or `null` → `null`; malformed → `GraphQLBadRequestException("The concurrencyToken is not a token this service issued.")`).
  - Schema: `delete{Entity}(input: Delete{Entity}Input!): Delete{Entity}Payload`; the input holds the key fields (non-null) and, with concurrency, `concurrencyToken: String`; the payload holds the key fields (non-null), resolved from the input values converted with `ClrValue` (`InputLiterals.Read` gives an enum key as its member name, not the enum).

- [ ] **Step 1: Write the failing tests** in `DeleteTests`:
  - Ledger: `Delete_returns_the_key_and_removes_the_row` — `mutation { deleteMemo(input: { id: 1 }) { id } }`: `data.deleteMemo.id == 1`, row gone.
  - Ledger: `Delete_with_current_token` and `Delete_with_stale_token_is_precondition_failed` (code `PRECONDITION_FAILED`, `data.deleteAccount` null, row still there).
  - Ledger: `Missing_key_is_not_found` — `deleteMemo(input: { id: 99 })`: code `NOT_FOUND`, message `"There is no Memos with key 99."`.
  - Ledger: `Hidden_row_with_a_token_is_not_found_like_a_missing_key` — `deleteAccount` of id 2 (hidden) and of id 99, both with the same stale token: both `NOT_FOUND`, messages equal after replacing the key.
  - Ledger: `Composite_key_deletes_the_right_row` — `deleteLineItem(input: { orderNo: 1, lineNo: 2 })` removes `"1-2"` only.
  - Ledger: `Malformed_token_is_invalid_argument` — code `INVALID_ARGUMENT`, message above.
  - Ledger: `Types_without_concurrency_take_no_token` — `deleteMemo(input: { id: 1, concurrencyToken: "x" })` is a validation error (the field does not exist).
  - Sample (`GraphQLTestHost`): `Delete_of_another_tenants_product_is_not_found` (row still there); `Denied_delete_is_not_authorized` — a products authorizer denying `Operation.Delete` (registered through `products:`) → `AUTH_NOT_AUTHORIZED`.
  - Ledger: `Delete_refused_by_a_foreign_key_is_conflict` — `deleteBranch(input: { id: 1 })` while account 1 refers to it → `CONFLICT`, message `"The change conflicts with data the database holds, such as a duplicate key or a row that still refers to this one."`.
  - Ledger: `Derived_row_is_refused` — add `SavingsAccount : Account` with its own set to the fixture; `deleteAccount` of a savings account's id → `INVALID`, the message Core gives.
  - Sample (`ShopFactory`, the sample's own `Program`, whose generated hook table holds the supplier hooks; `GraphQLTestHost` builds its own model without them): `Soft_delete_keeps_the_supplier` — `deleteSupplier(input: { code: "A/B" })` succeeds, the row is still in the database with `Archived == true`, and `{ supplier(code: "A/B") { code } }` is `null`.
- [ ] **Step 2: Run them** — `--filter-class "*DeleteTests"`. Expected: validation errors (no such field).
- [ ] **Step 3: Implement.** `DeleteResolver.Delete(schema, entity, logger)` follows `InsertResolver.Insert`: `state.EnterRootField`, read the input with `MutationInputs`, `OperationGate.RunAsync` around `entity.Set.DeleteAsync(state.Caller(context.Path), …)`, a problem → `GraphQLException(ProblemErrors.ToError(…))`. The payload is a record of the key values; its key fields are pure resolvers over it.
- [ ] **Step 4: Run the tests** — the class from step 1, then `dotnet test --project tests/LittleMonkeyGene.GraphQL.Tests`. Expected: PASS.
- [ ] **Step 5: Commit** — `graphql: delete mutations, with the concurrency token as their precondition`.

### Task 3: `update{Entity}`

**Files:**
- Create: `src/LittleMonkeyGene.GraphQL/Execution/UpdateResolver.cs`, `tests/LittleMonkeyGene.GraphQL.Tests/Http/UpdateTests.cs`
- Modify: `src/LittleMonkeyGene.GraphQL/Schema/MutationTypeFactory.cs`, `GraphQLSchemaModel.cs`, `GraphQLSchemaBuilder.cs`, `Execution/MutationInputs.cs`, `Descriptors/GraphQLEntitySet.cs`, `GraphQLEntitySet{T}.cs`, `tests/LittleMonkeyGene.GraphQL.Tests/Http/InsertTests.cs`

**Interfaces:**
- Consumes: `MutationInputs`, `ClrValue`, the delete wiring as a pattern (task 2); `IApiCaller.UpdateAsync<T>(object key, Action<Changes<T>> changes, ConcurrencyToken? expected, CancellationToken)` and `Changes<T>.Add(IReadOnlyList<string> path, object? value)` (plan 1, plan 2 task 3).
- Produces:
  - `Entity`: `UpdateField = "update" + TypeName`, `UpdateInputTypeName = "Update" + TypeName + "Input"`, `UpdatePayloadTypeName = "Update" + TypeName + "Payload"`, `IReadOnlyList<Scalar> UpdateInputs` (writable, `ValueGenerated == Never` — Core refuses any generated property, `IsSetByServer` covers only on-add and computed ones —, not a key, not a concurrency token), `bool CanUpdate` (`UpdateInputs.Count > 0`). `Scalar` gains the flag the builder needs for this. The builder reserves the update input and payload type names, and the payload-field clash check of `create` (a key field named as the lookup field) applies to the update payload too. `InsertTests`' mutation list gains `update{T}` after each `create{T}` for entities with update inputs.
  - `GraphQLEntitySet.UpdateAsync(IApiCaller caller, IReadOnlyList<(IGraphQLProperty Property, object? Value)> key, IReadOnlyList<(IGraphQLProperty Property, object? Value)> values, ConcurrencyToken? expected, CancellationToken ct) : Task<ApiResult<object>>` — each value becomes `Add([property.Name], ClrValue(value))`; the result's item is the payload's entity.
  - `MutationInputs.Values(GraphQLSchemaModel.Entity entity, ObjectValueNode input) : IReadOnlyList<(IGraphQLProperty, object?)>` — only the fields present in the literal (absent is "not changed"), skipping the key fields and `concurrencyToken` (copying `InsertResolver.Values` as it is would refuse them as unknown); `null` for a non-nullable property → `GraphQLBadRequestException("The property '{field}' of {Type} cannot be null.")`, the message insert uses.
  - Schema: `update{Entity}(input: Update{Entity}Input!): Update{Entity}Payload`; the input holds the key fields (non-null), every `UpdateInputs` field as optional, and `concurrencyToken: String` with concurrency; the payload holds the key fields and the entity under its lookup field name, re-read as `InsertResolver.ReRead` does (null when the caller can no longer see it).

- [ ] **Step 1: Write the failing tests** in `UpdateTests`:
  - Ledger: `Update_changes_the_given_fields_only` — `updateAccount(input: { id: 1, balance: 20 }) { id account { balance name concurrencyToken } }`: `balance == 20`, `name == "First"`, the token differs from the one read before (the stamp hook ran).
  - Ledger: `Token_from_the_payload_is_accepted_by_the_next_update`.
  - Ledger: `Token_from_a_list_is_accepted` — taken from `accounts { nodes { concurrencyToken } }`.
  - Ledger: `Stale_token_is_precondition_failed` — row unchanged.
  - Ledger: `Shadow_token_update` — `updatePosting` with the posting's token succeeds; again with the same token fails with `PRECONDITION_FAILED`.
  - Ledger: `Absent_and_null_through_variables` — `mutation($input: UpdateAccountInput!) { updateAccount(input: $input) { id } }` with `{ id: 1, balance: 3 }` leaves `Note` as seeded (`"n"`), with `{ id: 1, note: null }` clears it, with `{ id: 1, name: null }` → `INVALID_ARGUMENT`, message `"The property 'name' of Account cannot be null."`.
  - Ledger: `Absent_and_null_in_literals` — the same three cases written inline.
  - Ledger: `Unprovided_variable_in_an_inline_object_is_absent` — `mutation($note: String) { updateAccount(input: { id: 1, note: $note }) { id } }` without `note` in the variables leaves `Note` unchanged (GraphQL spec: an unprovided variable without a default is absent).
  - Ledger: `Key_only_input_touches_the_row` — `updateAccount(input: { id: 1 })`: success, token changed, values unchanged.
  - Ledger: `Token_property_is_not_an_input_field` — `updateAccount(input: { id: 1, version: "…" })` is a validation error.
  - Ledger: `Update_of_a_hidden_row_is_not_found` — `updateAccount(input: { id: 2, balance: 1, concurrencyToken: <stale> })`: `NOT_FOUND`, message `"There is no Accounts with key 2."`.
  - Ledger: `Row_the_caller_no_longer_sees_is_null_in_the_payload` — `updateAccount(input: { id: 1, name: "Hidden" }) { id account { id } }`: `id == 1`, `account` null, no error.
  - Ledger: `Second_mutation_with_the_stale_token_fails_alone` — one request with `a: updateAccount(input: { id: 1, balance: 1, concurrencyToken: $t })` and `b: updateAccount(input: { id: 1, balance: 2, concurrencyToken: $t })`: `a` succeeds, `b` is `null` with one `PRECONDITION_FAILED` error whose path is `["b"]`, balance is 1.
  - Ledger: `Composite_key_update` — `updateLineItem(input: { orderNo: 1, lineNo: 2, text: "new" })`.
  - Sample: `Validation_hook_rejects_the_update` — `updateProduct` with `price: -1` → `INVALID`, message `"The price cannot be negative."`; `Update_of_another_tenants_product_is_not_found`; `Denied_update_is_not_authorized` (an authorizer denying `Operation.Update` → `AUTH_NOT_AUTHORIZED`).
  - Ledger: `Generated_on_update_property_is_not_an_input_field` — add `DateTime Touched` with `ValueGeneratedOnUpdate()` to `Memo`; `UpdateMemoInput` has no `touched` field.
- [ ] **Step 2: Run them** — `--filter-class "*UpdateTests"`. Expected: validation errors.
- [ ] **Step 3: Implement.** `UpdateResolver.Update` and `UpdateResolver.ReRead` follow `InsertResolver` (the payload's selection is built before the write, so that a selection too deep is refused before anything changes). Wire the field in `MutationTypeFactory` beside `create` and `delete`.
- [ ] **Step 4: Run the tests** — the class from step 1, then `dotnet test --project tests/LittleMonkeyGene.GraphQL.Tests`. Expected: PASS.
- [ ] **Step 5: Commit** — `graphql: update mutations through UpdateAsync, absent fields unchanged, with the concurrency token`.

### Task 4: Parity, smoke list, publish checks and docs

**Files:**
- Create: `tests/LittleMonkeyGene.GraphQL.Tests/Parity/WriteParityTests.cs`
- Modify: `tests/LittleMonkeyGene.GraphQL.Tests/Smoke/SmokeScenarios.cs`
- Modify: `README.md` (writes section), vault *Update and Delete Design* (status `built`), *GraphQL Adapter Design* (mutations), *Hook Pipeline Design* (status table row "Update and delete, and filters when locating a write target")

**Interfaces:**
- Consumes: the sample's `Supplier` with the shadow token `Version`, `SupplierVersionStamp`, `SupplierArchive` and `ArchivedSupplierFilter` (plan 2, task 5); `ParityTests`' way of starting the sample and calling OData, GraphQL and the in-process API.

- [ ] **Step 1: Write the failing tests** in `WriteParityTests`, each against the sample with three fresh suppliers (one per entry point):
  - `One_token_encoding_everywhere` — for one supplier, the in-process `WithConcurrencyTokens()` token, the OData `ETag` without `W/"…"`, and GraphQL `concurrencyToken` are the same string.
  - `Rename_through_each_entry_point` — the same rename through `PATCH`, `updateSupplier` and `UpdateAsync`, each with its current token: the three rows end equal apart from their codes, and each token changed.
  - `Stale_token_fails_alike` — `412` / `PRECONDITION_FAILED` / `ProblemKind.PreconditionFailed`, each with the message `"The entity was changed by someone else since it was read."`, and the row unchanged.
  - `Soft_delete_alike` — `DELETE`, `deleteSupplier`, `DeleteAsync`: each row stays with `Archived == true` and none of the three is readable through any entry point.
  - `Hidden_and_missing_alike` — an archived supplier's code and an unknown code answer `404` / `NOT_FOUND` / `ProblemKind.NotFound` through all three.
- [ ] **Step 2: Add the GraphQL smoke scenarios** (data scenarios): `createSupplier` with code `smoke-{Guid}`; read its `concurrencyToken`; `updateSupplier` with it (success); again with the same token (`PRECONDITION_FAILED`); `deleteSupplier` with the new token (success); lookup is `null`.
- [ ] **Step 3: Run** `--filter-class "*WriteParityTests"` and `--filter-class "*InProcessSmokeTests"`. Expected: PASS (tasks 0–3 and plan 2 built what they check; fix what does not hold before going on).
- [ ] **Step 4: Run** `dotnet test` (all projects), both publish checks of task 0 step 5, and the published smoke lists: seed and start it as `ci.yml`'s `publish-trimmed` job does (`dotnet run --project samples/LittleMonkeyGene.Samples.Shop -- --seed /tmp/lmg-shop.db`, then `ConnectionStrings__Shop="Data Source=/tmp/lmg-shop.db" /tmp/lmg-trim/LittleMonkeyGene.Samples.Shop --urls http://127.0.0.1:5199`), then `ODATA_SMOKE_URL=http://127.0.0.1:5199 dotnet test --project tests/LittleMonkeyGene.OData.Tests --filter-class "*PublishedSmokeTests"` and `GRAPHQL_SMOKE_URL=http://127.0.0.1:5199 dotnet test --project tests/LittleMonkeyGene.GraphQL.Tests --filter-class "*PublishedSmokeTests"`. Expected: PASS, "No trim or AOT warnings." Then the coverage summary per `~/.claude/CLAUDE.md`; line coverage of `LittleMonkeyGene.OData` and `LittleMonkeyGene.GraphQL` does not fall below `main`'s.
- [ ] **Step 5: Update the README and the vault notes.** Full `dotnet build`, 0 warnings.
- [ ] **Step 6: Commit** — `tests, docs: write parity across OData, GraphQL and the in-process API, and the GraphQL write smoke list` (the vault separately in its own repository).
