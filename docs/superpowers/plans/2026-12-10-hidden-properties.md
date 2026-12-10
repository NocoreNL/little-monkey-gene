# Hidden Properties Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** `api.Hide<Product>(p => p.CostPrice)` hides a scalar property on every surface: OData, GraphQL, OpenAPI, the in-process API and operations. Hooks and `ctx.Db` keep full access.

**Architecture:**
- **One omission set.** `ConfiguredOmissions` gains hidden properties. `ExposedModelBuilder` drops them, so the adapters' schemas lose them with no per-adapter list.
- **Caller lambdas.** The in-process guard refuses caller lambdas that touch a hidden property, with the "not part of the API" answer.
- **Instances.** For types with hidden properties, writes work on a copy, and every result handed to a caller is a copy with hidden properties reset.

**Tech Stack:** .NET 11, EF Core 11, Microsoft.OData 9, Hot Chocolate 16, xUnit v3, AwesomeAssertions.

**Spec:** `docs/superpowers/specs/2026-12-10-hidden-properties-design.md`

## Global Constraints

- **Branch:** `docs/v1-plans` (PR #23). Do not push.
- **Configuration:** properties are hidden with the existing `ApiConfiguration<TContext>.Hide<TEntity>(Expression<Func<TEntity, object?>>)`. There is no new overload, and LMG032 stays as it is.
- **Refusals:** a hidden property is refused exactly as an unknown property is, on every surface. The message must not reveal that it exists.
- **Startup errors:** hiding a key, a foreign-key property, a concurrency token, or a property of an owned type reached through the owner.
- **Startup warning:** a required hidden property that has no database default and no value generation, on an entity type without an insert step. The insert stores the default, or fails for a non-nullable reference type, unless a step sets it.
- **Copies:** for types with hidden properties, the pipeline never tracks or returns the caller's object. Results are copies with hidden properties at the CLR default. Types without hidden properties keep today's behaviour.
- **Unchanged:** hooks, and filter or scope predicates, may use hidden properties. ETags come from tokens only.
- **Quality:**
  - 0 warnings, StyleCop and XML docs.
  - No reflection on a request path; trimmed and AOT publishes stay clean.
  - AwesomeAssertions only.
  - Commit messages are `area: lower-case summary` and end with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.

## Review Focus

1. **A hidden value leaks through an unlisted path.** For example a `$count` with `$filter`, a nested `$expand` option, a GraphQL `where` through a navigation, an operation result inside a record, a query source's rows, or an error message. Pinned by parity and no-leak tests in tasks 2 to 5.
2. **The caller's instance is changed or tracked.** A test holds the caller's object before and after an insert, an update and a replace, and checks that it is unchanged and untracked (task 2).
3. **After-commit hooks see the default instead of the real value.** A committed step records the hidden value it sees (task 2).
4. **A base-type declaration.** A property hidden on a base class is hidden on every derived registration (task 1).
5. **PUT resets a hidden value.** It must keep the database value (task 4).

---

### Task 1: Configuration and the exposed model

**Files:**
- `src/LittleMonkeyGene.Core/Configuration/ApiConfiguration{TContext}.cs`
- `ConfiguredOmissions.cs`
- `ConfiguredNavigation.cs` (or a new `ConfiguredProperty.cs`)
- `src/LittleMonkeyGene.Core/Exposure/ExposedModelBuilder.cs`
- `ApiModelBuilder` / `ApiModelValidator` (startup checks)
- Tests in `tests/LittleMonkeyGene.Core.Tests/ConfiguredApiTests.cs` (or similar), plus generator tests if LMG032 coverage needs a property case

**Interfaces:**
- Produces `ConfiguredOmissions.HidesProperty(Type declaringOrDerived, string name) : bool`, which walks base types as `OmitsNavigation` does.
- Produces `ExposedEntity.Properties`, without hidden properties.
- Produces `ApiModel.IsHiddenProperty(Type entity, string name)`, for the in-process guard (task 2).

- [ ] **Step 1: Write the failing tests.** Each of these tests a startup error naming the property:
  - `Hide_accepts_a_scalar_property`
  - `Hidden_property_is_not_exposed`
  - `Hidden_on_base_is_hidden_on_derived`
  - `Hiding_a_key_is_an_error`
  - `Hiding_a_foreign_key_property_is_an_error`
  - `Hiding_a_concurrency_token_is_an_error`
  - `Hiding_an_owned_member_is_an_error`
  - `Required_hidden_property_without_insert_step_warns`, with the log event and level stated
  - `Nullable_hidden_property_does_not_warn`
- [ ] **Step 2: Run, implement, run.**
- [ ] **Step 3: Commit.** `core: IConfigureApi hides scalar properties`

### Task 2: The in-process API

**Files:**
- `src/LittleMonkeyGene.Core/InProcess/ApiCaller.cs`, `ApiQuery.cs`, `QuerySource.cs`
- The guard/rewriter that refuses hidden navigations in caller lambdas
- `Model/EntityBinding{T}.cs` (insert, update and replace paths)
- The result materialisation
- Tests in `tests/LittleMonkeyGene.Core.Tests/HiddenPropertyTests.cs`

**Interfaces:**
- Consumes `ApiModel.IsHiddenProperty` from task 1.
- Produces an internal `HiddenProperties<T>` helper with `Copy(T source) : T` and `Reset(T item)`. It is generated per entity table or built without reflection. Task 3 reuses it.

- [ ] **Step 1: Write the failing tests.**
  - `Query_returns_default_for_hidden_property`
  - `Query_does_not_select_the_hidden_column`, using a SQL spy (an EF interceptor or a logger; follow the existing SQL-assertion tests)
  - `Where_on_hidden_property_is_refused_as_not_part_of_the_api`, and the same for `OrderBy` and `Select`
  - `Insert_resets_caller_value_and_a_step_can_set_it`
  - `Insert_does_not_change_or_track_the_callers_object`
  - `Update_change_to_hidden_property_is_invalid`
  - `Replace_keeps_the_database_value`
  - `Write_results_carry_the_default`
  - `Committed_hook_sees_the_real_value`
  - `Filter_on_hidden_property_applies`
  - `Query_source_rows_do_not_reveal_the_hidden_value`
  - `Types_without_hidden_properties_keep_the_same_instance`, which pins today's behaviour
- [ ] **Step 2: Run, implement, run.** Use the projection for reads where it can build the type. Otherwise materialise and reset, and the SQL spy decides which.
- [ ] **Step 3: Commit.** `core: the in-process API hides hidden properties`

### Task 3: Operations

**Files:**
- `src/LittleMonkeyGene.Core/Operations/` (result return to callers, `Binding/EntityCarriage.cs`, and argument intake for entity parameters)
- Tests in `tests/LittleMonkeyGene.Core.Tests/Operations/HiddenPropertyOperationTests.cs`

**Interfaces:**
- Consumes `HiddenProperties<T>` from task 2.

- [ ] **Step 1: Write the failing tests.**
  - `Entity_result_from_ctx_Db_is_returned_with_default`
  - `List_result_is_returned_with_defaults`
  - `Entity_inside_result_record_is_returned_with_default`
  - `Composable_result_rows_carry_the_default`
  - `Entity_parameter_is_reset_on_a_copy`
  - `Operation_body_sees_real_value_through_ctx_Db`
  - `ctx_Api_and_ctx_Query_hide_the_property`
- [ ] **Step 2: Run, implement, run.**
- [ ] **Step 3: Commit.** `core: operations hide hidden properties from callers`

### Task 4: OData and OpenAPI

**Files:**
- `src/LittleMonkeyGene.OData/` (EDM build, query translators, insert/update/replace handlers, OpenAPI post-processing if needed)
- Tests in `tests/LittleMonkeyGene.OData.Tests/Http/HiddenPropertyTests.cs`

- [ ] **Step 1: Write the failing tests.** Every refusal answers exactly like the same request with an unknown property name. The test compares the two responses.
  - `Metadata_and_openapi_do_not_name_the_property`
  - `Responses_do_not_contain_the_property`, for a list, a by-key read, `$expand` and nested options
  - `Select_filter_orderby_on_it_answer_as_unknown`, including nested `$expand` options and `$count` with `$filter`
  - `Post_and_patch_naming_it_answer_as_unknown`
  - `Put_keeps_the_database_value`
  - `Expand_does_not_select_the_column`, using the SQL spy
- [ ] **Step 2: Run, implement, run.**
- [ ] **Step 3: Commit.** `odata: hidden properties are absent from metadata, OpenAPI, queries and writes`

### Task 5: GraphQL

**Files:**
- `src/LittleMonkeyGene.GraphQL/` (type factories, filter/sort inputs, mutation inputs, projection)
- Tests in `tests/LittleMonkeyGene.GraphQL.Tests/Http/HiddenPropertyTests.cs`

- [ ] **Step 1: Write the failing tests.** Each refusal is compared with the same request using an unknown field.
  - `Sdl_has_no_field_or_input_for_it`
  - `Selecting_it_is_refused_as_unknown`
  - `Where_and_order_on_it_are_refused_as_unknown`, including through a navigation
  - `Mutation_input_naming_it_is_refused`
  - `Nested_selection_does_not_select_the_column`, using the SQL spy
- [ ] **Step 2: Run, implement, run.**
- [ ] **Step 3: Commit.** `graphql: hidden properties are absent from the schema and refused in queries and mutations`

### Task 6: Sample, guide, docs, verification

**Files:**
- `samples/LittleMonkeyGene.Samples.Shop/Shop.cs`: `Product.CostPrice` is `decimal?`, hidden in `ConfigureApi`.
- `ShopDatabase.cs` / the seed data
- The compiled model: regenerate it
- `docs/api/guides/shaping-the-api.mdx`: a "Hidden properties" section
- `README.md` if it lists `IConfigureApi` features
- `CHANGELOG.md`
- `.github/workflows/ci.yml` (minimum)
- `docs/real-database-findings.md` (totals)

- [ ] **Step 1: Sample.**
  - Add `CostPrice` to `Product`, seeded for every product.
  - Hide it.
  - Add a sample test that it appears in no OData, GraphQL or in-process response, and that `ctx.Db` reads it.
  - Regenerate the compiled model as the repo does.
  - The `SupplierList` view is unaffected.
- [ ] **Step 2: Guide.**
  - What hiding a property does on each surface.
  - What can't be hidden.
  - The warning.
  - Copies and hooks.
  - Operations.
  - Take every claim from the code.
- [ ] **Step 3: Run.**
  - The full `dotnet test`.
  - `build/test-providers.sh all`.
  - `build/check-publish-warnings.sh`.
  - Rebuild the docs (`rm -rf docs/api/api-reference`; Core/OData/GraphQL `-c Release`; the docsproj `-c Release`) and `build/check-guides.sh docs/api`.
  - Update the CI minimum (total − 10) and the totals sentence.
- [ ] **Step 4: Commit.** `samples: a hidden cost price; docs`
