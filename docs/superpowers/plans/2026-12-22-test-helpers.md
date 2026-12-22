# Shared Test Helpers Implementation Plan (issue #44)

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The OData and GraphQL test projects share what they copy today, and keep only what deliberately differs:
- the model helper, the log collector and the identical test models;
- the Shop host factory, the GraphQL client and the smoke plumbing.

The cross-protocol parity tests also get a project of their own.

**Architecture:**
- **`tests/LittleMonkeyGene.Testing`** stays the EF-level shared library. It gains:
  - `ModelOf`;
  - one `LogCollector`, the OData shape, with `EventId`;
  - the nine model types the two `Odd.cs` files have in identical form, with their neutral entry tables (public Core `EntitySetEntry`/`PropertyEntry` types).

  It gains a project reference to Core, for the public entry types. Core.Tests already references both, so there is no cycle.
- **A new library `tests/LittleMonkeyGene.Testing.Hosting`** holds what needs the Shop sample, ASP.NET Core testing or Autofac:
  - `ShopFactory`, GraphQL's version, which is a superset of OData's;
  - `GraphQLClient`;
  - the published-smoke environment reading.

  OData.Tests, GraphQL.Tests and the parity tests reference it. Core.Tests does not, so it does not pull in the sample.
- **A new test project `tests/LittleMonkeyGene.Parity.Tests`** gets four of the five `GraphQL.Tests/Parity` files (decision D1).
- **What stays per adapter.** Each adapter test project keeps its own `Sets` properties (they need Core and adapter internals) and its own deliberately different models: Ledger, Shop, Suppliers, Sales, Scalars, Blog, and the name-clash fixtures in `Odd.cs` (decision D2).

**Tech Stack:** .NET 11, xUnit v3 on Microsoft.Testing.Platform, AwesomeAssertions, EF Core, Microsoft.AspNetCore.Mvc.Testing, Autofac.

**Spec:** GitHub issue #44 (`gh issue view 44 -R NocoreNL/little-monkey-gene`), as corrected by exploration at main ff7aa64:
- **The issue's line counts are stale.** Today Ledger is 255/294, Odd 174/309 and DescriptorTables 271/519.
- **Most model differences are deliberate.** OData-only Ledger members (`Account.Limit`, `Branch.Region`, `Memo.Revision`/`Stamped`) and GraphQL-only ones (`SavingsAccount`, `InternalNote`, `Memo.Touched`, the alternate key on `Memo.Text`) each have tests that depend on them. #41's Ledger SDL snapshots pin the GraphQL side.
  - Shop differs on purpose: OData's `Product` covers EDM and filter types, and GraphQL's has a computed column, a private-setter version and navigations.
  - Most of `Odd.cs` is per-protocol name-clash fixtures.
- **Nine `Odd.cs` types are identical:** Note, Animal, Dog, ZooContext, ShadowContext, Report, KeylessContext, Widget and WidgetContext. So are their entry tables, except that OData passes `null` for `createInstance` where GraphQL passes a lambda; that is drift with no effect. `ModelOf.cs` is identical apart from its namespace.
- **No test model is marked `[ApiContext]`,** and neither adapter test project runs the generator, so moving models moves no generated code.
- **Moving Parity into `EndToEnd.Tests` is hazardous.**
  - E's generator reads `LittleMonkeyGeneHooks` listings from every referenced assembly. A sample reference brings in `Samples.Tenancy`, whose tenant hooks and caller context would join E's generated `AddShopContextApi`.
  - E's own `ShopContext`, `Product`, `Tenant`… would shadow the sample's types inside the `EndToEnd.Tests` namespace.

  Hence D1.
- **The smoke classes differ only in a namespace, env-var names and one `ShopFactory.StartAsync` call.** `SmokeScenarios` is protocol-specific. CI selects the published classes with `--filter-class "*PublishedSmokeTests"` per project (`.github/workflows/ci.yml:267,270,349,352`).

Conventions:
- "O" means `tests/LittleMonkeyGene.OData.Tests`, "G" `tests/LittleMonkeyGene.GraphQL.Tests`, "T" `tests/LittleMonkeyGene.Testing`, "H" `tests/LittleMonkeyGene.Testing.Hosting` and "P" `tests/LittleMonkeyGene.Parity.Tests`.
- Line numbers are approximate; the code is the authority.

### Owner decisions (to confirm before execution)

- **D1. The parity tests move to a new test project, `LittleMonkeyGene.Parity.Tests`,** not to `EndToEnd.Tests`, because of the two hazards above. It holds `ParityTests`, `WriteParityTests`, `OperationParityTests` and `ConfiguredApiParityTests`.
  - `StockLevelProductCheckTests` stays in G: it drives `GraphQLTestHost` and G's own Shop test model, not the two adapters side by side.
  - Alternative: leave Parity in G and only share the helpers. That is less churn, but the parity tests then keep looking like GraphQL tests.
- **D2. Deliberately different models stay per adapter.** Merging Ledger or Shop into one union model would change OData `$metadata` and GraphQL SDL expectations, including #41's snapshots, and the dozens of tests that depend on one side's members. Only identical types are shared.
- **D3. Two shared libraries, not one.** T stays light (EF, Testcontainers, now Core), because Core.Tests references it. H carries the sample, Mvc.Testing and Autofac.

## Global Constraints

- **Test behaviour does not change.** Every test that exists today still exists, with the same name and assertions, apart from namespace and `using` changes.
  - The solution total stays 3496, because moving tests between projects keeps the total. CI `--minimum-expected-tests 3486` and the comment's 3496 (`.github/workflows/ci.yml` ~190-200) stay.
  - Each task reports its per-project test counts before and after.
- **No production code changes.** `src/` and `samples/` are untouched.
- **Build rules.** Warnings are errors, StyleCop applies, and namespaces are file-scoped (`IDE0161` is an error). In `tests/**`, XML docs and one-type-per-file are not required, but follow the existing convention of `<summary>` docs on shared public types. Shared types in T and H are `public`.
- **New projects** are added to `LittleMonkeyGene.slnx`. Each test project is `OutputType Exe`, with `<Using>` items for AwesomeAssertions and Xunit and the same coverage and TRX packages as G. Libraries are not Exe and set `IsPackable` false, like T.
- **Commits** end with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
- **Docs that cite moved test paths are updated in the same task:** `docs/api/guides/in-process-api.mdx` ~92 and every other guide that names a `Parity` file (grep `Parity` under `docs/api/guides`), and `docs/real-database-findings.md` ~202-210 (per-project skip counts).

## Review Focus

1. **An OData EDM namespace taken from the model's CLR namespace.** Several O tests build an EDM model from a test context with `ModelOf` and may assert qualified names such as `LittleMonkeyGene.OData.Tests.Models.Note`. Moving `Note`, `ZooContext` and the others to `LittleMonkeyGene.Testing.Models` would change those names. Before moving each type, grep O for its qualified name and for `Namespace` assertions on its model. Task 2 stops and reports a type whose namespace is asserted, rather than rewriting the assertion.
2. **Log assertions that read tuple fields.** G's collector stores tuples, and the shared one stores `LogEntry` records. Tuple deconstruction (`var (category, level, …) = e`) or `Item1` access will not compile. Rewrite those uses with the record's property names; keep assertion text unchanged.
3. **`ShopFactory` default arguments.** O calls `ShopFactory.StartAsync(ShopSeed.SmokeBulkProducts)` positionally, and G uses `bulkProducts:`. With G's signature `(services, bulkProducts, container, contextFactory)`, a positional int binds wrongly or fails to compile. O's call sites switch to `bulkProducts:`.
4. **CI's published smoke steps.** The `*PublishedSmokeTests` classes stay in O and G under the same class names, so ci.yml's four filter lines keep working. Task 3 checks this with a filtered local run of each project with the env vars unset: the tests are discovered and skipped.
5. **The parity project and the generator.** P references the Shop sample, which references the generator as an analyzer. P itself must not run the generator: no `OutputItemType="Analyzer"` reference. Its build output must not contain a generated `Add*Api`. Task 4 checks for that.

---

### Task 1: `ModelOf` and one `LogCollector` in T

**Files:**
- Create: T `ModelOf.cs` and T `LogCollector.cs`. The latter holds `LogEntry` too, or T `LogEntry.cs` beside it.
- Modify: T `LittleMonkeyGene.Testing.csproj`, only if `Microsoft.Extensions.Logging.Abstractions` is not already reachable through EF Core.
- Delete: O `Models/ModelOf.cs` and G `Models/ModelOf.cs`; the `LogEntry` and `LogCollector` in O `Http/ODataTestHost.cs` (~251-275); the `LogCollector` in G `Http/GraphQLTestHost.cs` (~284-326).
- Modify: every O and G file that uses these, which needs `using LittleMonkeyGene.Testing;` where it is not already there.

**Interfaces (produced):**
```csharp
namespace LittleMonkeyGene.Testing;
public static class ModelOf { public static IModel Build<TContext>() where TContext : DbContext; }  // today's body
public sealed record LogEntry(string Category, LogLevel Level, string Message, Exception? Exception, EventId EventId = default);
public sealed class LogCollector : ILoggerProvider { public IReadOnlyList<LogEntry> Entries { get; } ... }  // O's implementation (ConcurrentQueue)
```
- `ModelOf` uses `Activator.CreateInstance` as today; tests are not trimmed.
- The ad-hoc `ListLogger`s (O `Http/InsertTests.cs` ~485, G `SchemaModelTests.cs` ~662) and Core.Tests' `RecordingLoggerProvider` stay. They are loggers for direct calls, not host providers. Note them in the report.

- [ ] **Step 1: Create the T types and delete the four copies.** Fix the call sites (Review Focus 2).
- [ ] **Step 2: Build the solution; run O and G.** Expect the same per-project totals as before, 0 failed.
- [ ] **Step 3: Commit** with `tests: ModelOf and the host log collector are shared`.

---

### Task 2: The identical `Odd.cs` models and their entry tables in T

**Files:**
- Modify: T `LittleMonkeyGene.Testing.csproj`, adding `<ProjectReference Include="..\..\src\LittleMonkeyGene.Core\LittleMonkeyGene.Core.csproj" />`.
- Create:
  - T `Models/SharedModels.cs`, namespace `LittleMonkeyGene.Testing.Models`, with Note, Animal, Dog, ZooContext, ShadowContext, Report, KeylessContext, Widget and WidgetContext, copied from G `Models/Odd.cs`;
  - T `Models/SharedEntries.cs`, with the neutral entry lists of Note, Keyless, Zoo and Widget, written once with the `createInstance` lambda (GraphQL's form).
- Modify:
  - O and G `Models/Odd.cs`, removing the nine types;
  - O and G `Models/DescriptorTables.cs`, so `NoteOData.Sets` and `NoteGraphQL.Sets` (and the Keyless, Zoo and Widget ones) become `EntitySets.Build(SharedEntries.Note, ODataProtocol.Instance)` and the GraphQL equivalent;
  - every user, which needs `using LittleMonkeyGene.Testing.Models;`.

**Interfaces (produced):**
- `public static class SharedEntries` has one `public static IReadOnlyList<EntitySetEntry> Note { get; }` per shared table (Note, Keyless, Zoo, Widget). Match the shape the existing tables pass to `EntitySets.Build`; read today's O and G tables for the exact entry types.
- `Supplier` is **not** shared: O's `Address` has `City`.

- [ ] **Step 1: Check for namespace assertions first (Review Focus 1).** Grep O and G for `Tests.Models.Note`, `Tests.Models.Zoo`, `Tests.Models.Widget`, `Tests.Models.Keyless`, `Tests.Models.Shadow`, `Tests.Models.Report`, `Tests.Models.Animal` and `Tests.Models.Dog`, and for EDM `Namespace` assertions in tests that use these models.
  - If a type's qualified name is asserted, leave that type per adapter and list it in the report.
- [ ] **Step 2: Move the types and tables;** fix the `using`s.
- [ ] **Step 3: Build; run O, G and Core.Tests.** Core.Tests references T, so T's new Core reference must not clash with anything. Expect the same per-project totals, 0 failed.
- [ ] **Step 4: Commit** with `tests: the models both adapters test with in the same form are shared`.

---

### Task 3: `LittleMonkeyGene.Testing.Hosting` with `ShopFactory`, `GraphQLClient` and the smoke environment

**Files:**
- Create:
  - H `LittleMonkeyGene.Testing.Hosting.csproj`: a library, not packable. Packages: Mvc.Testing, Autofac.Extensions.DependencyInjection, EF Sqlite and xunit.v3.extensibility.core. Project references: T, Core and the Shop sample.
  - H `ShopFactory.cs`: G's version, namespace `LittleMonkeyGene.Testing.Hosting`.
  - H `GraphQLClient.cs`: G's `GraphQLResponse` and `GraphQLClient`.
  - H `SmokeEnvironment.cs`.
- Modify:
  - `LittleMonkeyGene.slnx`;
  - the O and G csproj files, each adding a reference to H;
  - O and G `Smoke/InProcessSmokeTests.cs` and `Smoke/PublishedSmokeTests.cs`;
  - every user of `ShopFactory` and `GraphQLClient`.
- Delete: O `Http/ShopFactory.cs`, G `Http/ShopFactory.cs` and G `Http/GraphQLClient.cs`.

**Interfaces (produced):**
```csharp
namespace LittleMonkeyGene.Testing.Hosting;
public sealed class ShopFactory ...  // G's members and signatures unchanged: StartAsync(services, bulkProducts, container, contextFactory), StartWithIdentityKeysAsync, Client(user, tenant)
public static class GraphQLClient ... ; public sealed record GraphQLResponse(...)  // unchanged
public sealed record SmokeEnvironment(Uri? Url, bool Aot)
{
    public static SmokeEnvironment Read(string prefix);   // reads {prefix}_SMOKE_URL and {prefix}_SMOKE_AOT ("1" means AOT), as PublishedSmokeTests does today
    public bool Reachable { get; }        // Url is not null
    public bool DataScenarios { get; }    // Reachable && !Aot
    public bool AotScenario { get; }      // Reachable && Aot
}
```
- O's `PublishedSmokeTests` reads `SmokeEnvironment.Read("ODATA")` and G's reads `Read("GRAPHQL")`. Each keeps its class name and its hidden statics, which xUnit reads from the derived class, now delegating to one `static readonly SmokeEnvironment`.
- The skip-message constants in `SmokeScenarios` stay per adapter.
- O's `ShopFactory.StartAsync(ShopSeed.SmokeBulkProducts)` becomes `StartAsync(bulkProducts: ShopSeed.SmokeBulkProducts)` (Review Focus 3).
- Behaviour O tests relied on from O's own factory must still hold: same seeding, same `ConfigureWebHost` options swap. Diff the two today and report any O-only behaviour G's version lacks. If there is any, add it to H's factory behind a default that keeps G's behaviour.

- [ ] **Step 1: Create H and move the three helpers;** fix the `using`s and the csproj references.
- [ ] **Step 2: Build; run O and G.** Expect the same per-project totals, 0 failed.
- [ ] **Step 3: Check the smoke filter (Review Focus 4).** Run `dotnet test --project tests/LittleMonkeyGene.OData.Tests --filter-class "*PublishedSmokeTests"` and the same for G, with the env vars unset. Expect the published scenarios to be discovered and skipped (O 29, G 13), with 0 failed.
- [ ] **Step 4: Commit** with `tests: one Shop host factory, GraphQL client and smoke environment for both adapters`.

---

### Task 4: `LittleMonkeyGene.Parity.Tests` (D1)

**Files:**
- Create: P `LittleMonkeyGene.Parity.Tests.csproj`.
  - It is an Exe test project.
  - Packages: AwesomeAssertions, xunit.v3, Microsoft.Testing.Extensions.CodeCoverage and TrxReport, EF Sqlite, Microsoft.Extensions.DependencyInjection, Mvc.Testing and Autofac (only if a moved file needs them).
  - Project references: T, H, Core, and the Shop sample. Do not add a generator analyzer reference.
- Move (`git mv`): G `Parity/ParityTests.cs`, `WriteParityTests.cs`, `OperationParityTests.cs` and `ConfiguredApiParityTests.cs` → P. The namespace becomes `LittleMonkeyGene.Parity.Tests`; fix the `using`s (H instead of `GraphQL.Tests.Http`).
- Keep: G `Parity/StockLevelProductCheckTests.cs` (D1).
- Modify:
  - `LittleMonkeyGene.slnx`;
  - the docs naming the moved paths (Global Constraints);
  - `docs/real-database-findings.md` per-project counts.

- [ ] **Step 1: Create P and move the four files.**
- [ ] **Step 2: Build.** Check that P's `obj/` has no generated `*Api.g.cs` (Review Focus 5).
- [ ] **Step 3: Run P and G.** P has the moved tests: 26 attributes, 26 runs. G loses exactly those. Run the whole solution's `dotnet test -c Release` once and confirm the total is still 3496 with 0 failed. Run P with `LMG_TEST_PROVIDER=sqlserver` too, since parity runs on every provider.
- [ ] **Step 4: Docs.** Update the guides' Parity paths and the per-project table in `docs/real-database-findings.md` to the new P/G split.
- [ ] **Step 5: Commit** with `tests: the cross-protocol parity tests have a project of their own`.
