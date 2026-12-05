# Architecture Simplification, Plan 3: One Descriptor Table, One Generator Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The Core generator emits one neutral descriptor table per context, and both adapters build their descriptors from it. It also emits the adapters' `Add…` methods, so the two adapter generator projects and their pack targets go. One `CallerValues<TContext>` in Core replaces the two adapter copies.

**Architecture:** Core gains public descriptor entries (`EntitySetEntry<T>`, `PropertyEntry<T, TValue>`, `ReferenceEntry<,>`, `CollectionEntry<,>`) and an `EntityTable<TContext>` that `Add{Context}Api` registers. The adapters close their own, now internal, descriptors from the entries through generic visitors. The gate for this approach ran before the plan was written and passed: trimmed with no warning, and under Native AOT every visitor-closed piece works for value types. See the design note.

**Tech Stack:** .NET 11 (SDK from `global.json`), EF Core 11, Roslyn incremental generators (netstandard2.0), Hot Chocolate 16, Microsoft.OData.Core 9, xUnit v3 on Microsoft.Testing.Platform, AwesomeAssertions.

**Spec:** the vault note *One Descriptor Table Design* (`~/Library/Mobile Documents/iCloud~md~obsidian/Documents/little-monkey-gene-vault/One Descriptor Table Design.md`), including its gate results and its list of breaking changes.

## Global Constraints

- Branch `refactor/one-descriptor-table`, stacked on `refactor/shared-adapter-mechanics` (plan 2), which is not yet merged.
- Warnings are errors, StyleCop applies, and every member of a `src` project has XML documentation. `dotnet build` must end with 0 warnings after every task.
- No reflection on a request path. The visitors are generic interface methods, never `MakeGenericMethod`. The trimmed-publish check fails on any trim warning from `LittleMonkeyGene.*`.
- Core stays free of OData, Hot Chocolate and ASP.NET Core types.
- The generators target netstandard2.0, are incremental, and keep their equatable models (`EquatableArray`). Generated code compiles without warnings in a consumer with `TreatWarningsAsErrors`.
- The breaking changes allowed are exactly the design note's list. Generated `Add{Context}Api`, `Add{Context}OData` and `Add{Context}GraphQL` keep their names, signatures and the "registers the API too" behaviour.
- Tests use xUnit v3 with AwesomeAssertions. Run one class with `dotnet test --project tests/<Project> --filter-class "*<Class>"`.
- Commit messages: a lower-case area, a colon, a sentence. Say "(breaking: …)" where a public type or signature changes.
- `docs/api/` is generated; do not edit it.

## Review Focus

1. **A host that calls `AddOData<TContext>()` or `AddGraphQLApi<TContext>()` directly without `Add{Context}Api`.** It must fail at registration or host start with a message that names `Add{Context}Api`, never with a `NullReferenceException`. Pinned in task 3, step 1, and task 4, step 1.
2. **A project with only the OData package, or only the GraphQL package.** The Core generator must emit only that adapter's `Add` method; otherwise the code does not compile. Pinned in task 3, step 1 (`Emits_no_GraphQL_registration_without_the_GraphQL_assembly`) and task 4's counterpart.
3. **Both adapters in one host share one table.** `EntityTable<TContext>` is registered once (`TryAdd`), and calling `Add{Context}Api` twice changes nothing. Pinned in task 2, step 1.
4. **An entity type without a parameterless constructor.** Its entry has no `create` or `createInstance`. OData refuses inserts into it, and GraphQL leaves it out with the existing warning. The existing adapter tests cover this once the table comes from the generator; task 2 pins the emitted `null`s.
5. **Caller values in a callback that throws.** `MapOData` answers with the existing error, and GraphQL fails the fields with the existing INVALID_ARGUMENT or INTERNAL code, both unchanged by the new callback shape. Kept by the existing tests in `tests/*/Http`.

## File Structure

| File | Change | Responsibility after this plan |
|---|---|---|
| `src/LittleMonkeyGene.Core/Descriptors/Entries/EntitySetEntry.cs`, `EntitySetEntry{T}.cs`, `PropertyEntry{T}.cs`, `PropertyEntry{T,TValue}.cs`, `NavigationEntry{T}.cs`, `ReferenceEntry{TParent,TChild}.cs`, `CollectionEntry{TParent,TChild}.cs`, `EntryVisitors.cs` | Create | The neutral table and its internal visitors |
| `src/LittleMonkeyGene.Core/Descriptors/Entries/EntityTable{TContext}.cs` | Create | The sets of one context, built once, lazily |
| `src/LittleMonkeyGene.Core/InProcess/CallerValues{TContext}.cs` | Create | Caller values an adapter endpoint collects per request |
| `src/LittleMonkeyGene.Generators/Emitter.cs`, `ApiGenerator.cs`, `TableEmitter.cs` (new), `AdapterEmitter.cs` (new) | Modify / Create | One generator: hooks, table, typed overloads, adapter registrations |
| `src/LittleMonkeyGene.OData.Generators/`, `src/LittleMonkeyGene.GraphQL.Generators/` | Delete | — |
| `src/LittleMonkeyGene.OData/Descriptors/*`, `src/LittleMonkeyGene.GraphQL/Descriptors/*` | Modify | `internal`; plus `ODataDescriptorBuilder.cs` and `GraphQLDescriptorBuilder.cs` (the visitors) |
| `src/LittleMonkeyGene.OData/ODataServiceCollectionExtensions.cs`, `ODataEndpointRouteBuilderExtensions.cs`, `Http/ODataCallerValues{TContext}.cs` (delete) | Modify | New signatures |
| `src/LittleMonkeyGene.GraphQL/GraphQLApiServiceCollectionExtensions.cs`, `GraphQLApiEndpointRouteBuilderExtensions.cs`, `GraphQLCallerValues{TContext}.cs` (delete) | Modify | New signatures |
| `src/LittleMonkeyGene.OData/LittleMonkeyGene.OData.csproj`, `src/LittleMonkeyGene.GraphQL/LittleMonkeyGene.GraphQL.csproj`, `LittleMonkeyGene.slnx`, `build/check-package.sh` | Modify | No adapter generator, no `AddGeneratorToPackage` |
| `tests/LittleMonkeyGene.Generators.Tests/ODataGeneratorTests.cs`, `GraphQLGeneratorTests.cs`, `GeneratorHarness.cs` | Modify | Drive the Core generator with the adapter assembly referenced |

---

### Task 1: The neutral table and the caller values in Core

**Files:**
- Create: the `Descriptors/Entries/*` files and `InProcess/CallerValues{TContext}.cs` from the table above
- Test: `tests/LittleMonkeyGene.Core.Tests/EntityTableTests.cs`, `CallerValuesTests.cs`

**Interfaces:**
- Produces (public unless noted):

```csharp
public abstract class EntitySetEntry { public string Name { get; } public abstract Type ClrType { get; } internal abstract TResult Accept<TResult>(IEntitySetEntryVisitor<TResult> visitor); }
public sealed class EntitySetEntry<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T> : EntitySetEntry where T : class
{
    public EntitySetEntry(string name, Expression<Func<T>>? create, Func<T>? createInstance, IReadOnlyList<PropertyEntry<T>> properties, IReadOnlyList<NavigationEntry<T>> navigations);
    public Expression<Func<T>>? Create { get; } public Func<T>? CreateInstance { get; }
    public IReadOnlyList<PropertyEntry<T>> Properties { get; } public IReadOnlyList<NavigationEntry<T>> Navigations { get; }
}
public abstract class PropertyEntry<T> { public string Name { get; } internal abstract TResult Accept<TResult>(IPropertyEntryVisitor<T, TResult> visitor); }
public sealed class PropertyEntry<T, TValue> : PropertyEntry<T>
{ public PropertyEntry(string name, Expression<Func<T, TValue>> template, Func<T, TValue> get, Action<T, TValue>? set); /* + the three as properties */ }
public abstract class NavigationEntry<T> { public string Name { get; } internal abstract TResult Accept<TResult>(INavigationEntryVisitor<T, TResult> visitor); }
public sealed class ReferenceEntry<TParent, [DynamicallyAccessedMembers(Trimming.EntityMembers)] TChild> : NavigationEntry<TParent> where TChild : class
{ public ReferenceEntry(string name, Expression<Func<TParent, TChild?>> template, Func<TParent, TChild?> get); }
public sealed class CollectionEntry<TParent, [DynamicallyAccessedMembers(Trimming.EntityMembers)] TChild> : NavigationEntry<TParent> where TChild : class
{ public CollectionEntry(string name, Expression<Func<TParent, IEnumerable<TChild>>> template, Func<TParent, IEnumerable<TChild>?> get); }

internal interface IEntitySetEntryVisitor<TResult> { TResult Visit<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(EntitySetEntry<T> entry) where T : class; }
internal interface IPropertyEntryVisitor<T, TResult> { TResult Visit<TValue>(PropertyEntry<T, TValue> entry); }
internal interface INavigationEntryVisitor<TParent, TResult>
{
    TResult VisitReference<[DynamicallyAccessedMembers(Trimming.EntityMembers)] TChild>(ReferenceEntry<TParent, TChild> entry) where TChild : class;
    TResult VisitCollection<[DynamicallyAccessedMembers(Trimming.EntityMembers)] TChild>(CollectionEntry<TParent, TChild> entry) where TChild : class;
}

public sealed class EntityTable<TContext> where TContext : DbContext
{ public EntityTable(Func<IReadOnlyList<EntitySetEntry>> sets); internal IReadOnlyList<EntitySetEntry> Sets { get; } /* built once on first read (Lazy, thread-safe) */ }

public sealed class CallerValues<TContext> where TContext : DbContext
{ internal CallerValues(); public CallerValues<TContext> With<TValue>(TValue value) where TValue : notnull; internal IReadOnlyList<(Type Type, object Value)> Values { get; } }
```

`CallerValues<TContext>.With` keeps `ODataCallerValues.With`'s rules and messages verbatim: it refuses a `ClaimsPrincipal` and a second value of the same type. The constructors check for `null`, and `EntitySetEntry<T>` refuses two properties or navigations with the same name with `ArgumentException`, as the adapter constructors do today.

- [ ] **Step 1: Write the tests**

- `EntityTableTests`:
  - `Sets_are_built_once`: the factory counts its calls, and reading `Sets` twice calls it once.
  - `A_visitor_closes_every_entry`: a test visitor records `typeof(TValue)` for the properties of an entry with `int`, `decimal?` and enum properties, and the `TChild` of a reference and a collection.
  - `Duplicate_member_names_are_refused`.
- `CallerValuesTests`:
  - `With_refuses_a_principal`: the message is `The user is always the request's user; it cannot be passed as a value.`
  - `With_refuses_a_second_value_of_one_type`.
  - `Values_keep_their_order`.

- [ ] **Step 2: Run** `dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*EntityTableTests"`. Expected: build FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run all tests.** `dotnet build && dotnet test`: 0 warnings, all pass.
- [ ] **Step 5: Commit** `core: a neutral descriptor table and one caller-values type`

---

### Task 2: The Core generator emits the table and the caller-value overloads

**Files:**
- Create: `src/LittleMonkeyGene.Generators/TableEmitter.cs`
- Modify: `src/LittleMonkeyGene.Generators/ApiGenerator.cs`, `Emitter.cs`
- Test: `tests/LittleMonkeyGene.Generators.Tests/ApiGeneratorTests.cs`

**Interfaces:**
- Consumes: task 1's entry types. The model comes from `Tables/EntityTableReader` (already compiled into this generator), the same one the adapter emitters read. `ODataEmitter.AppendEntity` and `GraphQLEmitter.AppendEntity` show how each part is written: identifiers through `SourceText.Identifier`, literals through `SymbolDisplay.FormatLiteral`, and `NotCreatableBecause`.
- Produces:
  - `Add{Context}Api` also registers `services.TryAddSingleton(new global::LittleMonkeyGene.EntityTable<TContext>(static () => [ ... ]))`. There is one `EntitySetEntry<T>` per set, written as `GraphQLEmitter.AppendEntity` writes a set, with `Entry` types in place of `GraphQL…` types.
  - For each typed value, beside the existing `ApiCaller<TContext>` overload, a `public` (or `internal`, by the same rule as today) `static CallerValues<TContext> Add(this CallerValues<TContext> values, TValue value) => values.With<TValue>(value);`.

- [ ] **Step 1: Write the tests** in `ApiGeneratorTests`

- `Emits_the_entity_table`: for the harness model, the generated `Add{Context}Api` source contains `EntityTable<` and one `new global::LittleMonkeyGene.EntitySetEntry<` per set. Use `GeneratorHarness.EntityBlock` to take one set's block and assert that it contains `PropertyEntry<`, `ReferenceEntry<` or `CollectionEntry<`.
- `An_entity_without_a_parameterless_constructor_gets_no_factories`: such a set's block contains `null, // Not creatable` twice.
- `Emits_caller_value_overloads_on_CallerValues`: a context with a caller context value type `Tenant` gets `Add(this global::LittleMonkeyGene.CallerValues<`.
- `The_generated_code_compiles_without_warnings`: the existing harness compile check, extended to the new code.
- `Registering_the_API_twice_keeps_one_table` (Review Focus 3): run the generated `Add{Context}Api` twice on a `ServiceCollection` and count one `EntityTable<>` descriptor. If no existing test runs generated registration code, build it with the in-memory compile and load of `GeneratorHarness`. If the harness cannot load assemblies, put this test in `tests/LittleMonkeyGene.EndToEnd.Tests` against the sample's real generated code.

- [ ] **Step 2: Run** `dotnet test --project tests/LittleMonkeyGene.Generators.Tests --filter-class "*ApiGeneratorTests"`. Expected: the new tests FAIL.
- [ ] **Step 3: Implement.** The incremental pipeline combines the context models with the table models from `EntityTableReader`. Keep each step's output equatable; the existing `Rerun` tests in the harness check that an unrelated edit leaves the output cached.
- [ ] **Step 4: Run all tests.** 0 warnings, all pass.
- [ ] **Step 5: Commit** `generators: AddXApi registers one neutral descriptor table; caller-value overloads on CallerValues`

---

### Task 3: OData builds from the table; its generator goes

**Files:**
- Create: `src/LittleMonkeyGene.OData/Descriptors/ODataDescriptorBuilder.cs`, `src/LittleMonkeyGene.Generators/AdapterEmitter.cs`
- Modify: every public type under `src/LittleMonkeyGene.OData/Descriptors` becomes `internal`, as do their public constructors and members. Also `ODataServiceCollectionExtensions.cs`, `ODataEndpointRouteBuilderExtensions.cs`, `Http/ODataService.cs`, `Http/ODataRequestHandler.cs`, `src/LittleMonkeyGene.Generators/ApiGenerator.cs`, `LittleMonkeyGene.OData.csproj`, `LittleMonkeyGene.slnx`, `build/check-package.sh`.
- Delete: `src/LittleMonkeyGene.OData.Generators/` and `src/LittleMonkeyGene.OData/Http/ODataCallerValues{TContext}.cs`
- Modify tests: `tests/LittleMonkeyGene.Generators.Tests/ODataGeneratorTests.cs`, `GeneratorHarness.cs`, `LittleMonkeyGene.Generators.Tests.csproj`, and the OData tests' callers of `MapOData` and `AddOData` (`Http/ODataTestHost.cs`, `StartupValidationTests.cs`, `SkeletonTests.cs`)

**Interfaces:**
- Consumes: tasks 1 and 2.
- Produces:
  - `ODataDescriptorBuilder.Build(IReadOnlyList<EntitySetEntry> entries) : IReadOnlyList<ODataEntitySet>`. It goes through the three visitors and calls the existing adapter constructors with the entry's parts: OData's set takes `createInstance`, and its navigations take the template only.
  - `public static IServiceCollection AddOData<TContext>(this IServiceCollection services)`. The service reads `EntityTable<TContext>` from the provider. Its absence throws `InvalidOperationException` when `ODataService<TContext>` is resolved, which happens at host start through `ODataSchemaStartup`: `No descriptor table is registered for {TContext}. Call the generated Add{TContext}Api() (or Add{TContext}OData()) first.` Here `{TContext}` is `typeof(TContext).Name`.
  - `internal static IServiceCollection AddOData<TContext>(this IServiceCollection services, Func<IReadOnlyList<ODataEntitySet>> sets)` stays for the adapter's tests, which build descriptors by hand.
  - `public static … MapOData<TContext>(…, Action<HttpContext, CallerValues<TContext>>? values = null)`.
  - `AdapterEmitter.EmitOData(EntityTableModel context, …)` emits `{Context}OData.Add{Context}OData(this IServiceCollection services)`. Its body calls `Add{Context}Api(services)` and then `ODataServiceCollectionExtensions.AddOData<TContext>(services)`. Its XML doc keeps the current text. The `ApiGenerator` emits it only when `compilation.GetTypeByMetadataName("LittleMonkeyGene.ODataServiceCollectionExtensions")` is not null, read through `CompilationProvider.Select(...)` into a `bool`.

- [ ] **Step 1: Write or retarget the tests**

- `ODataGeneratorTests` now runs the Core generator (`GeneratorHarness.RunOData(withPackage: true, …)`, which adds the OData assembly reference to a Core-generator run). Keep every existing assertion that is about the emitted `Add{Context}OData`. Delete the assertions about the OData descriptor table, which task 2's tests now own.
- Add `Emits_no_OData_registration_without_the_OData_assembly` (Review Focus 2): with `withPackage: false`, the output has no `AddShopOData`-style method (match the harness context's name) and compiles.
- In `tests/LittleMonkeyGene.OData.Tests/Http/StartupValidationTests.cs`, add `AddOData_without_the_API_fails_at_start_naming_AddApi` (Review Focus 1). Build a host with `AddDbContext` and `AddOData<TContext>()` only, start it, and expect `InvalidOperationException` with the message `*Add*Api()*`.

- [ ] **Step 2: Run** the generator and OData tests. Expected: FAIL.
- [ ] **Step 3: Implement.**
  - Remove the `ProjectReference` to the generator and the `AddGeneratorToPackage` target from `LittleMonkeyGene.OData.csproj`.
  - Remove the generator project from `LittleMonkeyGene.slnx`.
  - In `build/check-package.sh`, the OData package must have no `analyzers/` entry. It must still depend on `LittleMonkeyGene.Core` at the exact version; that check already exists.
  - Update the test project's references.
- [ ] **Step 4: Run all tests.** 0 warnings, all pass. Then `dotnet pack -c Release -o /tmp/lmg-pack` followed by `build/check-package.sh` for the OData package. Read the script's header for its arguments.
- [ ] **Step 5: Commit** `odata: descriptors come from Core's table, the Core generator emits AddXOData (breaking: descriptor types internal, AddOData without sets, MapOData takes HttpContext and CallerValues)`

---

### Task 4: GraphQL builds from the table; its generator goes

The same as task 3, for GraphQL:

- `GraphQLDescriptorBuilder` takes both `create` and `createInstance`, and the navigations' `get`.
- `AddGraphQLApi<TContext>(this IServiceCollection services, Action<GraphQLOptions>? configure = null)` returns `IRequestExecutorBuilder` as today.
- An internal `sets` overload stays for tests.
- `MapGraphQLApi<TContext>(…, Action<HttpContext, CallerValues<TContext>>? values = null)`.
- `AdapterEmitter.EmitGraphQL` keeps the current generated XML doc, including its remarks, and the `configure` parameter.
- The marker type is `LittleMonkeyGene.GraphQLApiServiceCollectionExtensions`.
- Delete `src/LittleMonkeyGene.GraphQL.Generators/` and `GraphQLCallerValues{TContext}.cs`. Update `GraphQLRequestState`, which constructs the caller values, and the GraphQL tests that call them (`RegistrationTests`, `ManyToManyTests`, `StartupValidationTests`, `ScalarTests`, `GraphQLTestHost`).
- Tests: retarget `GraphQLGeneratorTests`, and add `Emits_no_GraphQL_registration_without_the_GraphQL_assembly` and `AddGraphQLApi_without_the_API_fails_at_start_naming_AddApi`, as in task 3.
- Commit: `graphql: descriptors come from Core's table, the Core generator emits AddXGraphQL (breaking: descriptor types internal, AddGraphQLApi without sets, MapGraphQLApi takes HttpContext and CallerValues)`

---

### Task 5: Sample, package consumer, docs, and the publish gate

**Files:**
- Modify: `samples/LittleMonkeyGene.Samples.Shop/Program.cs` (both callbacks become `static (http, values) => …`, using `http.Request`), `tests/PackageConsumer/Program.cs`, any `README.md` or `docs/*.md` (outside `docs/api/`) that shows `ODataCallerValues`, `GraphQLCallerValues`, `values.Http` or the adapter generator packages. Find them with `grep -rn "CallerValues\|values.Http\|OData.Generators\|GraphQL.Generators" --include=*.md --include=*.cs --include=*.csproj --include=*.yml . | grep -v docs/api`.
- Vault: set *One Descriptor Table Design* to `status: implemented`. In *In-Process API Design*, *OData Adapter Design* and *GraphQL Adapter Design*, replace each passage that describes a per-adapter generator or a per-adapter caller-values type with a link to [[One Descriptor Table Design]]. Leave the vault edits uncommitted for the controller.

- [ ] **Step 1: Trimmed publish and smoke tests**, as CI does, on `osx-arm64`:
```bash
dotnet run --project samples/LittleMonkeyGene.Samples.Shop -- --seed /tmp/lmg-shop.db
dotnet publish samples/LittleMonkeyGene.Samples.Shop -c Release -r osx-arm64 --self-contained -p:PublishTrimmed=true -o /tmp/lmg-trimmed 2>&1 | tee /tmp/lmg-publish.log
build/check-publish-warnings.sh /tmp/lmg-publish.log
ConnectionStrings__Shop="Data Source=/tmp/lmg-shop.db" /tmp/lmg-trimmed/LittleMonkeyGene.Samples.Shop --urls http://127.0.0.1:5199 &
ODATA_SMOKE_URL=http://127.0.0.1:5199 dotnet test --project tests/LittleMonkeyGene.OData.Tests --filter-class "*PublishedSmokeTests"
GRAPHQL_SMOKE_URL=http://127.0.0.1:5199 dotnet test --project tests/LittleMonkeyGene.GraphQL.Tests --filter-class "*PublishedSmokeTests"
```
Expected: the warning check passes, and both smoke classes pass with none skipped. Stop the sample afterwards.

- [ ] **Step 2: Native AOT publish and smoke tests.** Repeat with `-p:PublishAot=true` into `/tmp/lmg-aot`. Read the `publish-aot` job in `.github/workflows/ci.yml` for anything it does differently, such as the compiled model or the "Query wasn't precompiled" check, and do the same. Expected: the same results as CI gets on `main`. Run the same AOT steps on `main`'s sample first, so that a failure that exists there too is not blamed on this branch.

- [ ] **Step 3: Pack all three packages** and run `build/check-package.sh` on each. Expected: Core carries `analyzers/dotnet/cs/LittleMonkeyGene.Generators.dll`, and the adapters carry no `analyzers/`.

- [ ] **Step 4: Commit** `sample, docs: one caller-values callback; plan 3 recorded`
