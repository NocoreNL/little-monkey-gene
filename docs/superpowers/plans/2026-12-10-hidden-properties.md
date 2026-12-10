# Hidden Properties Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** `api.Hide<Product>(p => p.CostPrice)` hides a scalar property on every surface: OData, GraphQL, OpenAPI, the in-process API and operations. Hooks and `ctx.Db` keep full access.

**Architecture:**
- `ConfiguredOmissions` gains hidden members. `ExposedModelBuilder` drops them, so the EDM, OpenAPI and the GraphQL schema lose them without a list per adapter. The parsers already refuse names that aren't in their schema.
- The in-process guard refuses caller lambdas that touch a hidden property.
- Hidden values are **reset in place**, never copied, where an object leaves the pipeline for a caller. This keeps object identity, the `TokenTable` used for ETags and `concurrencyToken`, keys written back on insert, and derived runtime types.
- Reset uses EF metadata getters and setters, dispatched on the runtime type.

**Tech Stack:** .NET 11, EF Core 11, Microsoft.OData 9, Hot Chocolate 16, xUnit v3, AwesomeAssertions.

**Spec:** `docs/superpowers/specs/2026-12-10-hidden-properties-design.md` (revised after the independent plan review)

## Global Constraints

- **Branch:** `docs/v1-plans` (PR #23). Do not push.
- **Configuration:** the existing `ApiConfiguration<TContext>.Hide<TEntity>(Expression<Func<TEntity, object?>>)` accepts scalar properties. Rename its parameter from `navigation` to `member` and update its XML docs. There is no new overload, and LMG032 is unchanged.
- **Startup errors:** hiding any of these is an error:
  - a key;
  - a foreign-key property;
  - a concurrency token;
  - a member of an owned type reached through its owner;
  - a property declared on a base type, hidden through `Hide<Derived>`.

  The validator's "not a navigation" error changes to accept properties.
- **Startup warning:** a hidden property gets a warning when all of these hold:
  - it is required;
  - it has no database default and no value generation;
  - its entity type has no insert step (`IBeforeInsert` or `IAroundInsert`, direct or `Base*`).

  The warning says the insert stores the default, or fails for a non-nullable reference type, unless a step sets it.
- **Reset in place, never copy.** An object is reset where it leaves the pipeline for a caller:
  - after the last committed hook for insert, update and replace;
  - on every in-process read, including `Query<T>()`, `WithConcurrencyTokens`, query-source rows, operation results re-read in `EntityReread`, and composable results.

  Insert also resets the caller's value before the steps run. `ReplaceAsync` leaves hidden properties out of its copy, so it keeps the database value.
- **Identity:** for types with hidden properties, the caller's insert object is still the tracked object. It ends with the key filled in and the hidden properties at their default.
- **Hooks:** hooks, filters and scope predicates may use hidden properties. Only caller lambdas are refused.
- **Tests** that compare a hidden name with an unknown one must:
  - have a positive control: the request succeeds without the name;
  - assert the expected error code for the unknown name;
  - use an unknown name of the same length, so that GraphQL `locations` columns match.

  No-leak tests seed a distinctive value and search raw bodies for both the name and the value. SQL-spy tests reuse the existing `LogTo(..., CommandExecuted)` spies (`Core.Tests/Shop/ShopDb.cs`, `ProjectionTests.cs`, `GraphQL.Tests/Models/Shop.cs`). Each SQL-spy test must:
  - assert that a SELECT on the table was captured;
  - check, as a control, that a `ctx.Db` read does contain the column.
- **Quality:** 0 warnings, StyleCop, XML docs, no reflection on a request path, clean trimmed and AOT publishes, AwesomeAssertions only.
- **Commits:** `area: lower-case summary`, ending with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.

## Review Focus

1. **A hidden value or its existence leaks** through a response, a write response, an error message, an ETag or an ordering. Pinned by no-leak and parity tests in tasks 2, 3, 4, 5 and 7.
2. **ETags or `concurrencyToken` disappear** on a type with hidden properties. Pinned in tasks 4, 5 and 7.
3. **After-commit hooks see the default instead of the real value.** Pinned in task 7.
4. **Derived types are sliced, or the reset misses a derived type's own hidden property.** Pinned in tasks 6 and 7.
5. **`InsertAsync` no longer writes the key back to the caller's object.** Pinned in task 7.

---

### Task 1: Configuration, exposed model, startup checks

**Files:**
- `src/LittleMonkeyGene.Core/Configuration/`: `ApiConfiguration{TContext}.cs`, `ConfiguredOmissions.cs` (`HiddenNavigations` becomes a member list) and `ConfiguredNavigation.cs` (or a renamed member record).
- `src/LittleMonkeyGene.Core/Exposure/ExposedModelBuilder.cs`.
- `ApiModelBuilder.ApplyConfiguration` and `ApiModelValidator`.
- Tests in `tests/LittleMonkeyGene.Core.Tests/ConfiguredApiTests.cs`.

**Produces:**
- `ConfiguredOmissions.HidesProperty(Type, string) : bool` (walks base types).
- `ApiModel.IsHiddenProperty(Type, string)`.
- `ExposedEntity.Properties` without hidden properties.

- [ ] **Step 1: Failing tests.**
  - `Hide_accepts_a_scalar_property`
  - `Hidden_property_is_not_exposed`
  - `Hidden_on_base_is_hidden_on_derived`
  - `Hiding_a_base_declared_property_through_a_derived_type_is_an_error`
  - `Hiding_a_key_is_an_error`
  - `Hiding_a_foreign_key_property_is_an_error`
  - `Hiding_a_concurrency_token_is_an_error`
  - `Hiding_an_owned_member_is_an_error`
  - `Required_hidden_property_without_insert_step_warns`, with its event and level
  - `Required_hidden_property_with_an_insert_step_does_not_warn`, including the `Base*` and around variants
  - `Required_hidden_property_with_a_database_default_does_not_warn`
  - `Nullable_hidden_property_does_not_warn`
- [ ] **Step 2: Run, implement, run.**
- [ ] **Step 3: Commit:** `core: IConfigureApi hides scalar properties`.

### Task 2: OData and OpenAPI (depends on task 1 only)

**Files:** `src/LittleMonkeyGene.OData/` as needed (most of it follows from the exposed model). Tests in `tests/LittleMonkeyGene.OData.Tests/Http/HiddenPropertyTests.cs`.

- [ ] **Step 1: Failing tests.** Follow the comparison rules in the Global Constraints.
  - `Metadata_and_openapi_do_not_name_the_property`
  - `Responses_do_not_contain_the_property`: list, by key, `$expand` and nested options.
  - `Write_responses_do_not_contain_the_property`: POST, PATCH and PUT with `Prefer: return=representation`.
  - `Select_filter_orderby_on_it_answer_as_unknown`: include a nested `$expand` option, `$count` with `$filter`, and `any`/`all`.
  - `Post_and_patch_naming_it_answer_as_unknown`
  - `Put_keeps_the_database_value`, checked through `ctx.Db` or the database.
  - `Expand_does_not_select_the_column`: SQL spy, with a control.
  - `Etag_is_still_written_for_a_type_with_hidden_properties`
- [ ] **Step 2: Run, implement, run.**
- [ ] **Step 3: Commit:** `odata: hidden properties are absent from metadata, OpenAPI, queries and writes`.

### Task 3: GraphQL (depends on task 1 only)

**Files:** `src/LittleMonkeyGene.GraphQL/` as needed. Tests in `tests/LittleMonkeyGene.GraphQL.Tests/Http/HiddenPropertyTests.cs`.

- [ ] **Step 1: Failing tests.** Follow the comparison rules in the Global Constraints.
  - `Sdl_has_no_field_or_input_for_it`
  - `Selecting_it_is_refused_as_unknown`
  - `Where_and_order_on_it_are_refused_as_unknown`, including through a navigation.
  - `Mutation_input_naming_it_is_refused`
  - `Mutation_payload_does_not_contain_it`
  - `Nested_selection_does_not_select_the_column`: SQL spy, with a control.
  - `Concurrency_token_field_still_works_for_a_type_with_hidden_properties`
- [ ] **Step 2: Run, implement, run.**
- [ ] **Step 3: Commit:** `graphql: hidden properties are absent from the schema and refused in queries and mutations`.

### Task 4: In-process guard

**Files:** the guard/rewriter that refuses hidden navigations in caller lambdas, `ApiQuery.cs`, and `QueryStep.cs`. Tests in `tests/LittleMonkeyGene.Core.Tests/HiddenPropertyGuardTests.cs`.

**Consumes:** `ApiModel.IsHiddenProperty`.

**Produces:** one refusal text for a member that is not part of the API, used for both a hidden property and a `[NotMapped]` property. Define it as: `"{Type}.{Member} is not part of the API."` It replaces the current member texts where they apply to properties.

- [ ] **Step 1: Failing tests.**
  - `Where_on_hidden_property_is_refused`
  - `OrderBy_on_hidden_property_is_refused`
  - `Select_or_SelectMany_through_hidden_is_refused`
  - `Hidden_and_NotMapped_refusals_read_the_same`
  - `Update_change_to_hidden_property_is_Invalid` (`Changes<T>`)
  - `Filter_predicate_on_hidden_property_still_applies`
- [ ] **Step 2: Run, implement, run.**
- [ ] **Step 3: Commit:** `core: caller lambdas cannot touch hidden properties`.

### Task 5: The reset helper and in-process reads

**Files:**
- New `src/LittleMonkeyGene.Core/Exposure/HiddenValues.cs` (internal): `Reset(object entity, IEntityType)`, using EF property setters and dispatching on the runtime type.
- `Model/EntityBinding{T}.cs` (`Query`).
- `InProcess/VersionedQuery{T}.cs` (`EntityRow<T>.Select`).
- `InProcess/QuerySource.cs` and `Operations/.../EntityReread{T}.cs`.
- Tests in `tests/LittleMonkeyGene.Core.Tests/HiddenPropertyReadTests.cs`.

**Produces:** `HiddenValues.Reset`, used again by task 6.

- [ ] **Step 1: Failing tests.**
  - `Query_returns_default_for_hidden_property`
  - `WithConcurrencyTokens_returns_default_and_keeps_tokens`
  - `Query_source_rows_carry_the_default`
  - `Derived_row_keeps_its_runtime_type_and_is_reset`
  - `Types_without_hidden_properties_are_untouched`
- [ ] **Step 2: Run, implement, run.** Reset in place. In-process reads may fetch the column.
- [ ] **Step 3: Commit:** `core: in-process reads reset hidden properties`.

### Task 6: Operations

**Files:** `src/LittleMonkeyGene.Core/Operations/` (`EntityReread`, the composable read path). Tests in `tests/LittleMonkeyGene.Core.Tests/Operations/HiddenPropertyOperationTests.cs`.

**Consumes:** `HiddenValues.Reset`.

- [ ] **Step 1: Failing tests.**
  - `Entity_result_from_ctx_Db_is_returned_with_default`
  - `List_result_is_returned_with_defaults`
  - `Composable_result_rows_carry_the_default`
  - `Operation_body_sees_real_value_through_ctx_Db`
  - `ctx_Api_and_ctx_Query_hide_the_property`
  - `Entity_inside_a_result_record_is_still_refused_at_model_build`, which pins the existing refusal.
- [ ] **Step 2: Run, implement, run.**
- [ ] **Step 3: Commit:** `core: operations hide hidden properties from callers`.

### Task 7: In-process writes

**Files:** `Model/EntityBinding{T}.cs` (insert, update and replace), `Pipeline/WriteRunner.cs` (reset after the last committed hook), and `ReplaceOperation` (skip hidden properties in its copy). Tests in `tests/LittleMonkeyGene.Core.Tests/HiddenPropertyWriteTests.cs`.

**Consumes:** `HiddenValues.Reset`.

- [ ] **Step 1: Failing tests.**
  - `Insert_resets_caller_value_and_a_step_can_set_it`
  - `Insert_writes_the_key_back_and_resets_hidden_on_the_callers_object`
  - `Committed_hook_sees_the_real_value`
  - `Replace_keeps_the_database_value`
  - `Write_results_carry_the_default`
  - `Versioned_result_keeps_its_token`
  - `Derived_type_own_hidden_property_is_reset`
- [ ] **Step 2: Run, implement, run.**
- [ ] **Step 3: Commit:** `core: in-process writes hide hidden properties`.

### Task 8: Sample, guide, docs and verification

- [ ] **Step 1: Sample.**
  - Add `Product.CostPrice` (`decimal?`), seeded with distinctive values, and hide it in `ConfigureApi`.
  - Regenerate the compiled model with `dotnet ef dbcontext optimize --nativeaot`, as the comment in `Program.cs` describes.
  - Add a sample test: `CostPrice` appears in no OData, GraphQL or in-process response, and `ctx.Db` reads it.
- [ ] **Step 2: Guide.** Add a "Hidden properties" section to `docs/api/guides/shaping-the-api.mdx`. Cover:
  - what hiding does on each surface;
  - what cannot be hidden;
  - the warning;
  - reset in place, and what the caller's object holds after a write;
  - hooks and `ctx.Db`;
  - operations;
  - the validation note for in-process-only hosts;
  - that a rowversion changes when a step changes a hidden value.

  Also update the `Hide` remarks in the in-process guide if it mentions them.
- [ ] **Step 3: CHANGELOG** under 0.1.0, and the README if it lists `IConfigureApi` features.
- [ ] **Step 4: Run:**
  - the full `dotnet test`;
  - `build/test-providers.sh all`;
  - `build/check-publish-warnings.sh`;
  - a docs rebuild (`rm -rf docs/api/api-reference`; Core, OData and GraphQL with `-c Release`; the docsproj with `-c Release`) and `build/check-guides.sh docs/api`.

  Then update the CI minimum (total − 10) and the totals sentence.
- [ ] **Step 5: Commit:** `samples: a hidden cost price; docs`.
