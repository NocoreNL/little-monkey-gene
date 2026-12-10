# IConfigureApi Exposure Rules Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A context declares in one place which sets are hidden, which are reachable only through navigations, and which navigations are hidden. OData, GraphQL, the in-process API, the operations and the OpenAPI document all honour it.

**Architecture:**
- `IConfigureApi<TContext>` has a static abstract `ConfigureApi(ApiConfiguration<TContext> api)`. The generator detects it on the marked context and makes `BuildModel()` call it before `Build()`.
- `ApiConfiguration<TContext>` records the declarations from lambdas over the context and the entity types.
- `ApiModelBuilder.Build` applies them:
  - **Hidden types:** a hidden entity type is not registered, together with every navigation to it.
  - **Hidden navigations:** a hidden navigation is not registered.
  - **Nested-only types:** these stay registered with a `NestedOnly` flag on the `EntityBinding`.
- From there, the existing machinery does most of the work, because adapters and Core already ignore unregistered types and navigations (`ApiModel.CanNavigate`, `FindEntity`, `FindNavigation`). That machinery is told the difference between "left out by configuration" (no warning) and "cannot be served" (a warning, as now).
- The nested-only state is new behaviour in each surface, described per task.

**Tech Stack:** .NET 11, EF Core 11, Roslyn generators, Microsoft.OData 9, Hot Chocolate 16.

**Spec:** the vault note *Hook Pipeline Design*, section "Shaping the API surface (decided)", and its analyzer table rows "Navigation to a type with no `DbSet` that is not hidden" and "`ConfigureApi` lambda that is not a plain property access". Background: *In-Process API Design* ("The typed route honours what `IConfigureApi` declares"), *Operations Design* ("Exposure"), *OpenAPI Design* ("Exposure").

## Global Constraints

- Branch `feature/configure-api` from `main` after the follow-ups plan is merged.
- **Naming deviation:** the configuration type is `ApiConfiguration<TContext>`, not the design's `ApiModel<TContext>`, because a public `ApiModel` class already exists. The rest of the design's surface is kept:

  ```csharp
  public partial class ShopContext : DbContext, IConfigureApi<ShopContext>
  {
      public static void ConfigureApi(ApiConfiguration<ShopContext> api) => api
          .Hide(db => db.AuditEntries)
          .NestedOnly(db => db.OrderLines)
          .Hide<Order>(o => o.InternalNotes);
  }
  ```

- **New analyzer IDs:**
  - **LMG032**, Error: a `ConfigureApi` lambda that is not a plain property access on its parameter.
  - **LMG033**, Warning: a navigation to a type with no `DbSet` that is not hidden. Startup remains authoritative.
- **Hidden** means absent everywhere: no set, no type, no navigation to it in OData, GraphQL or in-process. In-process `Query<T>()`, writes and hops on a hidden type answer the same `NotFound` `"There is no entity set of {T}."` as a type without a set.
- **Nested-only:**

  | Surface | Behaviour |
  |---|---|
  | OData | The type and its EDM entity set stay, because navigation targets need a set. The set has `IncludeInServiceDocument = false`, and addressing it at the top level (`/OrderLines`, `/OrderLines(1)`, `$count`) is `404` with the message for an unknown segment. It stays readable through navigations and `$expand`, and writable nowhere (writes through navigations are already refused). |
  | GraphQL | The object type stays; no root list or lookup field, and no `create`/`update`/`delete` mutations. |
  | In-process | `Query<T>()`, `InsertAsync` and the other writes on `T` answer the not-found problem; hops into `T` work. |
  | Operations | An operation bound to a hidden type stops startup with `InvalidOperationException` naming the operation and the type. An operation bound to a nested-only type: OData serves it through paths only; GraphQL leaves it out with a startup warning. A function returning a hidden type stops startup; one returning a nested-only type is allowed. |

- Hooks are unaffected: filters on a nested-only type still apply wherever it is reached.
- 0 warnings, StyleCop, XML docs, no reflection on a request path (lambdas are parsed once at model build), a clean trimmed and AOT publish, commit style with the trailer.

## Review Focus

1. **Hiding a type that a filter scope names as a hop** (`IScoped` with `Via(o => o.Lines)` where `Lines` is hidden). Startup must fail with a message naming the scope, never silently drop the scope. Pinned in task 2.
2. **Nested-only with `$filter` across the navigation** (`/Orders?$filter=Lines/any(l: l.Qty gt 1)`). This must still work, filtered by `OrderLine`'s hooks. Pinned in task 3.
3. **A nested-only type that is also the target of an operation's `IQueryable` result** (a composable function). OData's `CheapLines()` must still be served, since a function is a separate entry point. Pinned in task 3.
4. **GraphQL `where` across a hidden navigation.** It must be refused as an unknown field, not silently ignored. Pinned in task 4.
5. **In-process `Where(o => o.InternalNotes != null)` on a hidden navigation.** The rewriter must refuse it ("not registered"), never let it through. Pinned in task 2.

## File Structure

| File | Change |
|---|---|
| `src/LittleMonkeyGene.Core/Exposure/IConfigureApi.cs`, `ApiConfiguration{TContext}.cs` | Create: the public surface |
| `src/LittleMonkeyGene.Core/Model/ApiModelBuilder.cs`, `EntityBinding.cs`, `ApiModel.cs` | Apply the configuration; the `NestedOnly` flag; `ApiModel.IsNestedOnly(Type)` |
| `src/LittleMonkeyGene.Core/Exposure/ExposedModelBuilder.cs`, `ExposureRules.cs` | Configured omissions without a warning; a nested-only marker on `ExposedEntity` |
| `src/LittleMonkeyGene.Core/InProcess/QuerySource.cs`, `ApiCaller.cs`, `Operations/Running/UnitCaller.cs` | Not found for nested-only roots and writes |
| `src/LittleMonkeyGene.Generators/ModelReader.cs`, `Models/ContextModel.cs`, `Emitter.cs`, `Analyzers/ConfigureApiAnalyzer.cs`, `DiagnosticDescriptors.cs` | Detection, emission, LMG032, LMG033 |
| `src/LittleMonkeyGene.OData/Edm/EdmModelFactory.cs`, `OperationEdm.cs`, `Http/ODataRequestHandler.cs`, `Http/PathWalker.cs` | Nested-only sets in OData |
| `src/LittleMonkeyGene.GraphQL/Schema/GraphQLTypeFactory.cs`, `MutationTypeFactory.cs`, `GraphQLSchemaBuilder.Operations.cs` | Nested-only types in GraphQL |
| `samples/LittleMonkeyGene.Samples.Shop/Shop.cs` | The sample uses each declaration |
| `tests/**/ConfigureApi*Tests.cs` | Tests per task |

---

### Task 1: The surface and the generator

**Interfaces:**
- `public interface IConfigureApi<TContext> where TContext : DbContext { static abstract void ConfigureApi(ApiConfiguration<TContext> api); }`
- `public sealed class ApiConfiguration<TContext>`, with these methods, each returning `this`:
  - `Hide<TEntity>(Expression<Func<TContext, DbSet<TEntity>>> set)`
  - `NestedOnly<TEntity>(Expression<Func<TContext, DbSet<TEntity>>> set)`
  - `Hide<TEntity>(Expression<Func<TEntity, object?>> navigation)`

  The lambdas are parsed once into set names and (type, navigation name) pairs. Anything other than a direct property access throws `ArgumentException("ConfigureApi: '{lambda}' is not a property of the context or entity.")`.
- `ApiModelBuilder.Configure(Action<ApiConfigurationRecord> apply)`, where `ApiConfigurationRecord` is the internal parsed form. It is public as `[EditorBrowsable(Never)]` for generated code; the builder decides the shape.
- The generator:
  - `ContextModel` gains `bool ConfiguresApi`, true when the context implements `LittleMonkeyGene.IConfigureApi<itself>`.
  - `BuildModel()` emits `builder.Configure(static record => global::{Ctx}.ConfigureApi(new ApiConfiguration<{Ctx}>(record)));` before `Build()`.

- [ ] **Step 1: Write the failing tests:**
  - Generator: `ConfigureApi_is_called_from_BuildModel`; `No_call_without_the_interface`.
  - Core: `Lambdas_are_parsed_into_names`; `Non_property_lambda_throws`.
- [ ] **Step 2: Run.** Expected: fail.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run.** Expected: pass.
- [ ] **Step 5: Commit:** `core: IConfigureApi and ApiConfiguration, called from the generated model`.

### Task 2: Core applies the configuration

**Interfaces:**
- **Hidden types and navigations.** `ApiModelBuilder.Build`:
  - drops the hidden types' bindings and every navigation binding whose parent or child is hidden;
  - drops the hidden navigations;
  - keeps nested-only types with `EntityBinding.NestedOnly = true`.

  `ApiModel` records the configured omissions in `ConfiguredOmissions` (internal), so the adapters can tell configured from unservable.
- **Nested-only types in-process.** `ApiModel.IsNestedOnly(Type)`. `QuerySource.Root.Analyse` and the write entry points (`ApiCaller.WriteAsync`, `UnitCaller`) answer the not-found problem for nested-only types. `Hop` into them works.
- **Startup errors:**
  - an operation bound to a hidden type, or returning one (`Build` throws);
  - a filter scope (`FilterScopes`) naming a hidden navigation (`ApiModelValidator` error, Review Focus 1).

- [ ] **Step 1: Write the failing tests** (Shop fixture plus a test context implementing `IConfigureApi`):
  - `Hidden_type_is_not_found_in_process`
  - `Hidden_navigation_hop_is_refused`
  - `Hidden_navigation_in_a_lambda_is_refused` (Review Focus 5)
  - `Nested_only_root_and_writes_are_not_found_but_hops_work`
  - `Operation_bound_to_hidden_type_stops_build`
  - `Scope_through_hidden_navigation_stops_validation`
- [ ] **Step 2: Run, implement, run.** Expected: fail, then pass.
- [ ] **Step 3: Commit:** `core: hidden and nested-only types and hidden navigations`.

### Task 3: OData

- **Exposure.** `ExposedModelBuilder` leaves configured omissions out without a warning. `ExposedEntity` gains `NestedOnly`.
- **`EdmModelFactory`:** a nested-only entity set gets `IncludeInServiceDocument = false`.
- **`ODataRequestHandler`:** a path whose first segment is a nested-only set answers `404` with the unknown-segment message (`ODataUnrecognizedPathException` text). This covers the set, a key, `$count`, an operation bound to it at the root, and writes.
- **`OperationEdm`:** a bound operation on a nested-only type keeps its EDM binding; a path that starts at the set is refused as above.
- **OpenAPI** (if that plan has run): its post-processing removes paths that start at a nested-only set. Otherwise the OpenAPI plan picks this up (see its task 3).

- [ ] **Step 1: Write the failing tests** (`ODataTestHost` with a configured model):
  - `Hidden_set_is_absent_from_metadata_and_404`
  - `Nested_only_set_is_not_in_the_service_document`
  - `Nested_only_top_level_is_404_for_get_count_and_writes`
  - `Nested_only_is_readable_through_navigation_and_expand`
  - `Filter_across_nested_only_navigation_works` (Review Focus 2)
  - `Composable_function_returning_nested_only_type_is_served` (Review Focus 3)
  - `No_warning_for_configured_omissions`
- [ ] **Step 2: Run, implement, run.**
- [ ] **Step 3: Commit:** `odata: honour hidden and nested-only sets and hidden navigations`.

### Task 4: GraphQL

- **Exposure:** configured omissions are left out without a warning.
- **`GraphQLTypeFactory`:** no root list or lookup field for nested-only entities.
- **`MutationTypeFactory`:** no mutations for them.
- **`GraphQLSchemaBuilder.Operations`:** operations bound to a nested-only type are left out with the startup warning `"Operation {Name} is bound to {Type}, which is reachable only through navigations; it is left out."`.

- [ ] **Step 1: Write the failing tests:**
  - `Hidden_type_is_not_in_the_schema`
  - `Nested_only_has_no_root_fields_or_mutations`
  - `Nested_only_is_selectable_through_navigation`
  - `Where_across_hidden_navigation_is_refused` (Review Focus 4)
  - `Operation_bound_to_nested_only_is_left_out_with_a_warning`
- [ ] **Step 2: Run, implement, run.**
- [ ] **Step 3: Commit:** `graphql: honour hidden and nested-only types and hidden navigations`.

### Task 5: Analyzers LMG032 and LMG033

- **LMG032**, Error, `ConfigureApiLambdaNotProperty`: `"'{0}' is not a property of the context or entity; ConfigureApi accepts only plain property access"`. Reported on the lambda inside a `ConfigureApi` body.
- **LMG033**, Warning, `NavigationToTypeWithoutSet`: `"Navigation '{0}.{1}' leads to '{2}', which has no DbSet; add the DbSet or hide the navigation in ConfigureApi"`. It is computed from the context's sets, the entity navigations, and the `Hide` calls the analyzer can read in `ConfigureApi`. Owned types (`OwnsOne` in `OnModelCreating`) are a known false alarm; the description says so.

- [ ] **Step 1: Write the failing tests**, one per ID plus a negative case each (including "hidden in ConfigureApi → no LMG033").
- [ ] **Step 2: Run, implement, run.** Add both rows to `AnalyzerReleases.Unshipped.md`.
- [ ] **Step 3: Commit:** `generators: LMG032 and LMG033 for ConfigureApi`.

### Task 6: Sample, parity, docs

- [ ] **Step 1: Sample.** The sample's `ShopContext` implements `IConfigureApi`:
  - hides a new `AuditEntries` set, which an existing `AfterUpdateCommitted` hook writes to, showing a real use;
  - makes `StockLevels` nested-only through `Product.StockLevels`. Adjust `RestockAll` and the tests that address `/StockLevels` directly, and record each such change in the commit message;
  - hides one navigation.
- [ ] **Step 2: Parity.** Add a parity test: the nested-only and hidden behaviour agrees across OData, GraphQL and in-process.
- [ ] **Step 3: Docs.** README section "Shaping the API"; CHANGELOG entry with a heads-up that the sample's `/StockLevels` moved to a navigation.
- [ ] **Step 4: Run** `dotnet test`, `build/test-providers.sh all` and `build/check-publish-warnings.sh`. Update the CI minimum and the totals.
- [ ] **Step 5: Vault.** Set the *Hook Pipeline Design* status row for `IConfigureApi` to built (outside the repository).
- [ ] **Step 6: Commit:** `samples: ConfigureApi in the Shop sample; parity and docs`.
