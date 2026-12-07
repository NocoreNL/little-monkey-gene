# Operations, Plan 2: OData Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The OData adapter exposes every operation of plan 1:
- functions over `GET` with inline or aliased parameters;
- actions over `POST` with a JSON body;
- bound to an entity, a collection, or the end of a navigation path, or unbound through imports.

It writes `$metadata` with complex types, return types, navigation sources and `Core.DefaultNamespace`. Composable function results take the full query options.

**Architecture:**
- `EdmModelFactory` adds complex types, functions, actions and imports from `ApiModel.Operations` and the generated `OperationTable<TContext>`.
- `ODataRequestHandler` resolves operation segments with `UnqualifiedODataUriResolver` and dispatches them to a new `OperationHandler`.
- Composable functions feed `Compose<T>` into the existing `ReadTargetAsync` path, so `$filter`, `$orderby`, paging, `$count`, `$select` and `$expand` work as for a set.
- Other results go through new writers in `ResourceWriter`: property responses for primitives and complex values, and collection writers.

**Tech Stack:** .NET 11, ASP.NET Core, Microsoft.OData.Core / Edm 9 (`EdmFunction`, `EdmAction`, `EdmFunctionImport`, `EdmActionImport`, `EdmComplexType`, `UnqualifiedODataUriResolver`, `ODataParameterReader`, `ODataCollectionWriter`), EF Core 11. Tests run on SQLite by default and on SQL Server and PostgreSQL through `tests/LittleMonkeyGene.Testing`.

**Spec:** the vault note *Operations Design* (approved 2026-12-06), sections "Result shapes", "Binding", "OData" and "Testing". Plan 1 (`docs/superpowers/plans/2026-12-06-operations-1-core.md`) ships the Core surface used here: `ApiModel.Operations`, `OperationTable<TContext>`, `IApiCaller.InvokeAsync`, `IApiCaller.Compose<T>`, `OperationCall`, `OperationOutcome`, and the sample operations.

## Global Constraints

- Branch `feature/operations`, after plan 1.
- Plan 1's constraints apply: 0 warnings, StyleCop, XML docs, no reflection on a request path, clean trimmed/AOT publish, commit style, `docs/api/` untouched.
- Operations use the schema namespace (the context's namespace, or `Default`). `$metadata` annotates it with `Core.DefaultNamespace`, and both `Name(…)` and `Namespace.Name(…)` resolve.
- Statuses and messages, exact:
  - wrong method → `405` with `Allow: GET` (functions) or `Allow: POST` (actions), message `"The function {Name} answers GET only."` / `"The action {Name} answers POST only."`;
  - a segment after an operation other than `/$count` after a composable collection function → `404` `"Nothing can follow the operation {Name} in the path."`;
  - a query option on a non-composable result other than `$select` / `$expand` on an entity result → `400` `"{option} cannot be applied to the result of {Name}."`;
  - a missing or invalid parameter → `400` with ODataLib's message, or the table's `"The parameter {Name} of {Operation} is required."`.
- One caller per request (`RequestCallers` rule): the handler uses the request's single `Caller(http)`.
- Tests use xUnit v3 with AwesomeAssertions, through `ShopFactory` (the sample, with the generated tables) unless a test needs `ODataTestHost`.

## Review Focus

1. **A function parameter given as an alias that is never defined** (`Cheap(maxPrice=@p)` without `@p`). Expected: `400` naming the alias, never a null argument. Pinned in task 3 (`Undefined_alias_is_400`).
2. **A composable function followed to its second page.** The next link repeats the function call with its parameters and keeps `$filter`, and page 2 is filtered like page 1. Pinned in task 3 (`Next_link_of_a_composable_function_repeats_the_call`).
3. **An action body with the parameters in a different order, extra members, or `@odata.type` annotations.** Order does not matter; an unknown member is `400`; annotations are ignored. Pinned in task 4 (`Body_member_order_does_not_matter`, `Unknown_body_member_is_400`).
4. **`If-Match: *` on a bound action whose target is hidden.** Expected: `412`, as for `PATCH`, not `404`. Pinned in task 4 (`If_match_star_on_a_hidden_target_is_412`).
5. **An operation whose name equals an entity type's name in the same namespace** (`Product` action). Expected: startup fails with a message naming both. The generator's LMG021 covers sets and members, not type names, which only the EDM sees. Pinned in task 1 (`Operation_named_like_a_type_stops_startup`).

## File Structure

| File | Change | Responsibility |
|---|---|---|
| `src/LittleMonkeyGene.OData/Edm/OperationEdm.cs` | Create | Complex types, functions, actions, imports, annotations |
| `src/LittleMonkeyGene.OData/Edm/EdmModelFactory.cs`, `EdmTypes.cs`, `ODataSchema.cs` | Modify | Call `OperationEdm`; complex and collection references; operation lookup |
| `src/LittleMonkeyGene.OData/Descriptors/ODataOperation.cs` | Create | Per-operation adapter view: Edm operation, Core binding, table entry |
| `src/LittleMonkeyGene.OData/Http/ODataRequestHandler.cs` | Modify | Resolver, segment checks, dispatch |
| `src/LittleMonkeyGene.OData/Http/OperationHandler.cs`, `OperationArguments.cs` | Create | Invoke and answer; parameters from URL and body |
| `src/LittleMonkeyGene.OData/Http/ResourceWriter.cs` | Modify | Property, complex and collection responses |
| `src/LittleMonkeyGene.OData/Http/ReadHandler.cs`, `PathWalker.cs` | Modify | A composable root; bound targets on a path |
| `src/LittleMonkeyGene.OData/ODataServiceCollectionExtensions.cs` | Modify | Read the `OperationTable<TContext>` |
| `tests/LittleMonkeyGene.OData.Tests/Http/OperationMetadataTests.cs`, `FunctionTests.cs`, `ActionTests.cs`, `OperationPathTests.cs` | Create | Tests per task |

---

### Task 1: `$metadata`

**Files:**
- Create: `src/LittleMonkeyGene.OData/Edm/OperationEdm.cs`, `src/LittleMonkeyGene.OData/Descriptors/ODataOperation.cs`
- Modify: `EdmModelFactory.cs`, `EdmTypes.cs`, `ODataSchema.cs`, `ODataService.cs` (pass the table; pass the logger to `ApiModelValidator.Validate` for plan 1's event 3), `ODataServiceCollectionExtensions.cs`
- Test: `tests/LittleMonkeyGene.OData.Tests/Http/OperationMetadataTests.cs`

**Interfaces:**
- Consumes: `ApiModel.Operations`, plus `OperationTable<TContext>` read like `EntityTable<TContext>` at `ODataServiceCollectionExtensions.cs:41`. A missing table means no operations.
- Produces:
  - `internal sealed record ODataOperation(OperationBinding Core, OperationEntry Entry, IEdmOperation Edm, IEdmOperationImport? Import)`
  - `ODataSchema.FindOperation(IEdmOperation)` and `ODataSchema.FindOperation(IEdmOperationImport)`
  - `EdmTypes.Reference(Type, bool isNullable)` resolves record types to `EdmComplexType` (named after the CLR type through `ReserveName`), and `IReadOnlyList<T>` / `T[]` to `EdmCollectionTypeReference`.

- Rules (spec "OData", "Result shapes"):
  - Functions: `EdmFunction(ns, name, returnType, isBound, entitySetPathExpression, isComposable: Shape == Query)`. Actions: `EdmAction(ns, name, returnType or null for NoResult, isBound, entitySetPathExpression)`.
  - The binding parameter is named `bindingParameter`, typed to the entity, or to `Collection(entity)` for collection binding. Its other parameters come from `Entry.Parameters`.
  - Entity returns are `Nullable="true"`. Values follow `ParameterEntry`/record nullability.
  - Bound operations that return entities of the bound type get `EntitySetPath = "bindingParameter"`; others returning entities get no path, and their result is written against the result type's set.
  - Unbound operations get an `EdmFunctionImport` / `EdmActionImport` on the container, with `EntitySet` = the result type's set when it returns entities. Function imports have `IncludeInServiceDocument = Parameters.Count == 0`.
  - The namespace gets `Core.DefaultNamespace` = true (a `EdmVocabularyAnnotation` on the schema-level `IEdmSchemaElement` target, as `CoreVocabularyModel.DefaultNamespaceTerm`).
  - Names go through `ReserveName`, so a clash with a type stops startup.

- [ ] **Step 1: Write the failing tests** in `OperationMetadataTests`, against the sample through `ShopFactory`:
  - `Metadata_lists_the_sample_operations`: parse `$metadata` with `CsdlReader`. `CheapProducts` is an unbound composable function with a `FunctionImport` and `EntitySet="Products"`. `Discontinue` is a bound action with `bindingParameter` of type `ShopSample.Product` (use the sample's namespace) and `EntitySetPath="bindingParameter"`. `ArchiveDiscontinued` is bound to `Collection(…Product)` and returns `Edm.Int32`. `CategorySummary` returns a complex `CategoryStats` with `Products: Edm.Int32` and `AveragePrice: Edm.Double`.
  - `Metadata_validates`: `model.Validate(out var errors)` gives no errors.
  - `Default_namespace_is_annotated`.
  - `Service_document_lists_parameterless_function_imports_only`.
  - `Operation_named_like_a_type_stops_startup` (Review Focus 5): use `ODataTestHost` with a hand-built model.
- [ ] **Step 2: Run** `dotnet test --project tests/LittleMonkeyGene.OData.Tests --filter-class "*OperationMetadataTests"`. Expected: fail.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** the class, then the OData suite. Expected: pass (existing `$metadata` tests unchanged, apart from the new annotation where they compare full documents; update those comparisons).
- [ ] **Step 5: Commit** `odata: $metadata lists functions, actions, imports and complex types, with Core.DefaultNamespace`.

### Task 2: Routing and parameters

**Files:**
- Create: `src/LittleMonkeyGene.OData/Http/OperationHandler.cs`, `OperationArguments.cs`
- Modify: `ODataRequestHandler.cs` (L172 `CheckSegments`, L241 parser, L256 dispatch)
- Test: `tests/LittleMonkeyGene.OData.Tests/Http/FunctionTests.cs` (first part)

**Interfaces:**
- Produces:
  - `parser.Resolver = new UnqualifiedODataUriResolver { EnableCaseInsensitive = false }`.
  - `CheckSegments` accepts `OperationSegment` / `OperationImportSegment` as the last segment. It also accepts them before a final `CountSegment` when the function is composable and returns a collection; anything after them gets the `404` above.
  - Dispatch: a path ending in an operation (or operation + `$count`) goes to `OperationHandler.HandleAsync(ODataRequest<TContext> request, ODataOperation operation, CancellationToken ct)` before any set/key branch.
  - `OperationArguments.FromUrl(OperationSegment|OperationImportSegment, ODataRequest)` and `OperationArguments.FromBodyAsync(ODataRequest, IEdmAction)` both return `IReadOnlyDictionary<string, object?>`. Values are converted to CLR with `ODataPayloadValueConverter` and the parameter's type: enums by member name, records through `RecordEntry` create, collections into `List<T>`. The result is handed to `Entry.CreateArgs`.

- [ ] **Step 1: Write the failing tests** (in `FunctionTests`):
  - `PriceCount(minPrice=10)` → `200`, `{"@odata.context":"…/$metadata#Edm.Int32","value":2}` (count from `ShopSeed` for tenant 1; assert on the seed-derived value).
  - `Qualified_name_resolves`: `ShopSample.PriceCount(minPrice=10)`.
  - `Alias_parameter`: `PriceCount(minPrice=@p)?@p=10`.
  - `Undefined_alias_is_400` (Review Focus 1).
  - `Missing_parameter_is_400`.
  - `POST_to_a_function_is_405_with_Allow_GET`.
  - `Segment_after_a_function_is_404`.
- [ ] **Step 2: Run.** Expected: fail.
- [ ] **Step 3: Implement** routing, argument reading, and the scalar answer: an `ODataProperty`-style response written with `ODataMessageWriter.WritePropertyAsync`, context URL `#Edm.Int32`.
- [ ] **Step 4: Run.** Expected: pass.
- [ ] **Step 5: Commit** `odata: operation segments route to an operation handler; function parameters from the URL and aliases`.

### Task 3: Function results

**Files:**
- Modify: `OperationHandler.cs`, `ResourceWriter.cs`, `ReadHandler.cs` (`ReadTargetAsync` accepts a root `ApiQuery<T>` from `Compose<T>`), `ODataWindow.cs` (the next link keeps the operation segment and its parameters; it already builds from the request URL, so only add a test that proves it)
- Test: `tests/LittleMonkeyGene.OData.Tests/Http/FunctionTests.cs`

**Interfaces:**
- Consumes: `IApiCaller.Compose<T>` through a visitor on `ODataEntitySet<T>` for the result entity type (`schema.FindSet(ResultEntityType)`), and `IApiCaller.InvokeAsync` with `ResultCap = Options.PageSize`.
- Produces:
  - `ResourceWriter.WriteValueAsync(ODataRequest, IEdmTypeReference type, object? value, CancellationToken)` handles primitives, enums, complex values (`ODataResource` from `RecordEntry` getters), and collections of either (`CreateODataCollectionWriterAsync` / a resource set writer of complex values).
  - Entity and entity-list results without `$select` / `$expand` are written from `OperationOutcome.Value` (already re-read by Core) with `WriteEntityAsync` / `WriteFeedAsync`. With `$select` or `$expand`, the handler reads the returned keys again through `ReadTargetAsync` on `Caller.Query<T>().Where(keys)`, so the projection, its filters and its caps apply as for any read (one extra query, in the same request's operation budget).
  - `null` entity result → `204`.

- [ ] **Step 1: Write the failing tests**:
  - `Composable_function_with_query_options`: `CheapProducts(maxPrice=100)?$filter=Discontinued eq false&$orderby=Name&$select=Name&$count=true` → `@odata.context` `#Products(Name)`, the expected names, and `@odata.count`.
  - `Composable_function_with_expand`: `…?$expand=Category`.
  - `Composable_function_count_segment`: `CheapProducts(maxPrice=100)/$count` → `text/plain` count.
  - `Next_link_of_a_composable_function_repeats_the_call` (Review Focus 2): page size 1 through `ShopFactory` options, then follow the link.
  - `Bound_function_returns_a_complex_value`: `Categories(1)/CategorySummary()` → `{"@odata.context":"…#ShopSample.CategoryStats","Products":…,"AveragePrice":…}`.
  - `Bound_function_on_a_hidden_entity_is_404`: tenant 2's category.
  - `Query_option_on_a_value_result_is_400`.
  - `Function_result_hides_filtered_rows`: tenant 1 never sees Drill through `CheapProducts`.
  - `Denied_result_type_is_403`: an `ODataTestHost` model whose `IAuthorize<Product>` denies `Read` → `CheapProducts` is `403`.
- [ ] **Step 2: Run.** Expected: fail.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** the class and the OData suite. Expected: pass.
- [ ] **Step 5: Commit** `odata: function results: composable reads with every query option, entities, complex values, primitives and collections`.

### Task 4: Actions

**Files:**
- Modify: `OperationHandler.cs`, `OperationArguments.cs`
- Test: `tests/LittleMonkeyGene.OData.Tests/Http/ActionTests.cs`

**Interfaces:**
- Parameters from the body: `ODataMessageReader.CreateODataParameterReaderAsync(action)`, inside the same content-type, `MaxBodySize` and `BodyLimitStream` checks as `ResourceReader.ReadValuesAsync`. A body is required when the action has parameters; an empty body is accepted for a parameterless action.
- `If-Match` goes through `ETags.Expected` into `OperationCall.Expected`, and the answer through `IfMatch.Answer`.
- The result: `NoResult` → `204`; an entity → `200` with an `ETag` header from `OperationOutcome.Token` when the type has a concurrency token; values as in task 3.
- Query options on an action request → `400` (`ODataQueryOptions.RefuseAll`).

- [ ] **Step 1: Write the failing tests**:
  - `Discontinue_sets_the_flag_and_returns_the_product`: `POST /odata/Products({hammer})/Discontinue` with `{"Reason":"old"}` → `200`, `Discontinued: true`.
  - `PATCH_of_Discontinued_is_refused_by_the_hook`: the sample hook → `403` (or the hook's kind).
  - `ArchiveDiscontinued_returns_the_count`: `POST /odata/Products/ArchiveDiscontinued` → `{"value":1}` (Saw), and Saw is gone.
  - `RestockAll_is_204`.
  - `GET_to_an_action_is_405_with_Allow_POST`.
  - `Body_member_order_does_not_matter` and `Unknown_body_member_is_400` (Review Focus 3).
  - `Missing_body_is_400`, `Wrong_content_type_is_415`, `Body_over_the_limit_is_413`.
  - `If_match_stale_is_412`, `If_match_star_on_a_hidden_target_is_412` (Review Focus 4). These use the sample's `Supplier` (it has a shadow version token): a test-only bound action `RenameSupplier` registered in an `ODataTestHost` model, or a sample action on `Supplier` if one is added in plan 1. Prefer the test host.
  - `Action_failure_rolls_back`: a hook rejection inside `RestockAll` (an `ODataTestHost` hook) leaves every `StockLevel` unchanged.
  - `Anonymous_caller_is_refused_by_the_operation_authorizer`: `Discontinue` without `X-User` → `401` challenge or `403`, as `ODataErrors` decides for an unauthenticated Forbidden.
- [ ] **Step 2: Run.** Expected: fail.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run.** Expected: pass.
- [ ] **Step 5: Commit** `odata: actions over POST with JSON parameters, If-Match, and 204 for actions without a result`.

### Task 5: Bound operations on navigation paths

**Files:**
- Modify: `PathWalker.cs`, `OperationHandler.cs`
- Test: `tests/LittleMonkeyGene.OData.Tests/Http/OperationPathTests.cs`

**Interfaces:**
- The path before the operation segment is walked by `PathWalker` as for a read. Every hop is checked with its anchors, so a hidden or missing hop is `404`.
- Entity-bound: `OperationCall.Key` is the last key, and `Path` holds the hops (`NavigationHop` list) for filter scopes.
- Collection-bound: `OperationCall.Collection` is the walked `ApiQuery<T>`.
- The path limit is `MaxPathNavigations`, as for reads.

- [ ] **Step 1: Write the failing tests**:
  - `Bound_action_at_the_end_of_a_path`: `POST /odata/Categories({tools})/Products({hammer})/Discontinue`.
  - `Hidden_middle_hop_is_404`.
  - `Key_not_under_the_parent_is_404`: Hammer through another category.
  - `Collection_action_on_a_path_acts_on_that_collection_only`: `POST /odata/Categories({tools})/Products/ArchiveDiscontinued` deletes only the tools' discontinued products.
  - `Composable_function_bound_to_a_path_collection` (if the sample has a collection-bound composable function; otherwise skip this test and say so in the commit).
  - `Path_over_the_limit_is_400`.
- [ ] **Step 2: Run.** Expected: fail.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run.** Expected: pass.
- [ ] **Step 5: Commit** `odata: bound operations at the end of navigation paths`.

### Task 6: Conformance, smoke, providers, docs

**Files:**
- Modify: `tests/LittleMonkeyGene.OData.Tests/Smoke/*` (add an operation call per shape to the published smoke run), `CHANGELOG.md`, `README.md`, `docs/real-database-findings.md`, `.github/workflows/ci.yml`

- [ ] **Step 1: Add** to the smoke scenarios (run against the trimmed and AOT publish): `PriceCount`, `CheapProducts?$top=1`, `CategorySummary`, `Discontinue`.
- [ ] **Step 2: Run** `build/check-publish-warnings.sh` and the published smoke (`ODATA_SMOKE_URL`, with `ODATA_SMOKE_AOT=1` for AOT). Expected: clean and passing on the trimmed publish. On AOT, data queries fail in EF as recorded in `docs/spike-1-findings.md`; `$metadata` must still pass.
- [ ] **Step 3: Run** `build/test-providers.sh all`. Expected: pass. Update the CI minimum (the total minus 10) and the findings' totals paragraph.
- [ ] **Step 4: Write** the changelog entries (OData operations; a heads-up that `$metadata` now carries `Core.DefaultNamespace` and that segments which were `400` "not supported" now resolve as operations) and the README section.
- [ ] **Step 5: Commit** `odata: operations in the smoke run; docs, changelog and test totals`.
