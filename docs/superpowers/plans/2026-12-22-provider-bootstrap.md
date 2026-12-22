# Provider Bootstrap Implementation Plan (issue #43, with #45)

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Three things are each decided once, in Core:
- what a host reads from its database context at startup: the validated EF model and the provider name;
- the code behind the nested-collection provider policy (the settings themselves stay on each adapter's options, per endpoint and per schema);
- which properties a replace touches. Deciding this once fixes #45, where an OData `PUT` on an entity with an alternate key always fails.

**Architecture:**
- **`ContextBootstrap<TContext>`** is a new internal Core singleton (folder `Validation`), one per context. It:
  - reads the EF `IModel` and `Database.ProviderName` once, from a database context it creates the way the adapters do today (the factory if registered, else a scoped `TContext`, in a fresh scope);
  - runs `ApiModelValidator.Validate` once and caches the outcome, a failure included;

  `AddInProcessApi` registers it (the generated `Add{Context}Api` calls `AddInProcessApi`), and so do `AddOData` and `AddGraphQLApi`, with `TryAdd`. Its users are both adapter services, `OperationRunner` (instead of `ApiModel.EntityModel`) and the generated `Validate{Context}Api`.
- **The provider policy stays per endpoint and per schema** (owner decision D1). `ODataOptions` (per `MapOData` call) and `GraphQLOptions` (per context schema) keep `LimitNestedCollectionsInDatabase` and `LateralJoinProviders`, unchanged. What moves to Core is the duplicated logic behind them: an internal `NestedCollectionPolicy` with the default provider set, the blank-entry check and the decision. Each adapter keeps its own meaning of the decided bool and its own log line.
- **`WriteRules.IsReplaced(IProperty)`** is the one rule for "a replace sets this property". Core `ReplaceOperation` uses it, and so does a new `ExposedProperty.CanReplace`. OData's `PUT` resets and reads only properties with `CanReplace`, so an alternate key keeps its value.

**Tech Stack:** .NET 11, EF Core, ASP.NET Core, Microsoft.OData.Core 9.1, Hot Chocolate 16.8.2, Roslyn incremental generator, xUnit v3 on Microsoft.Testing.Platform, AwesomeAssertions.

**Spec:** GitHub issues #43 and #45 (`gh issue view 43 -R NocoreNL/little-monkey-gene`, `gh issue view 45 …`). Exploration at main f837b5c corrected #43 as follows:
- **Validation runs in three places, not two:** both adapters and the generated `Validate{Context}Api`. A fourth, partial check is `ApiModel.ThrowIfHiddenMembersInvalid`, which this plan leaves alone because it runs per in-process operation on that operation's model.
- **The validator's warnings are not logged twice.** `ApiModel.TryClaimStartupLog` already logs them once per process. What a both-adapter host does twice is:
  - create a startup context and walk the EF model;
  - log the provider-policy line.

  The protocol-specific exposure warnings (OData event 100, GraphQL event 200) are also logged once per adapter. They are out of scope here (decision D4).
- **The decision code is identical in both adapters, but the decided bool means different things.** OData: only collections needing APPLY are windowed in memory. GraphQL: no SQL limit at all. Both meanings stay.

Conventions:
- "C" means `src/LittleMonkeyGene.Core/`, "O" means `src/LittleMonkeyGene.OData/` and "G" means `src/LittleMonkeyGene.GraphQL/`.
- "CT", "OT", "GT" and "GenT" are the matching test projects under `tests/`.
- Line numbers are approximate; the code is the authority.
- The API reference under `docs/api/api-reference` is generated from XML docs and is not tracked.
- An independent review checked this plan against the code before execution (two probes on EF Core 11.0.1 included). Its corrections are folded in.

### Owner decisions (to confirm before execution)

- **D1 (decided). The provider policy stays an adapter setting, per endpoint and per schema.** The owner wants it set per `MapOData` endpoint and per GraphQL schema, as today, so the public options do not change. Only the duplicated code behind them moves to Core.
- **D2 (follows from D1). The log lines stay as they are:** OData event 105 per endpoint and GraphQL event 205 per schema, in their own categories and with today's texts. They describe settings that can differ, so they are not duplicates. They share Core's formatting of the arguments.
- **D3. #45 is fixed here.** A `PUT` keeps an alternate key's database value. An alternate key sent in a `PUT` body is **ignored**, as OData 4.01 §11.4.3 has the service ignore the primary key in an update body, so a body read and sent back verbatim works.
  - A `PATCH` that sends an alternate key is still refused "it is part of the key", as today (#45 calls that refusal intended).
  - **This is a deliberate asymmetry.** §11.4.3 has the service ignore non-updatable properties in any update, PATCH included. `$metadata` does not mark the alternate key immutable, so a client cannot see that a PUT ignores it. The other consistent choice, ignoring it in PATCH too, would change `PatchTests.Alternate_key_in_the_body_is_refused_as_part_of_the_key` and GraphQL parity.
  - Alternative: refuse a `PUT` body that sends it. That is simpler to explain, but a read body sent back verbatim then fails.
- **D4. The exposure warnings stay once per adapter.** OData event 100 and GraphQL event 200 come from protocol-specific rules, and each adapter's log category names the protocol. Deduplicating them would need a protocol-neutral warning list, which is #53-sized work for little gain.

## Global Constraints

- **No settings on the service collection.** The owner never wants settings configured on `builder.Services` directly; every setting stays on the options of the call it belongs to (`MapOData(configure:)`, `Add{Context}GraphQL(o => …)`).
- **The public API gains one member,** an `[EditorBrowsable(Never)]` entry point the generated code calls (`ApiStartup.Validate<TContext>(IServiceProvider)`, Task 1). `ODataOptions` and `GraphQLOptions` do not change.

  Everything else is internal.
- **Startup behaviour stays.**
  - A host whose model does not match the EF model still fails to start with the same `ApiModelValidationException` text.
  - `AddOData` or `AddGraphQLApi` without the table still fails with the "*Add*Api()*" message. The bootstrap is resolved **after** the sets lambda in each service factory.
  - Validator warnings are still logged once per process, in category `LittleMonkeyGene` with events 3, 6 and 7.
  - A failed build is cached: every later await rethrows.
  - The startup scope and a factory-made context are still disposed asynchronously. A scope that holds an `IAsyncDisposable`-only service must not make the host fail to start. The bootstrap is synchronous, so it uses `CreateAsyncScope()` and `DisposeAsync().AsTask().GetAwaiter().GetResult()`, for the scope and for a factory context alike.
- **Every HTTP error message and status stays verbatim,** apart from the ones these changes name:
  - #45: `PUT` on an alternate-key entity now succeeds.
- **Core folder layers.**
  - `ContextBootstrap<TContext>` lives in `Validation` (layer 12).
  - `NestedCollectionPolicy` lives in `Configuration` (layer 1).
  - `ApiStartup` lives in `InProcess` (layer 13).
  - No new upward edge, and `KnownUpwardEdges` (in `CoreFolderDependencyTests.cs`) gains no cause. All new edges are downward (InProcess → Validation; Validation → Model, Diagnostics, Configuration, root), and no cause disappears, so no architecture-test change is expected.
- **Trimming and AOT.**
  - Every generic over `TContext` that creates contexts carries `[DynamicallyAccessedMembers(Trimming.ContextMembers)]`.
  - No reflection, `MakeGenericType` or `Activator`.
  - CI's trimmed and AOT publish of the Shop sample must stay warning-free.
- **Build rules.** Warnings are errors and StyleCop applies. Every new member gets XML docs. One type per file.
- **Tests and commits.**
  - Tests use AwesomeAssertions.
  - Commits end with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
  - CI `--minimum-expected-tests` is the solution total minus 10, and the comment above it (`.github/workflows/ci.yml` ~190-200) names the total. At plan time the total is 3464 and the floor 3454. Only Task 5 changes them; every earlier task reports its net test delta.

## Review Focus

1. **A both-adapter host whose model is invalid.** Both hosted services await the same cached failure. The host must fail with `ApiModelValidationException`, not an `AggregateException` or a wrapped Hot Chocolate error. GraphQL's startup is registered before `AddGraphQLServer` for this reason; keep that order. Task 2 pins it.
2. **Factory-only hosts and `Validate{Context}Api`.** Today the generated check resolves only a scoped `TContext`. `AddDbContextFactory` registers the context as scoped too, so only a host with a **hand-written** `IDbContextFactory<TContext>` and no scoped context fails today. After Task 1 it validates. Task 1 pins it.
3. **A context that needs caller state to be created.** The bootstrap's context comes from a fresh scope with no caller context applied, as today. Nothing may start creating the bootstrap's context inside a request scope. `ShopFactory`'s scoped-factory variant covers this; Task 2 runs it.
4. **`PUT` round trip on an alternate-key entity.** Sales `Customer` has only `Id` and `Name` (the alternate key) and no token. GET it and PUT the body back unchanged: expect 204 and `Name` unchanged. Also: PUT with a different `Name` gives 204 with the database value kept (D3). Task 4 pins both.
5. **Two endpoints with different policies.** Two `MapOData` calls of one context, one forcing `LimitNestedCollectionsInDatabase = false` and one leaving the default, each decide and log their own policy. Task 3 pins it.

---

### Task 1: `ContextBootstrap<TContext>` in Core; in-process users and the generated check

**Files:**
- Create:
  - C `Validation/ContextBootstrap{TContext}.cs`
  - C `InProcess/ApiStartup.cs` (public static, `[EditorBrowsable(EditorBrowsableState.Never)]`, "Generated code calls this")
  - CT `Validation/ContextBootstrapTests.cs`
- Modify:
  - C `InProcess/InProcessApiServiceCollectionExtensions.cs`, which `TryAdd`s the bootstrap
  - C `InProcess/OperationRunner.cs`, and C `Model/ApiModel.cs`, removing `EntityModel`. No runner constructor and no `RequestCallers.Create` call changes.
  - CT `InProcessUpdateDeleteTests.cs` ~286-300 (`Request_callers_share_the_model_read_for_tokens` reads `ApiModel.EntityModel`)
  - `src/LittleMonkeyGene.Generators/Emitter.cs` (the `Validate{Context}Api` body and its XML doc)
  - GenT `EmitterSnapshotTests.cs` (the pinned `ShopContextApi.g.cs`)

**Interfaces (produced):**
```csharp
internal sealed class ContextBootstrap<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext> where TContext : DbContext
{
    internal ContextBootstrap(IServiceScopeFactory scopes, ApiModel model, ILoggerFactory? loggers);
    internal IModel EntityModel { get; }        // read once, not validated
    internal string? ProviderName { get; }      // read with EntityModel, from the same context
    internal IModel ValidatedModel { get; }     // EntityModel after ApiModelValidator.Validate(model, EntityModel, logger) ran once; a failure is cached and rethrown
    internal static void TryAdd(IServiceCollection services);  // TryAddSingleton(sp => new ContextBootstrap<TContext>(GetRequiredService<IServiceScopeFactory>(), GetRequiredService<ApiModel>(), GetService<ILoggerFactory>()))
}
public static class ApiStartup
{
    public static void Validate<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(IServiceProvider services) where TContext : DbContext;
    // services.GetRequiredService<ContextBootstrap<TContext>>().ValidatedModel, discarding the value
}
```
- The read and the validation use `Lazy<T>` with `ExecutionAndPublication`. Both are synchronous: `CreateAsyncScope()`, `factory.CreateDbContext()` or the scoped `TContext`, and a blocking `DisposeAsync()` for the context and the scope (Global Constraints). The logger is `loggers?.CreateLogger(Log.Category)`.
- `ApiStartup.Validate` uses `GetService<ContextBootstrap<TContext>>() ?? new ContextBootstrap<TContext>(GetRequiredService<IServiceScopeFactory>(), GetRequiredService<ApiModel>(), GetService<ILoggerFactory>())`, so a host that registers `BuildModel()` by hand without `AddInProcessApi` still validates.

- [ ] **Step 1: `ContextBootstrapTests` (failing first).**
  - `Reads_the_model_once_from_the_factory`: register a counting `IDbContextFactory<ShopContext>` wrapper. Read `EntityModel`, `ProviderName` and `ValidatedModel` twice each. Expect one `CreateDbContext` call, and `ProviderName` `"Microsoft.EntityFrameworkCore.Sqlite"`. Build the context model-only on `UseSqlite("DataSource=:memory:")` (the `GaugeContext` pattern in `ExposedModelTests`), so the name does not depend on `LMG_TEST_PROVIDER`.
  - `Reads_the_model_from_a_scoped_context_without_a_factory`.
  - `Validation_failure_is_cached`: a model registering a navigation the EF model lacks (as the OData `StartupValidationTests` does). Two reads of `ValidatedModel` throw the **same** (`BeSameAs`) `ApiModelValidationException` instance with `*is not a navigation in the model.*`.
  - `Validation_logs_once`: a model with an unused referenced hook (as in `ApiModelValidatorTests.Unused_referenced_hook_is_logged_once`). Two bootstraps share one `ApiModel`; read `ValidatedModel` on each and expect a single event 6.
  - `EntityModel_does_not_validate`: the invalid model's `EntityModel` reads without throwing. The in-process `TokenOf` keeps today's behaviour.
- [ ] **Step 2: Implement `ContextBootstrap<TContext>`,** and `TryAdd` it in `AddInProcessApi` before the `IApi<TContext>` registration.
- [ ] **Step 3: `OperationRunner.EntityModel`** reads the bootstrap's `EntityModel`.
  - The runner resolves the bootstrap **lazily**, on the first `EntityModel` read: a private field, filled by opening `using var scope = _source.ScopeFactory.CreateScope()` and calling `GetRequiredService<ContextBootstrap<TContext>>()` (a singleton resolves from any scope). Constructors, `RequestCallers.Create` and its 11 Core-test callers, and `TransactionProtocolTests` (whose provider has no `AddInProcessApi`) stay as they are; only `TokenOf` needs the registration.
  - Delete `ReadEntityModel` and `ApiModel.EntityModel`.
  - Rewrite `Request_callers_share_the_model_read_for_tokens` to assert that both callers' tokens come from `provider.GetRequiredService<ContextBootstrap<LedgerContext>>().EntityModel`, the same instance.
  - Keep the `EntityModel` XML doc's "no caller context class is applied" sentence.
- [ ] **Step 4: Generated `Validate{Context}Api`.**
  - Its body becomes `{{SourceText.Core}}.ApiStartup.Validate<{{context.Type}}>(services);` in the emitter's own idiom. It has no `ThrowIfNull` today; add `ArgumentNullException.ThrowIfNull(services)`.
  - Its XML doc says the check uses the context factory when one is registered and runs once per application; a later call rethrows the first failure.
  - Update the `EmitterSnapshotTests` expected text, and the `Contains` checks in `ApiGeneratorTests` if they quote the body.
  - Add CT or EndToEnd test `Validate_api_uses_the_factory_when_only_a_factory_is_registered`: a host with a **hand-written** `IDbContextFactory<ShopContext>` singleton (`AddDbContextFactory` also registers the context as scoped, so it cannot show the difference) and no scoped `ShopContext`. `ValidateShopContextApi()` does not throw; today it does.
- [ ] **Step 5: Run.** Run `dotnet test --project tests/LittleMonkeyGene.Core.Tests`, `--project tests/LittleMonkeyGene.Generators.Tests` and `--project tests/LittleMonkeyGene.EndToEnd.Tests`; expect all to pass, including `ReferencedHooksTests` ("a second check logs nothing again") and `CoreFolderDependencyTests`.
- [ ] **Step 6: Commit** with `core: one bootstrap per context reads and validates the model once`.

---

### Task 2: Both adapters build from the bootstrap

**Files:**
- Modify:
  - O `Http/ODataService.cs` and O `ODataServiceCollectionExtensions.cs`
  - G `Execution/GraphQLService{TContext}.cs` and G `GraphQLApiServiceCollectionExtensions.cs`
  - O `Edm/ODataSchema.cs`: `ProviderName` stays, now set from `bootstrap.ProviderName`
- Test:
  - GT `Http/BootstrapTests.cs`. GT already hosts the Shop sample with both adapters (`ShopFactory`).

**Interfaces:**
- Consumes `ContextBootstrap<TContext>.ValidatedModel`, `.ProviderName` and `.TryAdd` from Task 1.
- Both services take a `ContextBootstrap<TContext>` constructor parameter instead of `IServiceScopeFactory`, if that is the factory's only use; keep it if anything else uses it.
- `BuildSchemaAsync` and the context acquisition are gone. `Build()` reads `bootstrap.ValidatedModel` and builds from it, with `bootstrap.ProviderName` where it used `context.Database.ProviderName` (OData's `schema.ProviderName`, GraphQL's `providerName` argument).
- The field stays a `Lazy<Task<…>>`, and its factory is an `async` lambda around `Build()`, so a validation failure faults the cached task rather than throwing synchronously from `GetSchemaAsync()`.
- Keep `GetSchemaAsync()`'s signature, so `ODataSchemaStartup`, `GraphQLSchemaStartup`, `GraphQLTypeModule` and `ODataRequestHandler` do not change.
- `AddOData` and `AddGraphQLApi` call `ContextBootstrap<TContext>.TryAdd(services)` before their idempotency check returns. The service factory resolves the bootstrap after the sets lambda (Global Constraints).

- [ ] **Step 1: `BootstrapTests` (failing first).**
  - `Host_with_both_adapters_creates_one_startup_context` (fails first): the Shop sample through `ShopFactory.StartAsync(services: …)`, with a counting `IDbContextFactory<ShopContext>` registered **scoped** (like `ShopFactory`'s own `contextFactory` variant, ~:154; scope validation is on), its counter in a singleton. After the host starts, before any request, expect exactly one `CreateDbContext`. Today it is 2.
  - Two pins, which already pass today:
    - `Host_with_both_adapters_fails_with_the_validation_exception`: `ShopFactory` with `services: s => { s.RemoveAll<ApiModel>(); s.AddSingleton(invalidModel); }`. GT cannot see OData's internal `AddOData<T>(entries)` overload. Start throws `ApiModelValidationException` `*is not a navigation in the model.*`.
    - `Host_with_both_adapters_logs_the_validator_warnings_once`: the Shop sample's event-3 warnings appear once each in category `LittleMonkeyGene` (texts as in `SampleOperationTests` ~200-225).
- [ ] **Step 2: Implement both services and registrations.**
  - Keep the comment that the context the schema is built from comes from the same registration as the operations' contexts.
  - Update the `AddOData` and `AddGraphQLApi` XML docs where they describe what startup reads.
- [ ] **Step 3: Run.** Run `dotnet test --project tests/LittleMonkeyGene.OData.Tests` and `--project tests/LittleMonkeyGene.GraphQL.Tests`; expect all to pass, both `StartupValidationTests` files included unchanged.
- [ ] **Step 4: Commit** with `odata, graphql: both adapters build from the context's one bootstrap`.

---

### Task 3: One provider-policy implementation behind both adapters' options (no behaviour change)

**Files:**
- Create: C `Configuration/NestedCollectionPolicy.cs` (internal static) and CT `Configuration/NestedCollectionPolicyTests.cs`
- Modify:
  - O `Http/ODataOptions.cs` (default set and `Validate`'s first check delegate), O `Query/ExpandTranslator.cs` (remove `LimitsInDatabase`/`IsLateralJoinProvider`; callers use the policy), O `Http/ReadHandler.cs`, O `Http/ODataRequestHandler.cs` (`LogLimiting` builds its arguments with the policy)
  - G `GraphQLOptions.cs` (same as OData), G `Schema/GraphQLSchemaModel.cs` (remove the two functions; `Build` keeps its `providerName` parameter and uses the policy)
  - Tests: OT `Http/ExpandProviderTests.cs` (the 8-row unit theory and the default-set test move to Core), GT `SchemaModelTests.cs` (the 9-row unit theory, `Added_…`/`Removed_…` move to Core; the log-text and blank-provider tests stay, since they test the adapter)

**Interfaces (produced):**
```csharp
internal static class NestedCollectionPolicy
{
    internal static ISet<string> DefaultLateralJoinProviders();  // new HashSet<string>(StringComparer.Ordinal) { SqlServer, Npgsql } — today's names
    internal static void ThrowIfBlank(ISet<string> providers, string optionsName);
    // ArgumentException($"An entry of {optionsName}.LateralJoinProviders is null or blank; name each provider as DbContext.Database.ProviderName gives it.", "LateralJoinProviders")
    internal static bool LimitsInDatabase(bool? option, ISet<string> providers, string? providerName);  // option ?? (providerName is not null && providers.Contains(providerName))
    internal static (string Provider, string Listed, string Option) Describe(bool? option, ISet<string> providers, string? providerName);
    // ("unknown" when null, "is in" | "is not in", option?.ToString() ?? "default") — the arguments of events 105 and 205
}
```
- The options' public properties, their XML docs, their messages (`ODataOptions` / `GraphQLOptions` in the blank-entry text) and the two log events stay exactly as today.
- OData keeps its per-request decision from `request.Options` and the schema's provider name; GraphQL keeps deciding once at schema build. Only the provider name's source changes (the bootstrap, Task 2).

- [ ] **Step 1: `NestedCollectionPolicyTests` (failing first).** Merge OT's 8 rows and GT's 9 rows into one theory `Limiting_follows_the_option_then_the_lateral_join_providers` (drop duplicates); `Added_provider_is_listed`, `Removed_provider_is_not_listed`; `Defaults_are_sql_server_and_postgresql`; `Blank_entry_is_refused_naming_the_options` (null/""/" ", exact message with `ODataOptions`, `ParamName`); `Describe_gives_the_log_arguments` (null provider → "unknown", "is not in", "default").
- [ ] **Step 2: Implement** the policy, and make both options and both decision sites use it. Delete the moved unit tests from OT/GT; keep `ExpandProviderTests`' host and log tests, `SkeletonTests`' blank-provider theory, `SchemaModelTests.Warnings_are_logged`, its log-text theory (now calling `Build`), the blank-provider test and `Options_have_the_documented_defaults` as they are.
- [ ] **Step 3: Pin two endpoints (Review Focus 5).** OT `Two_endpoints_decide_their_own_policy`: `SalesHost` with a second `MapOData` of the same context under another prefix, one with `LimitNestedCollectionsInDatabase = false`, one default; after one request to each, two event-105 lines with their own `Option` (`False` and `default`). If `SalesHost` cannot map a second endpoint, extend it with an optional second prefix and configure callback.
- [ ] **Step 4: Run** Core, OData and GraphQL tests; expect all to pass. Also run `LMG_TEST_PROVIDER=sqlserver` for `ExpandProviderTests`, `ProviderHostTests` and `NestingTests`.
- [ ] **Step 5: Commit** with `core: the nested-collection policy behind both adapters' options is written once`.

---

### Task 4: One rule for what a replace touches; OData `PUT` keeps alternate keys (#45, D3)

**Files:**
- Modify:
  - C `Writes/WriteRules.cs`, C `Pipeline/ReplaceOperation{T}.cs` and C `Exposure/ExposedProperty.cs`
  - O `Edm/ODataSchema.cs` (`UpdatableProperties` → `ReplacedProperties`, plus `CanReplace(set, name)`), O `Http/UpdateHandler.cs` and O `Http/ResourceReader.cs`
  - `docs/api/guides/odata.mdx` :322 and :378-395, and `docs/api/guides/in-process-api.mdx` :136 if its wording changes
- Test:
  - OT `Http/PutTests.cs`, with Sales-model facts. `Customer` has only `Id` and `Name`; `Name` is the alternate key (`Models/Sales.cs` ~225), `Customers` is exposed, and there is no token. The model does not change.
  - CT `ExposedModelTests.cs` (its `GaugeContext` already has a primary key, the alternate key `Code`, a token, `OnAdd`/`OnUpdate`/`OnAddOrUpdate` properties, and `Pinned`, computed SQL with `ValueGeneratedNever`)

**Interfaces:**
- `internal static bool WriteRules.IsReplaced(IProperty property)` returns `UpdateRefusal(property) is null && !IsSetByServer(property)`. Doc: "the one rule for which properties a replace sets; every other property keeps the value the database holds".
- `ExposedProperty<TProperty>.CanReplace` is a computed member, not a positional parameter: `CanUpdate && WriteRules.IsReplaced(Property)`. Its doc says an alternate key is updatable (PATCH refuses it) but not replaced.
- `ReplaceOperation.Copy` uses `WriteRules.IsReplaced(property)` in place of `UpdateRefusal(property) is null`. The only behaviour change is that a computed-SQL column whose `ValueGenerated` was reset to `Never` keeps its database value.
- `ResourceReader.ReadValuesAsync` takes a write kind instead of `bool update`.
  - Use an internal enum `BodyWrite { Insert, Update, Replace }` in O `Http/BodyWrite.cs`, one type per file.
  - `IsIgnored` uses `CanInsert`, `CanUpdate` or `CanReplace` for the three kinds.
  - `UpdateHandler` passes `Replace` when `replace` is true, `InsertHandler` (~:50) passes `Insert`, and `AddDefaults` iterates `ReplacedProperties`.
  - `ResourceReader.ReadResourceAsync` (~:133-135) uses the flag for the "deep updates" / "deep insert" message; `Replace` keeps the "deep updates" wording.

- [ ] **Step 1: Tests (failing first).**
  - CT `Is_replaced_names_the_replace_rule`, a theory beside `Update_refusal_names_the_rule` over `GaugeContext`: only properties with no update refusal and not set by the server are replaced; `Code` (alternate key) and `Pinned` (computed, `ValueGeneratedNever`) are not.
  - CT: add a `CanReplace` column to `Insert_and_update_take_what_the_write_rules_allow` (`Code`: `CanUpdate` true, `CanReplace` false).
  - No `ReplacePipelineTests` row for the computed column: SQLite refuses the seed's write to a generated column. The `IsReplaced` theory covers it.
  - OT `Put_on_an_entity_with_an_alternate_key_keeps_it`: PUT `/odata/Customers(1)` with `{}`. Expect 204 (an empty change list is accepted), and `Name` unchanged in the database. Today it is 400 "it is part of the key".
  - OT `Put_of_a_read_body_with_an_alternate_key_sent_back_verbatim`: GET `/odata/Customers(1)`, PUT the body back unchanged. Expect 204 and `Name` unchanged.
  - OT `Put_ignores_a_changed_alternate_key_in_the_body`: send `Name` with a new value. Expect 204 and `Name` unchanged (D3).
  - The PATCH refusal is already pinned on Sales `Customers(1)` by `PatchTests.Alternate_key_in_the_body_is_refused_as_part_of_the_key`; no new PATCH test.
- [ ] **Step 2: Implement.** Update `AddDefaults`' XML doc: "Keys (alternate keys included), concurrency tokens, …".
- [ ] **Step 3: Docs.**
  - `odata.mdx` "Update and replace" names alternate keys among what a `PUT` keeps and ignores in the body.
  - Check `in-process-api.mdx` :136 still matches, and that its "Keys" covers alternate keys.
- [ ] **Step 4: Run** Core and OData tests, and GraphQL `Parity` (PUT on StockLevels and Products); expect all to pass.
- [ ] **Step 5: Commit** with `core, odata: one rule decides what a replace sets; PUT keeps alternate keys (#45)`.

---

### Task 5: CHANGELOG, guides sweep and the CI floor

**Files:**
- Modify:
  - `CHANGELOG.md`: `## Unreleased`
  - `.github/workflows/ci.yml` ~190-200
  - The startup guides: `docs/api/guides/in-process-api.mdx` :26, `hooks-across-types-and-projects.mdx` :167, `shaping-the-api.mdx` :117 and :168, `operations.mdx` :330, `moving-from-restier.mdx` :72 and `query-sources.mdx` :104, only where they say the adapters each check the model or that `Validate{Context}Api` needs a scoped context

- [ ] **Step 1: CHANGELOG `## Unreleased`.** Follow the #31 wording style.
  - A host validates and reads the model once, whatever adapters it serves.
  - `Validate{Context}Api` uses the context factory, and runs once per application: a later call rethrows the first failure. The in-process API's model read for tokens is likewise cached, a failure included.
  - Startup reads the model synchronously; the scope is still disposed asynchronously.
  - Fixed #45.
- [ ] **Step 2: CI floor.** Run the full CI-style suite: `dotnet test -c Release --coverage --coverage-output-format cobertura --results-directory /private/tmp/lmg-cov`. Set the comment's total to the new total and the floor to total minus 10.
- [ ] **Step 3: Commit** with `docs: one startup bootstrap per context; CI total`.
