# One Context Model Implementation Plan (issue #36)

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The generator reads each context once, into one model. In the generated code, the hook model takes its set names and navigations from the same descriptor entries as the entity table, so the two cannot disagree.

**Architecture:**
- **Core.** `ApiModelBuilder` gains two members, both public and `[EditorBrowsable(Never)]`, like `Configure`.
  - `Sets(IReadOnlyList<EntitySetEntry>)` registers one `EntityBinding<T>` per entry, named by the entry, plus one `NavigationBinding<TParent,TChild>` per navigation entry. It closes the types through the existing entry visitors, without reflection.
  - An `Entity<T>(Action<EntityBuilder<T>>)` overload adds hooks to the entity that `Sets` registered.

  The hand-written API (`Entity<T>(setName, configure)`, `Collection`, `Reference`) stays as it is, for hand-built models.
- **Generator.**
  - One `ContextModel`, read once by one reader. The `Tables/` folder and the second `EntityModel` go.
  - The adapter outputs take a four-field `AdapterContextModel`, so an entity edit no longer re-emits them.
  - The generated `{Context}Api` class writes its entries once, in a private static `Sets()` method. Both `new EntityTable<TContext>(Sets)` and `builder.Sets(Sets())` use it.

**Tech Stack:** .NET 11, C#, Roslyn incremental generators, EF Core, xUnit on Microsoft.Testing.Platform, AwesomeAssertions.

**Spec:** GitHub issue #36 (`gh issue view 36 -R NocoreNL/little-monkey-gene`). The issue offers "derive" or, at minimum, "validate"; this plan derives. Line numbers below are approximate (main after #39); the code is the authority.

## Global Constraints

- **Public API.** Nothing existing is removed or changed. The only additions are `ApiModelBuilder.Sets(IReadOnlyList<EntitySetEntry> sets)` and `ApiModelBuilder.Entity<T>(Action<EntityBuilder<T>> configure)`. Both are public, carry `[EditorBrowsable(EditorBrowsableState.Never)]`, and have full XML docs saying they are for generated code.
- **Runtime behaviour of a generated API is unchanged.** That means the same sets, set names, navigations, hooks and hook order, the same ConfigureApi results (hidden sets, hidden navigations, nested-only), the same EDM and GraphQL schema, and the same startup warnings and errors.
- **Hand-built models behave exactly as before.** This includes the deliberate mismatches the adapter tests rely on: a table navigation missing from the model is still dropped with its warning. The test hosts in `tests/LittleMonkeyGene.OData.Tests` and `tests/LittleMonkeyGene.GraphQL.Tests` stay unchanged.
- **Trimming and AOT.** No reflection and no `MakeGenericType`. Close generic types through `IEntitySetEntryVisitor` and `INavigationEntryVisitor`, as `Sets/EntitySets.cs` does. Use `[DynamicallyAccessedMembers(Trimming.EntityMembers)]` wherever the compiler asks.
- **Core folder layering.** `Model` may use `Descriptors`, which is lower. No new upward edge, and no new cause on a known upward edge (`tests/LittleMonkeyGene.Core.Tests/Architecture/CoreFolderDependencyTests.cs`).
- **Generator incrementality.** Every existing caching test (`TrackedOutputSteps` reasons are only Cached or Unchanged) keeps passing. Hint names are unchanged: `{Ns.}{Name}Api.g.cs`, `{Ns.}{ContextName}OData.g.cs`, `{Ns.}{ContextName}GraphQL.g.cs`.
- **Build rules.** Warnings are errors; StyleCop applies. XML docs on every new or changed member. One type per file.
- **Tests and commits.** Tests use AwesomeAssertions. Commits end with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. CI `--minimum-expected-tests` stays at the total minus 10, and the comment above it names the total.

## Review Focus

1. **An inherited navigation.** It is listed on every entity type that has a set, and `ConfigureApi` hides it on its top-most registering type (`ApiGeneratorTests` ~1126-1160). It must still be hidden or refused exactly as before when the navigation bindings come from entries. Task 1 adds a Core test; the existing generator test covers the generated case.
2. **`Entity<T>(configure)` for a type `Sets` did not register, or called before `Sets`.** It must fail clearly at the call, not produce a set without a name. Task 1 adds a test.
3. **The same `Sets()` list read twice.** Once by the lazy `EntityTable`, once by `BuildModel`. The two reads must produce equal but independent entry instances, with no shared mutable state. A test in Task 3 checks that the table and the model agree on set names and navigations.
4. **An entity property edit.** It must leave the OData and GraphQL adapter outputs cached; today they are re-emitted. Task 2 adds a caching test.
5. **A context with an entity that has no hooks.** The generated code must still register its set and navigations, from `Sets()`, with no `Entity<T>(…)` call needed. Task 3 adds a generator test.

---

### Task 1: Core: `ApiModelBuilder.Sets` and `Entity<T>(configure)`

**Files:**
- Modify: `src/LittleMonkeyGene.Core/Model/ApiModelBuilder.cs`
- Create: `src/LittleMonkeyGene.Core/Model/SetRegistrar.cs`. This is the visitor that turns entries into bindings: an internal sealed class implementing `IEntitySetEntryVisitor<…>` with a nested navigation visitor. Follow the `NavigationBuilder<T>` shape in `Sets/EntitySets.cs`.
- Create: `tests/LittleMonkeyGene.Core.Tests/ApiModelSetsTests.cs`

**Interfaces:**
- Consumes: `EntitySetEntry`, `EntitySetEntry<T>`, `CollectionEntry<TParent,TChild>.Template`, `ReferenceEntry<TParent,TChild>.Template`, `IEntitySetEntryVisitor<TResult>`, `INavigationEntryVisitor<TParent,TResult>` (all in `Descriptors/Entries`).
- Produces, on `ApiModelBuilder`:
  - `public ApiModelBuilder Sets(IReadOnlyList<EntitySetEntry> sets)`. For each entry, it registers an `EntityBinding<T>` named by `entry.Name` with no hooks, as `Entity<T>(name, _ => { })` would. For each navigation entry it registers what `Collection`/`Reference` would, with the entry's `Name` and `Template`. Reference templates are `Expression<Func<TParent, TChild?>>`; pass them where `Expression<Func<TParent, TChild>>` is expected, because nullability is only an annotation. Duplicates are refused at `Build`, as they are today.
  - `public ApiModelBuilder Entity<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(Action<EntityBuilder<T>> configure) where T : class`. It runs `configure` against the `EntityBinding<T>` already registered for `T`. If there is none, it throws `InvalidOperationException($"{typeof(T).Name} has no entity set yet; register the sets before the hooks of their entities.")`. It may be called more than once for the same `T`; the hooks add up in call order.

- [ ] **Step 1: Write `ApiModelSetsTests`.** Build entries by hand, as `Sets/EntitySetsTests.cs` does, for an entity pair such as `Category`/`Product` from the Shop fixture: one collection navigation and one reference navigation.
  - `Sets_registers_every_entry_under_its_name`: `model.FindEntity("Categories")` and `FindEntity("Products")` are not null, and `FindEntity(typeof(Product))!.SetName` is `"Products"`.
  - `Sets_registers_every_navigation_with_its_kind_and_target`: `model.CanNavigate(typeof(Category), "Products", typeof(Product), isCollection: true)` and `CanNavigate(typeof(Product), "Category", typeof(Category), isCollection: false)` are true.
  - `A_model_from_entries_matches_the_same_model_registered_by_hand`: build model A with `Sets(entries)` and model B with `Entity(..)` and `Collection`/`Reference`. For each set and navigation, compare `FindEntity(type).SetName`, `CanNavigate` and the navigation's `IsCollection` and `ChildType` (through `FindNavigation`).
  - `Entity_with_configure_adds_hooks_to_the_registered_set`: `Sets(entries)`, then `Entity<Product>(e => e.BeforeInsert<RecordingHook>())`. Assert the binding's insert hooks have one `Before` entry of that type.
  - `Entity_with_configure_before_its_set_throws`: assert the exception type and the exact message.
  - `Entity_with_configure_twice_adds_both`.
  - `A_hidden_inherited_navigation_from_entries_is_hidden_as_before`: use the entity hierarchy that `ConfiguredHierarchyTests` uses, with entries carrying the inherited navigation on both types and a configuration hiding it on the top-most type. Assert the same outcome as that test's hand-registered model.

- [ ] **Step 2: Run the tests and expect a compile failure.**

  Run: `dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*ApiModelSetsTests"`

- [ ] **Step 3: Implement `Sets`, the visitor and the `Entity<T>(configure)` overload.** Look the binding up from the builder's own list of entities.

- [ ] **Step 4: Run the tests.** Expect PASS:
  - `dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*ApiModelSetsTests"`
  - `--filter-class "*ApiModelRegistrationTests"`
  - `--filter-class "*ConfiguredApiTests"`
  - `--filter-class "*ConfiguredHierarchyTests"`
  - `--filter-class "*CoreFolderDependencyTests"`

  Then build with `dotnet build -c Release` and expect 0 warnings.

- [ ] **Step 5: Commit.**

```bash
git add -A src/LittleMonkeyGene.Core tests/LittleMonkeyGene.Core.Tests
git commit -m "core: an API model can take its sets and navigations from descriptor entries"
```

---

### Task 2: Generator: one context model, read once; adapter outputs on a small model

**Files:**
- Modify:
  - `src/LittleMonkeyGene.Generators/ApiGenerator.cs`: `ReadContext` returns one `ContextModel?`. The adapter output selects an `AdapterContextModel`.
  - `src/LittleMonkeyGene.Generators/Models/ContextModel.cs` and `Models/EntityModel.cs`: merge in what the table needs.
  - `src/LittleMonkeyGene.Generators/TableEmitter.cs`, `Emitter.cs` and `AdapterEmitter.cs`
  - `src/LittleMonkeyGene.Generators/ModelReader.cs`: becomes the one reader, or a new `ContextReader.cs` does.
  - Stale docs: `ModelReader.cs:7-16, 89`, `SourceText.cs:6, 48`, `Models/AdapterPresence.cs:4`, `ApiGenerator.cs:182, 204-207`. Also the "Core generator" wording in Core's `EntityTable{TContext}.cs:7`, `OperationTable{TContext}.cs:8` and `GeneratedNames.cs:4`, and in `tests/LittleMonkeyGene.Generators.Tests/GeneratorHarness.cs`.
- Create: `src/LittleMonkeyGene.Generators/Models/AdapterContextModel.cs` and `src/LittleMonkeyGene.Generators/Models/PropertyModel.cs` (moved).
- Delete: `src/LittleMonkeyGene.Generators/Tables/` (all four files).
- Test: `tests/LittleMonkeyGene.Generators.Tests/ODataGeneratorTests.cs` and `GraphQLGeneratorTests.cs`, one caching test each.

**Interfaces:**
- Produces:
  - `sealed record ContextModel(string Namespace, string Name, string Type, bool IsPublic, EquatableArray<EntityModel> Entities, bool ConfiguresApi)`. Same fields as today.
  - `sealed record EntityModel(string SetName, string Type, EquatableArray<string> BaseTypes, EquatableArray<NavigationModel> Navigations, string? NotCreatableBecause, EquatableArray<PropertyModel> Properties)`. Today's fields plus the table's. If the two models compute `Type` and `TypeFullName` with the same expression, one field serves both. If not, keep a separate `TypeFullName` field so the output stays byte-identical, and say so in the report.
  - `sealed record PropertyModel(string Name, string TypeFullName, bool CanWrite)`
  - `sealed record AdapterContextModel(string Namespace, string ContextName, string ContextFullName, bool IsPublic)`
- `ReadContext` calls `GetsGeneratedCode`, `ExposedEntities` and `Navigations` once per context. `NotCreatableBecause` and the properties come from today's `EntityTableReader` logic, moved unchanged.
- The generated text stays byte-identical in this task. Task 3 changes it.

- [ ] **Step 1: Write the caching tests.**
  - In `ODataGeneratorTests`: `An_entity_property_edit_leaves_the_adapter_output_cached`. Run the generator, add a property to an entity in the compilation, and run again (`Rerun` in `GeneratorHarness`). Assert the OData adapter output step's reasons are only Cached or Unchanged, and that the Api output is Modified.
  - In `GraphQLGeneratorTests`: the same.

- [ ] **Step 2: Run them and expect FAIL.** The adapter output is Modified today.

  Run: `dotnet test --project tests/LittleMonkeyGene.Generators.Tests --filter-class "*ODataGeneratorTests"` and `--filter-class "*GraphQLGeneratorTests"`.

- [ ] **Step 3: Merge the models and readers, add `AdapterContextModel`, delete `Tables/`, and fix the stale docs.**

- [ ] **Step 4: Run the whole generator test project and the sample build.** Expected: all pass, including the two new tests.
  - `dotnet test --project tests/LittleMonkeyGene.Generators.Tests`
  - `dotnet build samples/LittleMonkeyGene.Samples.Shop -c Release`: 0 warnings.

  Then diff the regenerated `ShopContextApi.g.cs` under `obj/` against the copy from before the change. It must be identical; say so in the report.

- [ ] **Step 5: Commit.**

```bash
git add -A src/LittleMonkeyGene.Generators src/LittleMonkeyGene.Core tests/LittleMonkeyGene.Generators.Tests
git commit -m "generators: each context is read once into one model, and the adapter outputs depend only on the context's names"
```

---

### Task 3: Generated code writes its entries once; the hook model takes them; finish

**Files:**
- Modify:
  - `src/LittleMonkeyGene.Generators/Emitter.cs`
  - `src/LittleMonkeyGene.Generators/TableEmitter.cs`
  - `tests/LittleMonkeyGene.Generators.Tests/ApiGeneratorTests.cs`: update the assertions on `builder.Entity<T>("Set", …)` and `builder.Collection`/`Reference` (~44-51, 439-440, 470, 483, 1141-1142).
  - `tests/LittleMonkeyGene.Generators.Tests/GeneratorHarness.cs`: `EntityBlock`'s marker (~262-273).
  - `CHANGELOG.md` (Unreleased)
  - `.github/workflows/ci.yml`: the floor and its comment.

**Interfaces:**
- Consumes: `ApiModelBuilder.Sets` and `Entity<T>(configure)` from Task 1, and `ContextModel` from Task 2.
- The generated `{Context}Api` class has:
  - `private static IReadOnlyList<EntitySetEntry> Sets() => [ … ];`. This holds today's `EntitySetEntry` list text, moved unchanged.
  - The registration becomes `TryAddSingleton(services, new EntityTable<Ctx>(Sets))`.
  - In `BuildModel`:
    - `builder.Sets(Sets());` first.
    - Then one `builder.Entity<T>(static entity => …)` per entity that has hooks, with the same hook calls in the same order.
    - Then the caller contexts, operations, unused referenced hooks and `Configure`, as today.
    - No `builder.Entity<T>("Set", …)` and no `builder.Collection`/`builder.Reference` calls remain.

- [ ] **Step 1: Update and add the generator tests.**
  - Rewrite the assertions that read the old text. `Entities_and_navigations_are_emitted` now asserts `builder.Sets(Sets());` and the `CollectionEntry`/`ReferenceEntry` entries in `Sets()`. Hook assertions find the block by the new `builder.Entity<T>(static entity =>` marker.
  - `An_entity_without_hooks_needs_no_entity_call`: a context with one entity and no hooks. The output contains `builder.Sets(Sets());` and no `builder.Entity<`.
  - `The_table_and_the_model_agree`: load the generated assembly, as `Registering_the_API_twice_keeps_one_table` does. Build the services and resolve `ApiModel` and `EntityTable<TContext>`. For every table set, `model.FindEntity(set.ClrType)!.SetName == set.Name`. For every table navigation, `model.CanNavigate(…)` is true.

- [ ] **Step 2: Run them and expect FAIL.**

  Run: `dotnet test --project tests/LittleMonkeyGene.Generators.Tests --filter-class "*ApiGeneratorTests"`

- [ ] **Step 3: Change `Emitter` and `TableEmitter` as described.**

- [ ] **Step 4: Run the whole solution with coverage, as CI does.** Expected: all pass, including EndToEnd and both adapter test projects.

  Run: `dotnet test -c Release --coverage --coverage-output-format cobertura --results-directory /private/tmp/lmg-cov`

  Then build the Shop sample and check that its `ShopContextApi.g.cs` has a single `Sets()` list.

- [ ] **Step 5: Update the CI floor and the CHANGELOG.**
  - Set the floor to the total minus 10, and set the comment's total.
  - Add a CHANGELOG entry under Unreleased: "Generators: each context is read once into one model, and the generated API model takes its set names and navigations from the same descriptor entries as the entity table, so the two cannot disagree; an edit to an entity no longer regenerates the OData and GraphQL registrations ([issue 36](https://github.com/NocoreNL/little-monkey-gene/issues/36))."

- [ ] **Step 6: Commit.**

```bash
git add -A src/LittleMonkeyGene.Generators tests/LittleMonkeyGene.Generators.Tests .github/workflows/ci.yml CHANGELOG.md
git commit -m "generators: the generated API model takes its sets and navigations from the entity table's entries"
```
