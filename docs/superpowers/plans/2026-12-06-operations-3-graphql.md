# Operations, Plan 3: GraphQL Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The GraphQL adapter exposes every operation of plan 1 as a root field. Functions become `Query` fields and actions become `Mutation` fields, with the names, argument shapes and nullability of the spec. Composable functions are connection fields with `where`, `order` and paging. The same operations give the same results and refusals as OData and in-process.

**Architecture:**
- `GraphQLSchemaBuilder` adds an `Operation` model per operation (its field name, its arguments from the `OperationTable<TContext>` entry, and its result type). Each name is reserved through the existing `ReserveTypeName` and root-field checks.
- `GraphQLTypeFactory` and `MutationTypeFactory` emit the fields, plus object types for result records and input types for argument records.
- A new `OperationResolver` reads arguments with `InputLiterals`, calls `IApiCaller.InvokeAsync` or `Compose<T>` on the request's caller, and maps problems with `ProblemErrors`.
- Composable functions reuse `ReadResolvers.List` with a root taken from `Compose<T>`.

**Tech Stack:** .NET 11, Hot Chocolate 16.7.8 (configuration objects through `GraphQLTypeModule<TContext>`), EF Core 11. Tests run on SQLite by default and on SQL Server and PostgreSQL through `tests/LittleMonkeyGene.Testing`.

**Spec:** the vault note *Operations Design* (approved 2026-12-06), sections "GraphQL" and "Testing". Plan 1 ships the Core surface; plan 2 ships OData, which the parity tests compare against.

## Global Constraints

- Branch `feature/operations`, after plans 1 and 2.
- Plan 1's constraints apply.
- Names, exact (spec "GraphQL"), with `GraphQLNames.ToCamelCase` applied to the operation name (`N`):

  | Operation | Root field |
  |---|---|
  | Unbound | `N` |
  | Entity-bound | `N` + the entity type's CLR name (`discontinueProduct`, `categorySummaryCategory`) |
  | Collection-bound | `N` + the set name, unless `N` already ends with the set name, case-insensitive (`archiveDiscontinuedProducts`; `cheapProducts` stays as it is) |

- Arguments: functions take flat arguments named after the record's members in camel case, and entity-bound functions add one argument per key field, as the lookup field does. Actions take one `input: {Field}Input!`, holding the record's members, the key fields of an entity-bound action, and an optional `concurrencyToken: String` when the bound type has a concurrency token. A record member named like a key field or `concurrencyToken` stops startup with a message naming both.
- Types: a result record is an object type named after its CLR type, and an argument record is an input type named `{ClrName}Input`. A `NoResult` action returns `Boolean` (always `true` on success). A composable function returns `{Set}Connection`. Entity results are nullable, and value results follow C# nullability.
- Every operation field calls `state.EnterRootField(options.MaxRootFieldsPerRequest)` first, runs inside `OperationGate.RunAsync`, and charges entity results to `state.Entities` (`LoadAsync` for composable reads, as `List` does; `Reserve(n)` for re-read lists, with `ResultCap = MaxEntitiesPerField`).
- Errors go through `ProblemErrors.ToError` and `FromException`, with the existing codes. A bad argument is `INVALID_ARGUMENT`.

## Review Focus

1. **Two root fields invoking the same action in one request (aliases).** Each is its own operation and its own unit. Without an `IDbContextFactory` they run one after the other; with one, each gets its own context. Neither sees the other's uncommitted writes. Pinned in task 3 (`Aliased_actions_run_as_separate_units`).
2. **A function whose argument record has a nullable member left out.** The member is `null`, not an error; a non-nullable one is `INVALID_ARGUMENT` naming the member. Pinned in task 2 (`Omitted_nullable_argument_is_null`).
3. **An operation name that collides with an existing root field** (an unbound function `products`). Startup fails, naming both. Pinned in task 1 (`Operation_field_colliding_with_a_list_field_stops_startup`).
4. **A composable function selected with `totalCount`-style fields and `after` cursors.** Paging works exactly as for the set's list field. The cursor stays valid on page 2 because it is computed over the composed query. Pinned in task 2 (`Composable_function_pages_with_after`).
5. **An action that fails after its hooked write, inside a request that also has a successful query field.** The action field errors and the query field still returns data (partial results). Pinned in task 3 (`Failed_action_does_not_fail_other_fields`).

## File Structure

| File | Change | Responsibility |
|---|---|---|
| `src/LittleMonkeyGene.GraphQL/Schema/GraphQLSchemaModel.cs`, `GraphQLSchemaBuilder.cs` | Modify | The `Operation` model, names, collision checks |
| `src/LittleMonkeyGene.GraphQL/Schema/OperationTypeFactory.cs` | Create | Fields, record object and input types |
| `src/LittleMonkeyGene.GraphQL/Schema/GraphQLTypeFactory.cs`, `MutationTypeFactory.cs`, `GraphQLTypeModule{TContext}.cs` | Modify | Add the operation fields to `Query` / `Mutation` |
| `src/LittleMonkeyGene.GraphQL/Execution/OperationResolver.cs`, `OperationInputs.cs` | Create | Resolve; read arguments |
| `src/LittleMonkeyGene.GraphQL/Execution/ReadResolvers.cs` | Modify | `List` accepts a root from `Compose<T>` |
| `src/LittleMonkeyGene.GraphQL/GraphQLApiServiceCollectionExtensions.cs`, `Execution/GraphQLService{TContext}.cs` | Modify | Read `OperationTable<TContext>`; pass the logger to `ApiModelValidator.Validate` |
| `tests/LittleMonkeyGene.GraphQL.Tests/Http/OperationSchemaTests.cs`, `FunctionFieldTests.cs`, `ActionFieldTests.cs`, `Parity/OperationParityTests.cs` | Create | Tests per task |

---

### Task 1: Schema

**Files:**
- Create: `OperationTypeFactory.cs`
- Modify: `GraphQLSchemaModel.cs`, `GraphQLSchemaBuilder.cs`, `GraphQLTypeFactory.cs` (L47 `Query`), `MutationTypeFactory.cs` (L46), `GraphQLTypeModule{TContext}.cs` (L39), `GraphQLApiServiceCollectionExtensions.cs`, `GraphQLService{TContext}.cs`
- Test: `tests/LittleMonkeyGene.GraphQL.Tests/Http/OperationSchemaTests.cs`

**Interfaces:**
- Produces: `internal sealed class Operation` in `GraphQLSchemaModel` with:
  - `OperationBinding Core`, `OperationEntry Entry`
  - `string FieldName`, `bool IsMutation`
  - `Entity? Bound`, `Entity? ResultEntity`
  - `IReadOnlyList<OperationArgument> Arguments`, where `OperationArgument(string FieldName, string MemberName, IGraphQLInputType …)` (the builder picks the HC type reference form already used for scalars)
  - `string? InputTypeName`, `string ResultTypeName`
- `GraphQLSchemaModel.Operations` lists them. A missing table means no operations.
- Scalars, enums and nullability reuse `GraphQLScalars.Of` and `GraphQLExposureRules.Enum`. A type neither supports stops startup; LMG024 already refuses these at compile time, so the check is a backstop.

- [ ] **Step 1: Write the failing tests** in `OperationSchemaTests`, querying `__schema` / `__type` through `GraphQLTestHost` (the Shop sample's operations):
  - `Query_has_function_fields`: `cheapProducts(maxPrice: Float!): ProductsConnection` (with `where`, `order`, `first`, `after`), `priceCount(minPrice: Float!): Int!`, `categorySummaryCategory(id: Int!): CategoryStats`.
  - `Mutation_has_action_fields`: `discontinueProduct(input: DiscontinueProductInput!): Product`, `archiveDiscontinuedProducts: Int!`, `restockAll(input: RestockAllInput!): Boolean!`.
  - `Input_holds_key_and_members`: `DiscontinueProductInput { id: Int!, reason: String! }`.
  - `Record_types_are_object_types`: `CategoryStats { products: Int!, averagePrice: Float! }`.
  - `Operation_field_colliding_with_a_list_field_stops_startup` (Review Focus 3), with a hand-built model.
  - `Member_named_like_a_key_stops_startup`.
- [ ] **Step 2: Run** `dotnet test --project tests/LittleMonkeyGene.GraphQL.Tests --filter-class "*OperationSchemaTests"`. Expected: fail.
- [ ] **Step 3: Implement.** Names come from the rule table. Actions without parameters and without a key take no `input` argument at all (`archiveDiscontinuedProducts`).
- [ ] **Step 4: Run** the class and the GraphQL suite. Expected: pass.
- [ ] **Step 5: Commit** `graphql: operations as root Query and Mutation fields, with record object and input types`.

### Task 2: Function fields

**Files:**
- Create: `src/LittleMonkeyGene.GraphQL/Execution/OperationResolver.cs`, `OperationInputs.cs`
- Modify: `ReadResolvers.cs` (`List` gains an overload taking `Func<IApiCaller, ApiQuery<T>>` for its root, through the existing set visitor)
- Test: `tests/LittleMonkeyGene.GraphQL.Tests/Http/FunctionFieldTests.cs`

**Interfaces:**
- `OperationInputs.Read(Operation op, IResolverContext context)` returns `(object? Key, IReadOnlyDictionary<string, object?> Values)`. It reads the arguments (functions) or the `input` object (actions), using `InputLiterals.Read` and `MutationInputs.Key` / `Token`, and leaves out record members that are absent and nullable. The values go to `Entry.CreateArgs`.
- `OperationResolver.Function(Operation op, GraphQLOptions options, ILogger logger)` returns a `FieldResolverDelegate` built on `ReadResolvers.ResolveAsync`. A composable function delegates to `List` with the composed root.

- [ ] **Step 1: Write the failing tests**:
  - `Scalar_function`: `{ priceCount(minPrice: 10) }` → the seed-derived count.
  - `Composable_function_with_where_order_and_nodes`.
  - `Composable_function_pages_with_after` (Review Focus 4).
  - `Bound_function_returns_record`: `categorySummaryCategory(id: …) { products averagePrice }`.
  - `Bound_function_on_hidden_entity_is_null_with_NOT_FOUND`: assert the error code `NOT_FOUND` and `data.categorySummaryCategory == null`.
  - `Omitted_nullable_argument_is_null` (Review Focus 2), using a test-host function with a nullable member.
  - `Missing_required_argument_is_INVALID_ARGUMENT`. Hot Chocolate's validation answers this as a request error; assert the code it gives and record it in the test name if it is not `INVALID_ARGUMENT`.
  - `Function_counts_against_root_fields`: 33 aliased calls with `MaxRootFieldsPerRequest = 32` → `INVALID_ARGUMENT`.
  - `Denied_result_type_is_AUTH_NOT_AUTHORIZED`.
- [ ] **Step 2: Run.** Expected: fail.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run.** Expected: pass.
- [ ] **Step 5: Commit** `graphql: function fields, composable functions as connections`.

### Task 3: Action fields

**Files:**
- Modify: `OperationResolver.cs`
- Test: `tests/LittleMonkeyGene.GraphQL.Tests/Http/ActionFieldTests.cs`

**Interfaces:**
- `OperationResolver.Action(Operation op, GraphQLOptions options, ILogger logger)` returns a `FieldResolverDelegate`.
- The key comes from `input`, and `concurrencyToken` from `MutationInputs.Token`, into `OperationCall.Expected`.
- An entity result is written as the entity type. Its selection depth is checked with `MutationPayloads.CheckSelection` before invoking, and it is charged with `Reserve(1)`.
- `NoResult` resolves to `true`.

- [ ] **Step 1: Write the failing tests** (the `Microsoft…` / `Autofac…` / `AutofacContextFactory…` subclasses, as `InsertTests` does):
  - `Discontinue_through_the_mutation`: `discontinueProduct(input: { id: …, reason: "old" }) { id discontinued }`.
  - `Update_of_discontinued_is_refused_by_the_hook`: `updateProduct` with `discontinued: true` → the hook's code.
  - `Archive_returns_count`.
  - `Restock_returns_true`.
  - `Stale_concurrency_token_is_PRECONDITION_FAILED`: a test-host action on `Supplier`.
  - `Aliased_actions_run_as_separate_units` (Review Focus 1).
  - `Failed_action_does_not_fail_other_fields` (Review Focus 5).
  - `Anonymous_caller_is_AUTH_NOT_AUTHENTICATED`.
- [ ] **Step 2: Run.** Expected: fail.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run.** Expected: pass on all three container variants.
- [ ] **Step 5: Commit** `graphql: action fields with the key and concurrency token in input`.

### Task 4: Parity, providers, docs

**Files:**
- Create: `tests/LittleMonkeyGene.GraphQL.Tests/Parity/OperationParityTests.cs` (follow the existing `Parity/` tests that compare OData, GraphQL and in-process)
- Modify: `CHANGELOG.md`, `README.md`, `docs/real-database-findings.md`, `.github/workflows/ci.yml`

- [ ] **Step 1: Write the failing tests** in `OperationParityTests`, through OData, GraphQL and the generated in-process methods, on the same seeded database:
  - each sample operation gives equal values: for entities, compare by key and properties;
  - the same refusals: a hidden bound target (OData `404`, GraphQL `NOT_FOUND`, in-process `NotFound`) and a denied operation.
  - Path forms are OData-only, as the spec says.
- [ ] **Step 2: Run.** Expected: pass. Tasks 1–3 should already make them pass; a failure is a bug to fix in the adapter that disagrees.
- [ ] **Step 3: Run** `build/test-providers.sh all` and `build/check-publish-warnings.sh`. Expected: pass and clean. Update the CI minimum (the total minus 10) and the totals paragraph in the findings.
- [ ] **Step 4: Write** the changelog entries (GraphQL operation fields; a heads-up on the new root field names, which could collide with names a host adds itself) and the README section. Then set the vault note's status to `built` once the branch is merged (outside this repository).
- [ ] **Step 5: Commit** `graphql: operation parity with OData and in-process; docs, changelog and test totals`.
