# Multiple Contexts, Plan 2: Isolation Between Contexts Implementation Plan (issue #83)

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Two contexts in one application behave as two APIs, except where a hook is meant for an entity type both share. Concretely:
- A two-context test host serves both contexts through OData on two prefixes, GraphQL on two paths and `IApi<A>`/`IApi<B>`, and parity tests hold the three to the same answers.
- `IForContext<TContext>`, a marker interface in Core, limits a caller context class, a hook (an operation's authorizer included) or an operation to the contexts it names. Without it nothing changes.
- The generator wires caller context classes, hooks and operations per context, and the analyzers check per context: LMG017, LMG020, LMG021 and LMG036, LMG001, LMG009 and LMG038 for a limited hook, and LMG025 for a limited operation. One new error: LMG041 (`IForContext<T>` naming a context the project does not declare). There is no LMG040: an operation that names entity types of two contexts is LMG025 already.
- Startup warnings name their context, in Core (events 3 and 7) and in the adapters (OData events 100 and 105, GraphQL events 200 and 205).
- A real-database test proves that each context's writes commit in their own transaction, on two databases.

**Architecture:**
- **The host.** A new test project, `tests/LittleMonkeyGene.MultiContext.Tests`, declares two contexts in one compilation: `StoreContext` (`Products`, `Suppliers`) and `PurchasingContext` (`Suppliers`, `PurchaseOrders`). `Supplier` is one CLR type in both. Both are served by one `WebApplication` on `TestServer`. Its first version uses no marker, which proves that plan 1's per-context models and endpoints already isolate the two.
- **The marker.** `IForContext<TContext> where TContext : DbContext` has no members. The generator reads the type arguments of every `IForContext<>` a class implements (through `AllInterfaces`, so a base class or an interface carries it to its implementers) into a new `Contexts` list on `HookModel`, `CallerContextModel` and `OperationModel` (empty means every context). The emitter skips a class for a context it does not name. One helper, `ContextLimits.Applies(EquatableArray<string> contexts, string context)`, is used by the emitter and by every analyzer, so the two cannot drift.
- **Operations.** `OperationEmitter.BelongsTo` keeps its rule and adds the marker: an operation goes to a context it applies to and whose entity types it names. An operation whose entity types span two contexts, or that is limited to a context whose entity types it does not name, goes to none; LMG025 reports it, as it reports the spanning case today, with a reason of its own for a limited operation. An operation's authorizers (`IAuthorize<TOperation>`) follow the marker like every other hook.
- **Analyzers.** `EntityHierarchy.Contexts` becomes a list of per-context records with the context's full name, its entity symbols and base types, so that each rule can group or test by context. LMG020 and LMG021 compare within each context; LMG036 groups by (context, entity type); LMG017 checks a chain against the classes of the chain's context; LMG001, LMG009 and LMG038 test a limited hook against the contexts it names.
- **Per-request state** (`RequestCallers.Owners`, the GraphQL `HttpContext.Items[typeof(GraphQLRequestState)]`) stays as it is (design decision). A test pins that a request to one endpoint that calls the other context's `IApi` in process is unaffected.

**Tech Stack:** .NET 11, EF Core 11 (SQLite, SQL Server, PostgreSQL through Testcontainers), Roslyn 5.12 generator and analyzers, Hot Chocolate 16, Microsoft.OData.Core 9, xUnit v3 on Microsoft.Testing.Platform, AwesomeAssertions.

**Spec:** the vault note *Multiple Contexts Design* (`~/Library/Mobile Documents/iCloud~md~obsidian/Documents/little-monkey-gene-vault/Multiple Contexts Design.md`), sections 2, 3, 4, 5 ("Per-request state"), 6, "Generator and analyzers, summary" and "Testing", and build order steps 3, 4 and 5. The owner's decision of 2026-12-28: no LMG040; LMG025 keeps the spanning case and gains the `IForContext` case. Plan 1 (`docs/superpowers/plans/2026-12-27-multiple-contexts-1-declaration-and-model.md`) must be merged first. "C", "G", "O", "Q", "CT", "GT", "OT", "QT" as in plan 1; "MT" is `tests/LittleMonkeyGene.MultiContext.Tests/`. Line numbers were read at main 95299eb, before plan 1; plan 1 moves some of them (it touches `EntityHierarchy.Build`, `CallerChainAnalyzer.AnalyzeInvocation`, `ApiGenerator.Initialize`, `Emitter.AppendTail` and adds `ContextDeclarations`), so re-read each place before editing.

Facts the plan relies on, checked at 95299eb:
- **Caller context classes go to every context.** `Emitter.AppendCallerContexts` (G `Emitter.cs:93-118`) writes every class of `callerContexts`, which `ApiGenerator` builds once for the whole project with the referenced ones (G `ApiGenerator.cs:47-48`, `:72-73`). The same value types get a typed `For(this ApiCaller<TContext> …)` and `Add(this CallerValues<TContext> …)` overload (G `Emitter.cs:248-253`).
- **Hooks are wired by entity type.** `Emitter.AppendEntityHooks` (G `Emitter.cs:49-91`) asks `Registration` (G `Emitter.cs:276-311`) for every hook and entity.
- **Operation authorizers ignore any context.** `Emitter.AppendOperations` (G `Emitter.cs:125-131`) takes each operation's authorizers from `OperationEmitter.Authorizers` (G `OperationEmitter.cs:19-23`), which lists every hook implementing `IAuthorize<TOperation>`, unfiltered.
- **Operations are split by entity type.** `OperationEmitter.Of` (G `OperationEmitter.cs:136-141`) keeps an operation when `BelongsTo` (`:150-152`) holds: its bound type is the context's, and its result element type is the context's or no context's. An operation bound to a type of A whose result is an entity of B goes to neither context, and LMG025 reports it: `OperationAnalyzer.AnalyzeBinding` (G `Analyzers/OperationAnalyzer.cs:243-253`) returns early when any context gets the operation, and otherwise reports `"'{0}' {1}, so it is not registered"` with the reason `is bound to '{bound}', which is not an entity set of a marked context in this project` or `is bound to '{bound}' and returns '{result}', entities of different marked contexts`. The guide's row is `docs/api/guides/operations.mdx:403`. `OperationIndex` (G `Analyzers/OperationIndex.cs:11-21`) uses the same `BelongsTo`.
- **The analyzers' rules are project-wide today:**
  - LMG020 compares every pair of operations by name and binding (G `Analyzers/OperationAnalyzer.cs:122-136`).
  - LMG021 compares an unbound operation's name with the set names of every context (`:261-282`, the `SelectMany` at `:268`).
  - LMG001, LMG009, LMG036 and LMG038 are computed in `HookClassAnalyzer.AnalyzeEntities` (G `Analyzers/HookClassAnalyzer.cs:200-306`) against the union of all contexts: `hierarchy.Entities`, the base types of all entities and `hierarchy.EntityNames`; LMG036 groups sources by entity type alone (`:220`, `:258-263`, `:295-302`; the referenced case in `AnalyzeReferenced` from `:317`).
  - LMG017 checks a chain against every required class of the project and its listings (G `Analyzers/CallerChainAnalyzer.cs:45-58`, `:143-155`).
- **`EntityHierarchy`** (G `EntityHierarchy.cs:17-34`) holds `Contexts`, a list of `(HashSet<string> EntityTypes, List<string> SetNames, Dictionary<string, string> Exposed)` without the context's name, and project-wide `Entities` and `_bases` (`:15`, `:93-118`); `IsEntityLike` (`:70-86`) reads the project-wide sets.
- **Startup logs.** Core's messages are in C `Diagnostics/Log.cs`. Event 3 (`OperationWithoutAuthorizer`, `:27-31`) and event 7 (`HiddenPropertyWithoutInsertStep`, `:51-55`) do not name the context; event 6 (`ReferencedHookUnused`, `:45-49`) does. `ApiModelValidator` logs them once per model (C `Validation/ApiModelValidator.cs:124-132`, `TryClaimStartupLog`; the calls at `:130`, `:176`, `:280`). Event ids 1 to 7 are taken. After plan 1 the model records `ContextType`.
- **The adapters' startup logs** do not name the context: OData event 100 `"OData model: {Warning}"` (O `Edm/ODataLog.cs:10`, logged by `EdmModelFactory` at O `Edm/EdmModelFactory.cs:86`) and event 105 `"OData: expanded collections limited in the database: …"` (`:16`, logged once per request handler at O `Http/ODataRequestHandler.cs:234`); GraphQL event 200 `"GraphQL schema: {Warning}"` and event 205 `"GraphQL schema: nested lists limited in the database: …"` (Q `Schema/GraphQLLog.cs:10`, `:22`, logged at Q `Schema/GraphQLSchemaModel.cs:149`, `:153`). Their logger categories are fixed per adapter (O `Http/ODataService.cs:45`, Q `Execution/GraphQLService{TContext}.cs:54`), so the category cannot tell two contexts apart.
- **Tests pin the old texts.** Event 3: CT `Operations/SampleOperationTests.cs:205-207`, QT `Http/BootstrapTests.cs:61-63`; event 7: CT `ConfiguredApiTests.cs:445-446`, `:490`, `:499-500`; event 100: OT `Http/SkeletonTests.cs:156-157`, OT `Http/OperationMetadataTests.cs:234`, OT `Http/ConfiguredApiTests.cs:264` (a `StartsWith("OData model:")`); event 105: OT `Http/ExpandProviderTests.cs:142-145`, `:159`; events 200 and 205: QT `SchemaModelTests.cs:416-417`, `:435`, `:483`, QT `Http/ConfiguredApiTests.cs:158-160`. `grep -rn "has no IAuthorize<\|has no database default\|OData model:\|OData: expanded\|GraphQL schema:" tests src --include=*.cs` lists them.
- **Caller values in process.** `OperationRunner` (C `InProcess/OperationRunner.cs:205-238`) throws `InvalidOperationException` for a value whose type has no caller context class (`:214-218`, `"No caller context class is registered for {type.FullName}, so the value passed with With would be ignored."`), and for a required class that was not applied (`:224-234`, `"Required caller context classes were not applied: {class.FullName} (pass {Value}); …."`). Only a wildcard test pins the second (CT `RequestScopeTests.cs:66`, `"*Required caller context*TenantContext*"`). Values reach it from `ApiCaller<TContext>.With<TValue>` (C `InProcess/ApiCaller.cs:49`), `CallerValues<TContext>.With<TValue>` (C `InProcess/CallerValues{TContext}.cs:42`) and the generated typed overloads; the adapters take one values callback per endpoint, `Action<HttpContext, CallerValues<TContext>>` (O `ODataEndpointRouteBuilderExtensions.cs:41`, Q `GraphQLApiEndpointRouteBuilderExtensions.cs:42`).
- **Real-database tests** take their database from `TestDatabase.CreateAsync()` (`tests/LittleMonkeyGene.Testing/TestDatabase.cs:75`) on the provider `LMG_TEST_PROVIDER` names (`TestProviders.Current`, `tests/LittleMonkeyGene.Testing/TestProviders.cs:9`), and configure a context with `db.Use(builder, sharedConnection, …)` (`TestDatabase.cs:110-140`). CI's `test-provider` job runs the whole solution on `sqlserver` and `postgres` (`.github/workflows/ci.yml:162-200`); the `build` job runs it on SQLite.
- **Dependency injection.** Hook classes are registered with `TryAddScoped` (G `Emitter.cs:184-187`), once whatever the number of contexts. The Autofac host option is `TestContainer.Autofac` (`tests/LittleMonkeyGene.Testing.Hosting/TestContainer.cs`). `tests/LittleMonkeyGene.Testing.Hosting` references the Shop sample (`LittleMonkeyGene.Testing.Hosting.csproj:15`), so MT gets `ShopContext` and its generated `ShopContextApi` in its references too.
- **Core folders.** C `Configuration/` holds `IConfigureApi.cs` and `ApiConfiguration*.cs`; C `Contexts/` holds the hook and operation context classes. CT `Architecture/CoreFolderDependencyTests.cs` checks the folders' dependencies.
- **Listed types by identity.** A listed class that names a type which is another type of the same name in the referencing project (a linked source file) is LMG039 (G `Analyzers/DiagnosticDescriptors.cs:334-341`), and nothing it declares for that type is registered (#78, commit 9e3b676).

## Conflicts with the design

1. **The host is not built on the Shop sample.** The design's test host is "`ShopContext` plus a second context". The marker's isolation tests need both contexts in one compilation: `IForContext<ShopContext>` in another project would be LMG041, and the Shop sample's generated code lives in the sample's assembly. Adding a second context to the sample would also make the getting-started sample a two-context application and need a second compiled model for the trimmed and AOT publishes. So the host declares its own two contexts, with the shop's shape (`Product`, `Supplier`) and a shared `Supplier`. The design's "(a `Supplier` reference table, say)" is kept.
2. **"Event 6 covers" an unused referenced caller context class.** Event 6's message reads "Hook {Hook} from {Assembly} matches no entity of {Context}; it is not used", which is wrong for a caller context class, and `LoggerMessage` refuses two methods with one event id (SYSLIB1006, an error here). Task 4 logs such a class with a new event 8 and leaves event 6 for hooks.

## Global Constraints

- Branch `feature/multiple-contexts-2-isolation` from `main` after plan 1's pull request merges. One pull request for this plan.
- Warnings are errors and StyleCop applies. Every new or changed `src` member has XML documentation, internal ones included. `dotnet build -c Release` ends with 0 warnings after every task.
- `IForContext<TContext>` is supported public API, fully documented, with no `EditorBrowsable` attribute. Anything else public that only generated code calls gets `[EditorBrowsable(EditorBrowsableState.Never)]` and the "not a supported API" remark.
- **Nothing changes for one context.** With a single declaration, the generated file of every existing generator test is byte-identical (`EmitterSnapshotTests` included), and no existing analyzer test changes its expectations. A class with `IForContext<TheOnlyContext>` generates exactly what it generates without the marker. Log texts do change (they gain the context's name), and the tests that pin them are updated in Task 2.
- The generator stays on Roslyn 5.12 and netstandard2.0. DI stays agnostic: closed generics only, and the two-context host also runs on Autofac.
- Tests use xUnit v3 and AwesomeAssertions. Messages are pinned with their exact text. Run one class with `dotnet test --project tests/<Project> --filter-class "*<ClassName>"`. Tests that belong together are grouped under a comment, never a `#region`.
- New rules go in G `AnalyzerReleases.Unshipped.md` (plan 1 made `DiagnosticCatalogueTests` read it). Guides and `CHANGELOG.md` are plan 3's; the doc sentences this plan's behaviour needs are listed under "Hand-over to plan 3".
- The CI floor changes once, in Task 10, from the real full run: total − 10.
- Commits end with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. Never stage `.DS_Store`.

## Review Focus

1. **A required caller context class limited to A never blocks B,** in process, over OData and over GraphQL, and LMG017 does not ask a B chain for its value. A value for A's class passed to B throws. Tasks 3, 7 and 8.
2. **A hook limited to A does not run for B's writes of the shared `Supplier`,** while a hook without the marker runs for both, each from its own scope (one instance per operation scope, as now). An operation's authorizer limited to A does not authorize it in B. Tasks 4 and 8.
3. **An operation that names types of two contexts is never silently dropped:** LMG025 at the class, without the marker as today, and with `IForContext<A>` with a reason that names A. Task 5.
4. **No over-report.** Two contexts that each have an operation `Total` or a set `Suppliers` get no LMG020 or LMG021; two query sources for `Supplier`, one per context with the marker, get no LMG036. Task 7.
5. **The per-request rules hold.** A GraphQL request to `/store/graphql` whose host field calls `IApi<PurchasingContext>` in process does not trip "one caller per request scope". Task 2.
6. **The startup warnings of two contexts can be told apart,** in Core and both adapters. Task 2.

## File Structure

| File | Change | Responsibility after this plan |
|---|---|---|
| C `Configuration/IForContext.cs` | Create | The marker interface |
| C `Diagnostics/Log.cs`, `Validation/ApiModelValidator.cs` | Modify | Events 3 and 7 name the context; event 8 |
| C `Model/ApiModelBuilder.cs`, `Model/UnusedHook.cs` | Modify | `UnusedReferencedCallerContext` |
| O `Edm/ODataLog.cs`, `Edm/EdmModelFactory.cs`, `Http/ODataRequestHandler.cs`, `Http/ODataService.cs` | Modify | Events 100 and 105 name the context |
| Q `Schema/GraphQLLog.cs`, `Schema/GraphQLSchemaModel.cs`, `Execution/GraphQLService{TContext}.cs` | Modify | Events 200 and 205 name the context |
| G `KnownNames.cs`, `SymbolExtensions.cs`, `ModelReader.cs`, `ListedClass.cs`, `Models/HookModel.cs`, `Models/CallerContextModel.cs`, `Models/OperationModel.cs`, `OperationReader.cs` | Modify | The `Contexts` of a class |
| G `ContextLimits.cs` | Create | Whether a class applies to a context; the one rule for the emitter and the analyzers |
| G `Emitter.cs`, `OperationEmitter.cs`, `ApiGenerator.cs` | Modify | Per-context wiring, authorizers included |
| G `EntityHierarchy.cs`, `Analyzers/OperationIndex.cs` | Modify | Per-context entity data with the context's name |
| G `Analyzers/OperationAnalyzer.cs`, `HookClassAnalyzer.cs`, `CallerChainAnalyzer.cs`, `ContextDeclarationAnalyzer.cs`, `DiagnosticDescriptors.cs`, `AnalyzerReleases.Unshipped.md` | Modify | LMG025 extended; LMG041; per-context LMG001, LMG009, LMG017, LMG020, LMG021, LMG036, LMG038 |
| MT (new project) | Create | The two-context host, parity, isolation and real-database tests |
| `LittleMonkeyGene.slnx`, `.github/workflows/ci.yml` | Modify | The new project; the test total |

---

### Task 1: The two-context host and its parity tests

**Files:**
- Create:
  - MT `LittleMonkeyGene.MultiContext.Tests.csproj`: `net11.0`, `OutputType Exe`, `IsPackable false`, `EmitCompilerGeneratedFiles true`; packages as `tests/LittleMonkeyGene.EndToEnd.Tests/LittleMonkeyGene.EndToEnd.Tests.csproj` (AwesomeAssertions, EF Core SQLite, DI, coverage, TRX, xunit.v3); project references to `src/LittleMonkeyGene.Core`, `.OData`, `.GraphQL`, `tests/LittleMonkeyGene.Testing`, `tests/LittleMonkeyGene.Testing.Hosting`, and the generator as an analyzer (`OutputItemType="Analyzer" ReferenceOutputAssembly="false"`). Through Testing.Hosting the project also references the Shop sample; nothing in MT uses it, and its `ShopContext` is a referenced type, not a declaration of this project.
  - MT `Model/Shared.cs`: `namespace LittleMonkeyGene.MultiContext.Tests.Shared`: `public class Supplier { int Id; string Code; string Name; int TenantId }`, `public interface ITenantOwned { int TenantId { get; set; } }` (Supplier implements it), `public sealed record Tenant(int Id)`, `public sealed class CurrentTenant { int Id }`, `public sealed class TenantContext(CurrentTenant current) : ICallerContext<Tenant>` (required), `public sealed class TenantFilter(CurrentTenant tenant) : IFilter<ITenantOwned>`. The same shapes as the Tenancy sample (`samples/LittleMonkeyGene.Samples.Tenancy/Tenancy.cs:22-89`).
  - MT `Model/Store.cs`: `namespace …Store`: `public class Product : ITenantOwned { Id, Name, decimal Price, int SupplierId, Supplier Supplier, TenantId }`, `[ApiContext] public class StoreContext(DbContextOptions<StoreContext> o) : DbContext(o)` with `Products` and `Suppliers`.
  - MT `Model/Purchasing.cs`: `namespace …Purchasing`: `public class PurchaseOrder : ITenantOwned { Id, int SupplierId, Supplier Supplier, int Quantity, TenantId }`, `[ApiContext] public class PurchasingContext(DbContextOptions<PurchasingContext> o) : DbContext(o)` with `Suppliers` and `PurchaseOrders`.
  - MT `TwoContextHost.cs`: `internal sealed class TwoContextHost : IAsyncDisposable`, `static Task<TwoContextHost> StartAsync(TestContainer container = TestContainer.Microsoft, Action<IServiceCollection>? services = null, Action<HttpContext, CallerValues<StoreContext>>? storeValues = null, Action<HttpContext, CallerValues<PurchasingContext>>? purchasingValues = null)`. The two values callbacks are separate, because each endpoint's callback is typed on its context (`Action<HttpContext, CallerValues<TContext>>`); the defaults add the tenant from `X-Tenant` with the generated `Add(Tenant)` of each context. One `WebApplication` on `TestServer`; each context on its own `TestDatabase` (two databases, so the contexts never share a table); `AddStoreContextOData()`, `AddStoreContextGraphQL()`, `AddPurchasingContextOData()`, `AddPurchasingContextGraphQL()`; `MapOData<StoreContext>("store/odata", storeValues)`, `MapOData<PurchasingContext>("purchasing/odata", purchasingValues, o => o.Namespace = "Contoso.Purchasing")`, `MapGraphQLApi<StoreContext>("store/graphql", storeValues)`, `MapGraphQLApi<PurchasingContext>("purchasing/graphql", purchasingValues)`; the user from `X-User`, as the Shop sample does (`samples/LittleMonkeyGene.Samples.Shop/Program.cs:38-87`); a seed of two suppliers in tenant 1 and one in tenant 2 in both databases (the same ids), three products and two purchase orders. `Client(string tenant = "1")` returns an `HttpClient`; `GraphQL(string path, string tenant = "1")` returns the `GraphQLClient` of `Testing.Hosting`; `Services` exposes the root provider; `Logs` the `LogCollector`.
  - MT `ParityTests.cs`, `IsolationTests.cs` (Task 8 fills it), `RealDatabaseTests.cs` (Task 9).
- Modify: `LittleMonkeyGene.slnx` (MT under `/tests/`).

- [x] **Step 1: Create and build.** Create the project and the model with both `[ApiContext]` contexts, add it to the solution, and build: `dotnet build -c Release`. Expect success with two generated files, `StoreContextApi.g.cs` and `PurchasingContextApi.g.cs`. Both `BuildModel`s register `TenantContext` and `TenantFilter` (for `Supplier` and for the context's own entity): that is today's behaviour, and right here, since both contexts are tenanted.
- [x] **Step 2: Parity tests** (MT `ParityTests`), each asking OData, GraphQL and `IApi<T>.For(user).For(new Tenant(1))` the same question and asserting the same ids in the same order, as `tests/LittleMonkeyGene.Parity.Tests/ParityTests.cs:28-38` does:
  - `Store_products_ordered_by_name` (store endpoints and `IApi<StoreContext>`).
  - `Purchase_orders_by_quantity` (purchasing endpoints and `IApi<PurchasingContext>`).
  - `Suppliers_of_tenant_1_through_either_context`: both contexts answer tenant 1's two suppliers from their own database. Insert a third supplier through `POST /store/odata/Suppliers`: the store answers three, purchasing still two. This pins one model and one database per context.
  - `Each_endpoint_serves_its_own_sets`: `/store/odata/$metadata` has `Products` and no `PurchaseOrders`, and its schema namespace is `LittleMonkeyGene.MultiContext.Tests.Store`; `/purchasing/odata/$metadata` the reverse, with namespace `Contoso.Purchasing`. The GraphQL `Query` type at `/store/graphql` has `products` and no `purchaseOrders`; the reverse at `/purchasing/graphql`.
  - `Each_IApi_has_its_own_model`: `IApi<StoreContext>` querying `PurchaseOrder` answers `NotFound` (`There is no entity set of PurchaseOrder.`), and `IApi<PurchasingContext>` querying `Product` the same.
  - `Both_contexts_start_and_validate`: `ValidateStoreContextApi()` and `ValidatePurchasingContextApi()` on the host's provider do not throw.
  - `Both_contexts_run_on_Autofac`: the parity of `Store_products_ordered_by_name` and `Purchase_orders_by_quantity` with `TestContainer.Autofac`.
  - Run: `dotnet test --project tests/LittleMonkeyGene.MultiContext.Tests --filter-class "*ParityTests"`. Expect PASS on plan 1's code. A failure is a gap in plan 1: fix it in src with a focused test in the matching project, and name it in the report.
- [x] **Step 3: Commit** `test: a two-context host with parity across OData, GraphQL and the in-process API (#83)`.

### Task 2: Per-request state across contexts, and startup warnings that name the context

**Files:**
- Modify:
  - C `Diagnostics/Log.cs:27-31` (event 3), `:51-55` (event 7), C `Validation/ApiModelValidator.cs:176`, `:280` (the two calls, and the methods they are in).
  - O `Edm/ODataLog.cs:10` (event 100), `:16` (event 105); O `Edm/EdmModelFactory.cs:72-90` (`Build` takes the context's name for the warnings it logs); O `Http/ODataService.cs` (passes `typeof(TContext).Name`); O `Http/ODataRequestHandler.cs:226-236` (`LogLimiting`).
  - Q `Schema/GraphQLLog.cs:10` (event 200), `:22` (event 205); Q `Schema/GraphQLSchemaModel.cs:126-156` (`Build` takes the context's name); Q `Execution/GraphQLService{TContext}.cs` (passes it).
  - The tests that pin the old texts (Facts): CT `Operations/SampleOperationTests.cs:205-207`, CT `ConfiguredApiTests.cs:445-446`, `:490`, `:499-500`, QT `Http/BootstrapTests.cs:61-63`, QT `SchemaModelTests.cs:416-417`, `:435`, `:483`, QT `Http/ConfiguredApiTests.cs:158-160`, OT `Http/SkeletonTests.cs:156-157`, OT `Http/OperationMetadataTests.cs:234`, OT `Http/ConfiguredApiTests.cs:264`, OT `Http/ExpandProviderTests.cs:142-145`, `:159`. Recheck with the grep in Facts first; every hit changes.
- Test: MT `ParityTests.cs` (two tests), and the pinned tests above.

**Interfaces:**
- Event 3: `"Operation {Operation}{Binding} of {Context} has no IAuthorize<{Operation}>; it is allowed to every caller the bound type allows."` (with a binding: "Operation CategorySummary bound to Categories of ShopContext has no IAuthorize<CategorySummary>; …").
- Event 7: `"Hidden property {Entity}.{Property} of {Context} is required and has no database default: …"` (the rest unchanged).
- Event 100: `"OData model of {Context}: {Warning}"`. Event 105: `"OData of {Context}: expanded collections limited in the database: {Limited} (provider {Provider} {Listed} LateralJoinProviders, LimitNestedCollectionsInDatabase {Option})"`.
- Event 200: `"GraphQL schema of {Context}: {Warning}"`. Event 205: `"GraphQL schema of {Context}: nested lists limited in the database: {Limited} (provider {Provider} {Listed} LateralJoinProviders, LimitNestedCollectionsInDatabase {Option})"`.
- `{Context}` is the context's simple name. In Core it is `model.ContextType?.Name ?? "the context"` (plan's call: a hand-built test model without a context still logs); in the adapters it is `typeof(TContext).Name`, passed down by the generic services. Event ids, levels and categories do not change.

- [x] **Step 1: Failing tests.**
  - The pinned tests listed under Files get the new texts, with the context's name (`ShopContext`, `SalesContext`, `LedgerContext`, … as each host's context is; their models are built with `ApiModelBuilder.For<T>()` since plan 1). A `StartsWith("OData model:")` becomes `StartsWith("OData model of ")`, a `StartsWith("OData: expanded collections")` becomes `StartsWith("OData of ")` plus a `Contains(": expanded collections limited in the database")`.
  - MT `ParityTests.A_GraphQL_request_to_one_context_may_call_the_other_in_process`: the host registers a host field on the store schema (`services` callback, through the `IRequestExecutorBuilder` that `AddStoreContextGraphQL()` returns, with `AddTypeExtension` of a `[ExtendObjectType("Query")]` class, as QT `Http/RegistrationTests.cs:196` does) that injects `IApi<PurchasingContext>` and returns the count of purchase orders for tenant 1. `{ products { nodes { id } } purchaseOrderCount }` at `/store/graphql` answers both with no error. This pins the design's "keep both as they are" for `RequestCallers.Owners` and the GraphQL request state.
  - MT `ParityTests.Startup_warnings_of_two_contexts_name_their_context`: Task 1's model gains `public sealed class SupplierCount : IFunction<NoArgs, int>` in `Model/Shared.cs`, which names no entity type and has no marker, now or later, so it goes to both contexts and has no authorizer. Event 3 is logged twice, exactly `"Operation SupplierCount of StoreContext has no IAuthorize<SupplierCount>; it is allowed to every caller the bound type allows."` and the same with `PurchasingContext`. Event 105 is logged once per endpoint, one naming each context, after a request to each `$expand`-free set (`host.Logs`, `LogCollector` from `tests/LittleMonkeyGene.Testing/LogCollector.cs`).
  - Run the changed classes. Expect FAIL on the texts.
- [x] **Step 2: Implement** the six messages and pass the context's name.
- [x] **Step 3: Run** CT, OT, QT and MT. Expect PASS.
- [x] **Step 4: Commit** `feat(core,odata,graphql): startup warnings name their context (#83)`.

### Task 3: `IForContext<TContext>`, and caller context classes per context

**Files:**
- Create: C `Configuration/IForContext.cs`, G `ContextLimits.cs`.
- Modify:
  - G `KnownNames.cs` (add `internal const string ForContext = "IForContext";`).
  - G `SymbolExtensions.cs`: `internal static IEnumerable<INamedTypeSymbol> ForContexts(this INamedTypeSymbol type)`: the type arguments of every core `IForContext<>` in `AllInterfaces`, through `CoreTypes.IsCore(i, KnownNames.ForContext)` with arity 1. `AllInterfaces` carries a marker from a base class or from an interface the class implements.
  - G `ModelReader.cs:99-170` (`ReadHook`, `ReadCallerContext`) and G `OperationReader.cs` (`Read`): fill `Contexts`.
  - G `ListedClass.cs:62`, `:67`: listed classes are read through the same `ModelReader` methods; a context argument is checked by identity (below).
  - G `Models/HookModel.cs`, `Models/CallerContextModel.cs`, `Models/OperationModel.cs`: a last positional member `EquatableArray<string> Contexts` (fully qualified, `global::`-prefixed context names as `FullName()` writes them, ordered and distinct; empty when the class names none).
  - G `Emitter.cs:93-118` (`AppendCallerContexts`): skip a class for which `!ContextLimits.Applies(caller.Contexts, context.Type)`.
- Test: GT `ApiGeneratorTests.cs` (a group of tests under the comment `// Per-context caller contexts`), CT `ForContextTests.cs` (new).

**Interfaces:**
- C `Configuration/IForContext.cs`, beside `IConfigureApi.cs` (plan's call: it configures where a class applies, like `IConfigureApi`; `Contexts/` holds the hook and operation context classes, which a reader would confuse it with):
  ```csharp
  /// <summary>
  /// Limits a caller context class, a hook class or an operation class to the database contexts it names. A class
  /// without it applies to every context of its project that it can apply to; a class may implement it for several
  /// contexts, and a base class or an interface that implements it limits the classes that derive from it or implement
  /// it. Only contexts declared in the same project, with [ApiContext] or [ApiContext<TContext>], may be named
  /// (LMG041); a class in a hook library may name any context, and a project that does not declare it does not use it.
  /// </summary>
  /// <typeparam name="TContext">A database context the class applies to.</typeparam>
  public interface IForContext<TContext>
      where TContext : DbContext;
  ```
  (The file name follows the repository's rule for generic types: if StyleCop SA1649 asks for it, `IForContext{TContext}.cs`.)
- `internal static class ContextLimits { internal static bool Applies(EquatableArray<string> contexts, string context) => contexts.Count == 0 || contexts.Contains(context); }`, documented as the one rule the emitter and the analyzers share.
- **Context arguments by identity.** For a listed class (read from a referenced assembly), an `IForContext<T>` argument whose full name names a type of this compilation that is not the same symbol as `T` (the LMG039 situation) is written into `Contexts` as `"<other>" + FullName()`, a string no context's `Type` equals. The class is then limited and applies to no local context, rather than being taken for the local type of the same name, or, with the argument dropped, for every context (plan's call: type identity, not string comparison, as #78 settled for listed hooks). LMG039 reports it as today.
- Generated code: a caller context class limited to other contexts writes neither its `builder.CallerContext<…>` line nor its typed `For`/`CallerValues.Add` overload in this context's file, and it is not registered with `TryAddScoped` by this context's `Add{Base}Api` (`registrations` gets only what a section wrote). If another context of the project uses it, that context's `Add…Api` registers it.

- [ ] **Step 1: Failing tests.**
  - CT `ForContextTests`: `IForContext_takes_a_DbContext_only` (constraint, by reflection), `IForContext_has_no_members`, and `IForContext_is_in_the_configuration_folder_namespace` if CT `Architecture/CoreFolderDependencyTests.cs` needs a new entry (run it).
  - GT `ApiGeneratorTests`, group "Per-context caller contexts", all with two contexts `ShopContext` and `ZooContext` in one compilation (reuse the existing two-context sources from around line 1155, or the OperationGeneratorTests ShopContext/ZooContext pair):
    - `A_caller_context_without_the_marker_goes_to_every_context`: today's output, unchanged, in both files.
    - `A_caller_context_for_one_context_goes_to_that_context_only`: `TenantContext : ICallerContext<Tenant>, IForContext<ShopContext>`; `ShopContextApi` has `builder.CallerContext<global::Tenant, global::TenantContext>();`, `For(this … ApiCaller<global::ShopContext> caller, global::Tenant value)` and `Add(this … CallerValues<global::ShopContext> values, global::Tenant value)`; `ZooContextApi` has none of the three, no `Add(this global::LittleMonkeyGene.CallerValues<global::ZooContext>` overload for `Tenant`, and its `AddZooContextApi` has no `TryAddScoped<global::TenantContext>`.
    - `A_caller_context_for_two_contexts_goes_to_both`: `IForContext<ShopContext>, IForContext<ZooContext>`.
    - `A_marker_on_an_abstract_base_limits_its_subclasses`: `abstract class ShopOnly : IForContext<ShopContext>` and `sealed class TenantContext : ShopOnly, ICallerContext<Tenant>`: Shop only.
    - `A_marker_on_an_interface_limits_its_implementers`: `interface IShopCallerContext : IForContext<ShopContext>` implemented by `TenantContext`: Shop only.
    - `With_one_context_the_marker_changes_nothing`: `IForContext<ShopContext>` with `ShopContext` alone produces the same file as without the marker (string equality).
    - `A_caller_context_for_a_context_declared_by_an_api_class`: plan 1's data library (`Contoso.Data.InventoryContext`) declared by `[ApiContext<Contoso.Data.InventoryContext>] public static class InventoryApi`, plus an in-source `[ApiContext] ZooContext`; `TenantContext : ICallerContext<Tenant>, IForContext<Contoso.Data.InventoryContext>` is in `InventoryContextApi` only.
    - `A_listed_caller_context_for_another_context_is_not_registered`: a referenced library (`BuildLibrary("Hooks", generate: true, …)`) lists `TenantContext : ICallerContext<Tenant>, IForContext<ShopContext>`, with `ShopContext` in a shared referenced library, and the referencing project declares only `ZooContext`: `ZooContextApi` has no `CallerContext` line for it. (Task 4 adds its startup log.)
    - `A_listed_caller_context_whose_context_is_another_type_here_is_not_registered`: the library and the referencing project both compile a linked `ShopContext` source (two types of one name); the listed `TenantContext : ICallerContext<Tenant>, IForContext<ShopContext>` names the library's type, and the referencing project's own `[ApiContext] ShopContext` gets no `CallerContext` line for it.
  - Run: `dotnet test --project tests/LittleMonkeyGene.Generators.Tests --filter-class "*ApiGeneratorTests"`, then `--project tests/LittleMonkeyGene.Core.Tests --filter-class "*ForContextTests"`. Expect FAIL.
- [ ] **Step 2: Implement** the interface, `ForContexts`, `Contexts` on the three models (read for local and listed classes alike, since `ListedClass.ReadHook`/`ReadCallerContext` call the same `ModelReader` methods, with the identity rule for listed ones), `ContextLimits` and the emitter filter. Keep the models' order and equality: an unchanged class must leave the pipeline cached (`AssertEntityPropertyEditLeavesAdapterOutputCached` stays green).
- [ ] **Step 3: Run** the two classes, then `EmitterSnapshotTests`, CT `CoreFolderDependencyTests` and the whole Generators project. Expect PASS, the snapshot byte-identical.
- [ ] **Step 4: Commit** `feat(core,generators): IForContext<TContext> limits a caller context class to its contexts (#83)`.

### Task 4: Hooks and operation authorizers per context, and the startup log of unused referenced classes

**Files:**
- Modify:
  - G `Emitter.cs:49-91` (`AppendEntityHooks`): skip a hook for which `!ContextLimits.Applies(hook.Contexts, context.Type)`, before calling `Registration`.
  - G `Emitter.cs:125-131` (`AppendOperations`) and G `OperationEmitter.cs:19-23` (`Authorizers`): `Authorizers(operation, hooks, string context)` lists only hooks that implement `IAuthorize<TOperation>` and for which `ContextLimits.Applies(hook.Contexts, context)`; `AppendOperations` passes `context.Type`.
  - G `Emitter.cs:133-148` (`AppendUnusedReferenced`): a referenced hook limited to other contexts is written as unused, as one that matches no entity is. A referenced caller context class limited to other contexts is written with the new `builder.UnusedReferencedCallerContext("…", "…", nameof(…));`. This needs the referenced caller context classes in the emitter: `ApiGenerator` passes `referencedCallerContexts` the way it passes `referencedHooks` (G `ApiGenerator.cs:66-71`, `:76-83`).
  - C `Model/ApiModelBuilder.cs` (next to `UnusedReferencedHook`; find it with `grep -n "UnusedReferencedHook" src/LittleMonkeyGene.Core/Model/ApiModelBuilder.cs`), C `Model/UnusedHook.cs` (a `Kind` for hook or caller context class), C `Diagnostics/Log.cs` (event 8), C `Validation/ApiModelValidator.cs:128-131`.
- Test: GT `ApiGeneratorTests.cs` (group `// Per-context hooks`), GT `OperationGeneratorTests.cs` (one test), GT `ReferencedHooksTests.cs`, CT `ApiModelValidatorTests.cs`.

**Interfaces:**
- `public ApiModelBuilder UnusedReferencedCallerContext(string type, string assembly, string context)`, generator-only, beside `UnusedReferencedHook`.
- Event 8, Information: `"Caller context class {Class} from {Assembly} is for other contexts than {Context}; it is not used."`. Event 6's text does not change (a hook limited to another context "matches no entity of" this context in the sense that it is not wired to any; plan 3's guide says so).
- A listed class that is both a hook and a caller context class, limited to another context, is logged twice, with event 6 and event 8, once per role (plan's call: each role is reported where it is reported today; the two lines say different things, and plan 3 documents it).

- [ ] **Step 1: Failing tests.**
  - GT, group "Per-context hooks" (two contexts that both expose `Supplier`, plus `Product` in Shop and `Animal` in Zoo):
    - `A_hook_without_the_marker_is_wired_into_every_context_that_exposes_its_type`: `SupplierCheck : IValidate<Supplier>` appears in both `Suppliers` blocks.
    - `A_hook_for_one_context_is_wired_there_only`: `SupplierAudit : IAfterUpdate<Supplier>, IForContext<ShopContext>` appears in `ShopContextApi`'s `Suppliers` block and not in `ZooContextApi`'s, and `AddZooContextApi` does not register it.
    - `A_base_type_hook_for_one_context`: `TenantFilter : IFilter<ITenantOwned>, IForContext<ZooContext>` is wired on every `ITenantOwned` entity of Zoo and on none of Shop.
    - `A_hook_inheriting_the_marker_from_an_abstract_base`: `abstract class ZooHook : IForContext<ZooContext>`, `sealed class SupplierZooCheck : ZooHook, IValidate<Supplier>`: Zoo's `Suppliers` block only.
    - `A_query_source_per_context_for_a_shared_type`: two `IQuerySource<Supplier>` classes, one per context with the marker; each context gets its own `.Source<…>()`.
    - `With_one_context_the_marker_changes_nothing` for a hook.
  - GT `OperationGeneratorTests.An_operation_authorizer_for_one_context_authorizes_it_there_only`: `SupplierAverage : IFunction<NoArgs, int>` (in both contexts) and `SupplierAverageAuthorizer : IAuthorize<SupplierAverage>, IForContext<ShopContext>`: Shop's registration of `SupplierAverage` carries `.Authorize<global::SupplierAverageAuthorizer>()`, Zoo's does not, and `AddZooContextApi` does not register the authorizer.
  - GT `ReferencedHooksTests`: `A_listed_hook_for_another_context_is_logged_as_unused`: the referencing project's `BuildModel` contains `builder.UnusedReferencedHook("Hooks.SupplierAudit", "Hooks", nameof(global::ZooContext));`. `A_listed_caller_context_for_another_context_is_logged_as_unused`: `builder.UnusedReferencedCallerContext("Hooks.TenantContext", "Hooks", nameof(global::ZooContext));`. `A_listed_class_that_is_hook_and_caller_context_for_another_context_is_logged_for_both`: both lines for one class.
  - CT `ApiModelValidatorTests.An_unused_referenced_caller_context_is_logged_once`: event 8 with the exact text, once per model.
  - Run the four classes. Expect FAIL.
- [ ] **Step 2: Implement.**
- [ ] **Step 3: Run** the four classes and the Generators and Core projects. Expect PASS.
- [ ] **Step 4: Commit** `feat(generators): IForContext<TContext> limits a hook and an operation's authorizer to its contexts; unused referenced classes are logged (#83)`.

### Task 5: Operations per context, and LMG025 for a limited operation

**Files:**
- Modify:
  - G `EntityHierarchy.cs:13-34`, `:70-118`: `Contexts` becomes `List<ContextEntities>`, a small internal class with `string Context` (the context's `FullName()`), `string Name` (its simple name), `HashSet<string> EntityTypes`, `List<string> SetNames`, `Dictionary<string, string> Exposed`, `HashSet<ITypeSymbol> Entities`, `HashSet<ITypeSymbol> BaseTypes` (base classes, `object` excluded, and interfaces, as `_bases` holds them) and `bool IsEntityLike(ITypeSymbol type)` over its own sets. The project-wide `Entities`, `EntityNames` and `IsEntityLike` stay as the union. `Build` reads plan 1's `ContextDeclarations.Generated`. Every use of `Contexts` is updated (`grep -rn "\.Contexts" src/LittleMonkeyGene.Generators`).
  - G `OperationEmitter.cs:129-152`: `Of` and `BelongsTo` take the operation's `Contexts` and the context's full name.
  - G `ApiGenerator.cs:53-58`: `allEntities` stays the union.
  - G `Analyzers/OperationIndex.cs:11-21` (passes each context's name to `BelongsTo`) and G `Analyzers/OperationAnalyzer.cs:243-253` (`AnalyzeBinding`, LMG025 with the marker).
- Test: GT `OperationGeneratorTests.cs`, GT `AnalyzerTests.cs` (the existing LMG025 tests plus a group `// LMG025 and IForContext`), GT `EntityHierarchyTests.cs`.

**Interfaces:**
- **`BelongsTo(operation, string context, ISet<string> own, ISet<string> known)`:** `ContextLimits.Applies(operation.Contexts, context)` and the current rule (bound type in `own`; result element type in `own` or in no context). So an operation limited to A goes to A only if it names no entity type outside A; one limited to A that names a type of B, or whose bound and result types span A and B, goes to no context.
- **LMG025** keeps its id, severity, title and message format (`"'{0}' {1}, so it is not registered"`) and its two reasons for an operation without the marker. `AnalyzeBinding` changes:
  - Without the marker, the early return stays: any context that gets the operation silences it (unchanged).
  - With the marker, only the contexts it names count: the early return holds when one of them gets it (`Applies` and `BelongsTo`). A marker that names only contexts this project does not declare is left to LMG041 (no LMG025). Otherwise the reason is, in this order:
    - the bound type is not an entity of any named context: `is bound to '{bound}', which is not an entity of {contexts}, the {context|contexts} it is limited to`;
    - else the result element type is an entity of some declared context but of no named one: `returns '{result}', which is not an entity of {contexts}, the {context|contexts} it is limited to`;
    - else (bound and result are entities of different named contexts): the existing spanning reason, `is bound to '{bound}' and returns '{result}', entities of different marked contexts`.
  - `{contexts}` is the named contexts' simple names, in the order the marker lists them, joined by ` or `; "the context it is limited to" for one, "the contexts it is limited to" for several. The full message for one context: `"'ProductAnimals' returns 'Animal', which is not an entity of ShopContext, the context it is limited to, so it is not registered"`.
  - With the marker, an operation that one named context gets is not reported for another named context it does not fit (plan's call: as for hooks and LMG001, the marker is an error only when it matches nothing in the contexts it names).
- The emitter writes nothing for an operation LMG025 reports (as today).

- [ ] **Step 1: Failing tests.**
  - GT `OperationGeneratorTests` (ShopContext with `Product`, ZooContext with `Animal`, both with `Supplier`):
    - `An_operation_without_entity_types_goes_to_every_context` (unchanged behaviour, pinned).
    - `An_operation_limited_to_one_context_goes_there_only`: `PriceCount : IFunction<NoArgs, int>, IForContext<ShopContext>`: a `builder.Function<…>("PriceCount")` line in Shop's `BuildModel` only, and its typed method only in `ShopContextApi`.
    - `An_operation_over_a_shared_type_goes_to_both`: `IBoundFunction<Supplier, NoArgs, int>` in both files, with typed methods on `ApiCaller<ShopContext>` and `ApiCaller<ZooContext>`.
    - `An_operation_spanning_two_contexts_goes_to_neither` (generation pinned, as today), with and without `IForContext<ShopContext>`.
    - `An_operation_limited_to_a_context_whose_types_it_does_not_name_goes_to_neither`: `IBoundFunction<Animal, NoArgs, int>, IForContext<ShopContext>`.
  - GT `AnalyzerTests`, group "LMG025 and IForContext" (the existing LMG025 tests keep their expectations):
    - The spanning operation without the marker: exactly `"'ProductAnimals' is bound to 'Product' and returns 'Animal', entities of different marked contexts, so it is not registered"` (unchanged text, pinned here for two contexts).
    - The spanning operation with `IForContext<ShopContext>`: exactly `"'ProductAnimals' returns 'Animal', which is not an entity of ShopContext, the context it is limited to, so it is not registered"`.
    - `An_operation_limited_to_a_context_whose_entity_types_it_names_none_of`: `AnimalCount : IBoundFunction<Animal, NoArgs, int>, IForContext<ShopContext>`: exactly `"'AnimalCount' is bound to 'Animal', which is not an entity of ShopContext, the context it is limited to, so it is not registered"`. The unbound variant `IFunction<NoArgs, IQueryable<Animal>>, IForContext<ShopContext>` gets the `returns 'Animal'` reason.
    - Two named contexts: `IBoundFunction<Animal, NoArgs, int>, IForContext<ShopContext>, IForContext<StoreContext>` (a third context without `Animal`) gets `"… which is not an entity of ShopContext or StoreContext, the contexts it is limited to, …"`; `IBoundFunction<Product, NoArgs, int>, IForContext<ShopContext>, IForContext<ZooContext>` gets none (Shop gets it).
    - Over the shared `Supplier` with `IForContext<ZooContext>`: no LMG025.
    - A marker naming only an undeclared context: LMG041, no LMG025 (written in Task 6; here, with LMG041 not yet present, assert no LMG025).
    - With one context in the project: an operation bound to a type of no context gets LMG025 with the 0.1.0 reason (unchanged).
  - GT `EntityHierarchyTests`: `Each_context_has_its_name_entities_and_base_types` for the two-context source.
  - Run the three classes. Expect FAIL.
- [ ] **Step 2: Implement.**
- [ ] **Step 3: Run** the three classes and the whole Generators project. Expect PASS.
- [ ] **Step 4: Commit** `feat(generators): operations per context; LMG025 reports an operation outside the contexts it is limited to (#83)`.

### Task 6: LMG041, and LMG001, LMG009 and LMG038 for a limited hook

**Files:**
- Modify:
  - G `Analyzers/ContextDeclarationAnalyzer.cs` (from plan 1): LMG041, in its compilation-end action, which already holds the project's declarations. Its symbol action also collects every class whose own `Interfaces` (not `AllInterfaces`) names a core `IForContext<>`.
  - G `Analyzers/HookClassAnalyzer.cs:200-293` (`AnalyzeEntities`): for a hook with a non-empty `Contexts`, `isEntity`, `derivesFromEntity` and the base-type test use the union of the named contexts' `ContextEntities` (entity symbols, entity names, base types with `object`), not the project's.
  - G `Analyzers/DiagnosticDescriptors.cs` (LMG041), G `AnalyzerReleases.Unshipped.md`.
- Test: GT `AnalyzerTests.cs` (groups `// LMG041` and `// LMG001, LMG009 and LMG038 per context`).

**Interfaces:**
- **LMG041**, Error, title `IForContext names a context this project does not declare`, message `"'{0}' implements IForContext<{1}>, but this project does not declare '{1}'; declare it with [ApiContext] or [ApiContext<{1}>], or remove the marker"`. `customTags: CompilationEnd`. Reported at the class whose own `Interfaces` names `IForContext<{1}>`, once per such type argument, so a base class or an interface that carries the marker is reported once at its declaration, not again at every class that inherits it (as #79 settled for LMG015 and LMG016). Only in a project with at least one declaration (`ContextDeclarations.IsDeclaration`; plan's call: a hook library, which declares none, names contexts of the projects that reference it, as the design allows). A context declared but dropped (LMG042) counts as declared, so it gets one error, not two. A type argument is compared by symbol with the declared contexts.
- **LMG001, LMG009 and LMG038 for a limited hook** keep their messages:
  - LMG001: a hook with the marker whose type argument matches no entity, base type or derived type in any of the contexts it names, as the design's table says.
  - LMG038 (plan's call): a limited `IQuerySource<T>` whose `T` is not an exposed entity of any context it names gets LMG038, not LMG001, as a source on a non-entity does today: a source never applies through anything but the entity itself, and one rule speaks for sources.
  - LMG009 (plan's call): a limited step, wrapper, validator or authorizer on a type derived from an entity of a named context gets LMG009; derived types of other contexts' entities do not count.
  - A hook whose marker names only undeclared contexts gets LMG041, not LMG001, LMG009 or LMG038 (one cause, one diagnostic).

- [ ] **Step 1: Failing tests** (GT `AnalyzerTests`; two contexts unless said otherwise):
  - LMG041: `IForContext<OtherContext>` on a hook, a caller context class and an operation in a project that declares `ShopContext` only: three diagnostics with the exact message. The same classes in a project that declares nothing (a hook library): none. `IForContext<Contoso.Data.InventoryContext>` with the context declared by an API class (plan 1's form, in a referenced data library): none. A marker on an abstract base class and a subclass hook: one LMG041, at the base. A marker on an interface and a hook implementing it: one, at the interface. A marker naming a context of a referenced library that carries `[ApiContext]` there but is not declared by this project (as MT sees the Shop sample's `ShopContext` through Testing.Hosting): LMG041.
  - LMG001: `IValidate<Animal>, IForContext<ShopContext>` (Animal is Zoo's only): LMG001 with its existing message.
  - LMG038: `IQuerySource<Animal>, IForContext<ShopContext>`: LMG038, no LMG001.
  - LMG009: a derived type `Lion : Animal` (Animal exposed by Zoo), `IValidate<Lion>, IForContext<ZooContext>`: LMG009; `IValidate<Lion>, IForContext<ShopContext>`: LMG001, not LMG009.
  - A marker naming only `OtherContext` on `IValidate<Animal>`: LMG041 only.
  - The LMG025 test of Task 5 with an undeclared context now asserts LMG041.
  - Every existing single-context analyzer test passes unchanged.
  - Run the class. Expect FAIL.
- [ ] **Step 2: Implement.** Use `ContextLimits.Applies` for every per-context decision.
- [ ] **Step 3: Run** `AnalyzerTests` and the whole Generators project. Expect PASS.
- [ ] **Step 4: Commit** `feat(generators): LMG041, and LMG001, LMG009 and LMG038 for a hook limited to its contexts (#83)`.

### Task 7: LMG017, LMG020, LMG021 and LMG036 per context

**Files:**
- Modify:
  - G `Analyzers/CallerChainAnalyzer.cs:45-58`, `:143-155` (LMG017).
  - G `Analyzers/OperationAnalyzer.cs:122-136` (LMG020), `:261-282` (LMG021), `:145-170` (LMG031 already per context; it now takes the marker through `OperationIndex.Methods`).
  - G `Analyzers/HookClassAnalyzer.cs:258-263`, `:295-302` (LMG036 for local sources), from `:317` (`AnalyzeReferenced`, LMG036 with a listed source).
- Test: GT `AnalyzerTests.cs`, GT `ReferencedHooksTests.cs`.

**Interfaces:**
- **LMG017:** the required classes of a chain are those whose `Contexts` apply to the chain's context (`api.TypeArguments[0]` at `:116-120`), local and listed.
- **LMG020:** two operations collide only when some context gets both (`OperationIndex` knows, per context, which operations it gets). The message is unchanged.
- **LMG021:** an unbound operation's name is compared with the set names of the contexts that get the operation only. Unchanged message.
- **LMG036:** sources are grouped by (context, entity type) for every context that exposes the entity type and that the source applies to; a pair reported for two contexts is reported once per source, naming the sources once. Unchanged message.

- [ ] **Step 1: Failing tests** (GT `AnalyzerTests`; two contexts unless said otherwise):
  - LMG017: a required `TenantContext` with `IForContext<ShopContext>`; `zooApi.For(user).Query<Animal>().ToListAsync()` gets no LMG017, `shopApi.For(user).Query<Product>().ToListAsync()` gets it. Without the marker both get it (unchanged).
  - LMG020: `Total` (unbound, no entity types) with `IForContext<ShopContext>` and another `Total` with `IForContext<ZooContext>`: none. Without markers: LMG020 (both go to both contexts).
  - LMG021: an unbound operation `Animals` limited to Shop, where only Zoo has a set `Animals`: none. Without the marker: LMG021.
  - LMG036: two `IQuerySource<Supplier>`, one per context with the marker: none. Both limited to Shop: LMG036 at both. One without the marker and one limited to Zoo: LMG036 (they meet in Zoo).
  - GT `ReferencedHooksTests`: a listed source limited to Zoo and a local one without the marker in a project that declares Shop and Zoo: one LMG036 without location (they meet in Zoo), as the referenced case reports today.
  - Every existing single-context analyzer test passes unchanged.
  - Run both classes. Expect FAIL.
- [ ] **Step 2: Implement.** Use `ContextLimits.Applies` for every per-context decision.
- [ ] **Step 3: Run** both classes and the whole Generators project. Expect PASS.
- [ ] **Step 4: Commit** `feat(generators): LMG017, LMG020, LMG021 and LMG036 per context (#83)`.

### Task 8: Isolation in the two-context host

**Files:**
- Modify: MT `Model/Shared.cs`, `Model/Store.cs`, `Model/Purchasing.cs` (new classes below), MT `TwoContextHost.cs` (a buyer header in the purchasing values callback).
- Test: MT `IsolationTests.cs`.

**Model additions:**
- `public sealed record Buyer(string Name)`, `public sealed class CurrentBuyer { string? Name }`, `public sealed class BuyerContext(CurrentBuyer current) : ICallerContext<Buyer>, IForContext<PurchasingContext>` (required), all in `Model/Shared.cs`. The host's default purchasing values callback adds a `Buyer` from an `X-Buyer` header when present; the store's never does.
- `public sealed class PurchasingSupplierAudit : IAfterUpdate<Supplier>, IForContext<PurchasingContext>` that appends `"purchasing:{supplier.Id}"` to a singleton `AuditTrail` (a `ConcurrentQueue<string>` registered by the host).
- `public sealed class SupplierCodeCheck : IValidate<Supplier>` (no marker) that refuses a blank `Code` with `"A supplier needs a code."`.
- `public sealed class StoreTotal : IFunction<NoArgs, int>, IForContext<StoreContext>` (new), and `public sealed class SupplierAverage : IFunction<NoArgs, int>` (unmarked, so in both contexts) with `public sealed class SupplierAverageAuthorizer : IAuthorize<SupplierAverage>, IForContext<StoreContext>` that allows every caller. `SupplierCount` of Task 2 stays unmarked and without an authorizer, so Task 2's test keeps its two lines.

- [ ] **Step 1: Failing tests** (MT `IsolationTests`):
  - `A_required_caller_context_for_purchasing_does_not_block_the_store`: `GET /store/odata/Suppliers` without `X-Buyer` answers `200`; `{ suppliers { nodes { id } } }` at `/store/graphql` answers without errors; `IApi<StoreContext>.For(user).For(new Tenant(1)).Query<Supplier>()` succeeds.
  - `Purchasing_still_requires_its_buyer`: without a buyer, `GET /purchasing/odata/Suppliers` answers `500` and the GraphQL query `INTERNAL`, as the existing required-caller tests pin the adapters' answers; in process, `IApi<PurchasingContext>.For(user).For(new Tenant(1)).Query<Supplier>().ToListAsync()` throws `InvalidOperationException` with exactly `"Required caller context classes were not applied: LittleMonkeyGene.MultiContext.Tests.Shared.BuyerContext (pass Buyer)."` (`OperationRunner.cs:224-234`). With `X-Buyer` and `.For(new Buyer("b"))` all three succeed.
  - `A_value_for_a_class_limited_to_the_other_context_is_refused`: `IApi<StoreContext>.For(user).For(new Tenant(1)).With(new Buyer("b")).Query<Supplier>().ToListAsync()` throws `InvalidOperationException` with exactly `"No caller context class is registered for LittleMonkeyGene.MultiContext.Tests.Shared.Buyer, so the value passed with With would be ignored."` (`OperationRunner.cs:214-218`). A host started with a store values callback that also adds the buyer (`storeValues: (http, v) => { v.Add(new Tenant(1)); v.With(new Buyer("b")); }`, the shape a callback shared by both contexts takes) answers `GET /store/odata/Suppliers` with `500` and logs the same exception; the default host (each callback adds only its own context's values) answers `200`. `PurchasingContextApi` has an `Add(this CallerValues<PurchasingContext>, Buyer)` overload and `StoreContextApi` none (by reflection).
  - `A_hook_limited_to_purchasing_does_not_run_for_store_writes_of_the_shared_type`: `PATCH /store/odata/Suppliers(1)` leaves `AuditTrail` empty; `PATCH /purchasing/odata/Suppliers(1)` adds `purchasing:1`; the in-process updates do the same.
  - `A_hook_without_the_marker_runs_for_both`: a blank `Code` is refused with `"A supplier needs a code."` through both contexts, over OData, GraphQL and in process.
  - `An_operation_limited_to_the_store_is_not_served_by_purchasing`: `GET /store/odata/StoreTotal()` answers; `GET /purchasing/odata/StoreTotal()` answers `404`; the GraphQL root field exists on the store schema only; `ApiCaller<StoreContext>` has the typed method and `ApiCaller<PurchasingContext>` does not (by reflection on `PurchasingContextApi`).
  - `An_operation_authorizer_limited_to_the_store_leaves_purchasing_unauthorized`: on startup, event 3 is logged for `SupplierAverage` of `PurchasingContext` only (`"Operation SupplierAverage of PurchasingContext has no IAuthorize<SupplierAverage>; it is allowed to every caller the bound type allows."`), and no event 3 names `SupplierAverage` of `StoreContext`. Task 2's `SupplierCount` lines are unaffected.
  - Run: `dotnet test --project tests/LittleMonkeyGene.MultiContext.Tests --filter-class "*IsolationTests"`. Expect FAIL before the model additions compile in; PASS after.
- [ ] **Step 2: Run** MT whole, both containers. Expect PASS.
- [ ] **Step 3: Commit** `test: caller contexts, hooks and operations limited to one of two contexts (#83)`.

### Task 9: Two contexts on two databases

**Files:**
- Test: MT `RealDatabaseTests.cs`, MT `TwoContextHost.cs` (an option for the purchasing database).

**Design of the test (plan's call):** the store runs on `TestDatabase.CreateAsync()`, the provider of the run (SQLite in the `build` job, SQL Server and PostgreSQL in `test-provider`); purchasing always runs on its own in-memory SQLite connection (`new SqliteConnection("Data Source=:memory:")`, kept open for the host's life). So the PostgreSQL run is the design's "SQLite plus PostgreSQL", the SQL Server run covers SQLite plus SQL Server, and the SQLite run two SQLite databases. A `DbTransactionInterceptor` per context records `(context, event)` for `TransactionStarted`, `TransactionCommitted` and `TransactionRolledBack` into a shared list.

- [ ] **Step 1: Failing tests** (MT `RealDatabaseTests`):
  - `Each_context_commits_its_writes_in_its_own_transaction`: insert a supplier through `IApi<StoreContext>` and one through `IApi<PurchasingContext>`; the recorder holds `store: started, committed` and `purchasing: started, committed`, never one transaction for both, and each database holds only its own new row (read with a raw `DbContext` of each).
  - `A_failing_write_in_one_context_leaves_the_other_committed`: a purchasing insert commits; then a store insert whose `SupplierCodeCheck` passes but which an after-insert step rejects (a test-only `IAfterInsert<Supplier>, IForContext<StoreContext>` that rejects when `Name == "boom"`, with the hook result the pipeline rolls back on) rolls back: the recorder shows `store: rolled back`, the store database has no row, the purchasing row is still there.
  - `Both_contexts_serve_OData_on_their_databases`: `GET /store/odata/Suppliers/$count` and `GET /purchasing/odata/Suppliers/$count` answer their own counts after one insert into each.
  - Run locally on SQLite: `dotnet test --project tests/LittleMonkeyGene.MultiContext.Tests --filter-class "*RealDatabaseTests"`. With Podman or Docker, also with `LMG_TEST_PROVIDER=postgres` and `LMG_TEST_PROVIDER=sqlserver` (Testcontainers starts the server; see the README section "Running the tests against SQL Server and PostgreSQL"). Expect PASS on all three. Any provider skip follows `tests/LittleMonkeyGene.Testing/SkipReasons.cs`.
- [ ] **Step 2: Commit** `test: two contexts on two databases commit in their own transactions (#83)`.

### Task 10: The CI total and the pull request

**Files:**
- Modify: `.github/workflows/ci.yml:190-200` (as plan 1 left it).

- [ ] **Step 1: Full run.** `dotnet build -c Release` (0 warnings), `dotnet test -c Release --no-build --results-directory TestResults`. Note the total. Every test passes. The new MT module needs no workflow change: `dotnet test` from the root runs every module of the solution in both jobs. Plan 1's package check still passes (MT sets `IsPackable false`).
- [ ] **Step 2: CI total.** Set the comment's total and `--minimum-expected-tests` (total − 10).
- [ ] **Step 3: Commit** `ci: raise the test floor for multiple contexts, part 2 (#83)`.
- [ ] **Step 4: Pull request** from `feature/multiple-contexts-2-isolation` to `main`, titled `Multiple contexts 2: isolation between contexts, IForContext and LMG041 (#83)`. The body lists the tasks, the conflicts, the calls and the hand-over to plan 3, and ends with `🤖 Generated with [Claude Code](https://claude.com/claude-code)`.

---

## Hand-over to plan 3

Behaviour this plan builds that the guides must state:
- In process, a value whose caller context class is limited to another context throws `"No caller context class is registered for {type}, so the value passed with With would be ignored."`; a values callback shared by two contexts must pass each context only its own values (hooks guide, "Caller contexts").
- A required caller context class is required per context; a missing one throws in process (`"Required caller context classes were not applied: …"`) and answers `500`/`INTERNAL` over the adapters.
- The new texts of events 3, 7, 100, 105, 200 and 205, and event 8; a listed class that is both hook and caller context class and limited elsewhere logs events 6 and 8.
- LMG025's reasons for a limited operation, and that an operation spanning two contexts stays LMG025; there is no LMG040.
- LMG041 at the class that names the marker, only in a project with a declaration; LMG038 for a limited query source on a type its contexts lack; LMG009 per named context.
- An operation's authorizers follow `IForContext` like other hooks.

## Calls made in this plan

1. **A self-contained host project (`tests/LittleMonkeyGene.MultiContext.Tests`) with `StoreContext` and `PurchasingContext`,** not the Shop sample: the marker's tests need both contexts in one compilation, and the sample stays a one-context getting-started application.
2. **Each context of the host gets its own database from the start,** so that no test can pass by accident through a shared table.
3. **`ContextLimits.Applies` is the one rule** for the emitter and every analyzer, as `OperationEmitter.BelongsTo` already is for operations.
4. **`Contexts` holds fully qualified names,** compared like every other type name in the generator's models, so the models stay equatable and cached; a listed class's context argument that is another type here becomes a name no context has, so identity decides, not the string.
5. **An operation limited by the marker goes only to a named context whose entity types it names.** One that names another context's type, or spans two, goes nowhere and gets LMG025 with a reason that names the contexts it is limited to; without the marker, LMG025 keeps its 0.1.0 reasons. No LMG040 (owner, 2026-12-28).
6. **LMG025 for a limited operation fires only when no named context gets it,** mirroring LMG001 for a limited hook.
7. **LMG041 fires only in a project that declares a context,** at the class whose own `Interfaces` names the marker, and lives in plan 1's `ContextDeclarationAnalyzer`, which owns the project's declarations. A hook library names contexts freely.
8. **A marker naming only undeclared contexts gets LMG041, not LMG001, LMG009, LMG025 or LMG038.** One cause, one diagnostic.
9. **A limited query source on a type its contexts lack is LMG038, and LMG009 is decided per named context.** The rules keep their meaning; only the set of entities they compare with narrows.
10. **Event 8 for an unused referenced caller context class;** event 6's text stays for hooks. A `LoggerMessage` id carries one message. A listed class with both roles logs both.
11. **Events 3 and 7 name the context as `ContextType.Name`, falling back to "the context"** for a hand-built test model without a context; the adapters' events 100, 105, 200 and 205 name it as `typeof(TContext).Name`. The logger categories stay.
12. **An operation's authorizers follow the marker,** like every other hook.
13. **`IForContext` lives in C `Configuration/`,** beside `IConfigureApi`.
14. **The real-database test puts purchasing on SQLite always and the store on the run's provider,** which gives SQLite plus PostgreSQL (and SQLite plus SQL Server) in CI without a new matrix entry.
15. **No warning for a required caller context class without the marker in a multi-context project,** as the design proposes: applying everywhere fails closed, which is safe.
16. **No rule for `IForContext` on a class that is neither hook, caller context class nor operation;** the marker is harmless there.
