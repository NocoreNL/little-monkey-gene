# Real Database Tests, Plan 2: OData, GraphQL and End-to-End Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Every database-touching fixture in the OData, GraphQL and end-to-end test projects runs on the provider `LMG_TEST_PROVIDER` names, the suites pass (or skip with a stated reason) on SQLite, SQL Server and PostgreSQL, and what the first runs show is written down.

**Architecture:** Each fixture that opens a SQLite connection gets a `TestDatabase` from plan 1 and configures its context through `TestDatabase.Use`, in the connection mode it uses today (a shared opened connection, or a connection string for contexts that run in parallel). Hosts of the sample replace the sample's own EF registration instead of adding to it. Tests that assert SQLite behaviour skip elsewhere through attribute-level `SkipUnless` / `SkipWhen`; tests that check SQL text or command counts get a check per provider. The last task runs everything on all three providers and triages each failure into a per-provider expectation, a small fix, or a skip with a GitHub issue.

**Tech Stack:** .NET 11, EF Core 11 (Sqlite, SqlServer, Npgsql providers), Testcontainers 4.17 (through plan 1's helper), ASP.NET Core `WebApplicationFactory` / `WebApplication` test hosts, xUnit v3 on Microsoft.Testing.Platform, AwesomeAssertions.

**Spec:** the vault note *Real Database Tests Design* (`~/Library/Mobile Documents/iCloud~md~obsidian/Documents/little-monkey-gene-vault/Real Database Tests Design.md`, approved 2026-12-06), sections "The shared helper", "The sample under test", "Making tests provider-neutral" and "Findings". Plan 1 (`docs/superpowers/plans/2026-12-06-real-database-tests-1-helper-and-core.md`) built the helper and migrated Core.

## Global Constraints

- Branch `feature/real-database-tests`, after plan 1. Plan 3 (CI, script, README) continues on the same branch.
- Warnings are errors, StyleCop applies. `dotnet build` ends with 0 warnings after every task.
- `samples/LittleMonkeyGene.Samples.Shop` does not change, `ShopSeed` included (spec "Non-goals").
- Without `LMG_TEST_PROVIDER`, every suite runs on SQLite exactly as before: same tests, same results, no container runtime (spec "Anti-goals").
- Every skip on a server provider states its reason through a `SkipReasons` constant; a skip for a library bug names its GitHub issue URL in that constant (spec, "Library bugs too large to fix within this work").
- A test that only builds a model and never opens a connection may stay on SQLite, with the comment `// Model only: no database is opened, so the provider does not matter.`
- Run one project on a provider with `LMG_TEST_PROVIDER=<sqlite|sqlserver|postgres> dotnet test --project tests/<Project>`; one class with `--filter-class "*<Class>"` added. One project per run, so at most one server container runs at a time.
- Commit messages: a lower-case area, a colon, a sentence (`tests: …` for test-only changes).
- `docs/api/` is generated; do not edit it.

## Review Focus

1. **Two hosts of the sample running in parallel on one server.** Each must see only its own rows. Pinned in task 1 (`Two_factories_do_not_share_rows`).
2. **The sample's own `UseSqlite` still registered beside the test provider.** EF would refuse two providers, or worse, silently use SQLite. Pinned in task 1 (`Factory_uses_the_test_provider`) and task 2 (`Context_factory_uses_the_test_provider`).
3. **An insert after a seed with explicit keys** (the sample's bulk products from 101 up). It must get a new key, not collide. Pinned in task 1 (`Insert_after_bulk_seed_gets_a_new_key`).
4. **A server-only skip that hides a bug without saying where it is tracked.** Pinned in task 5 (`Bug_skip_reasons_link_an_issue`).
5. **GraphQL's nested-list limit default changing with the provider.** Tests that depend on it must say what they expect per provider, not pass by accident. Pinned in task 2 (`Nested_lists_are_limited_in_sql_by_default_on_servers`).

## File Structure

| File | Change | Responsibility |
|---|---|---|
| `tests/LittleMonkeyGene.OData.Tests/LittleMonkeyGene.OData.Tests.csproj` | Modify | Reference `LittleMonkeyGene.Testing` |
| `tests/LittleMonkeyGene.OData.Tests/Http/ODataTestHost.cs`, `Http/LedgerHost.cs`, `Query/FilterDatabase.cs` | Modify | Shared-connection mode through `TestDatabase` |
| `tests/LittleMonkeyGene.OData.Tests/Http/ShopFactory.cs` | Modify | Replace the sample's EF registration; connection-string mode |
| `tests/LittleMonkeyGene.OData.Tests/Http/StartupValidationTests.cs`, `Models/ModelOf.cs` | Modify | Migrate where a connection is opened, else the model-only comment |
| `tests/LittleMonkeyGene.GraphQL.Tests/LittleMonkeyGene.GraphQL.Tests.csproj` | Modify | Reference `LittleMonkeyGene.Testing` |
| `tests/LittleMonkeyGene.GraphQL.Tests/Http/GraphQLTestHost.cs`, `Http/LedgerHost.cs`, `Http/ShopFactory.cs` | Modify | Connection-string mode; the factory's own `AddDbContextFactory` |
| `tests/LittleMonkeyGene.GraphQL.Tests/Http/ScalarTests.cs`, `Http/ManyToManyTests.cs`, `Http/RegistrationTests.cs`, `Http/StartupValidationTests.cs`, `Models/ModelOf.cs` | Modify | Their hosts; UTC seeds; per-provider skips |
| `tests/LittleMonkeyGene.GraphQL.Tests/Http/NestingTests.cs`, `Http/PagingTests.cs` | Modify | SQL text and command counts per provider |
| `tests/LittleMonkeyGene.OData.Tests/Models/Ledger.cs`, `tests/LittleMonkeyGene.GraphQL.Tests/Models/Ledger.cs` | Modify | Database-generated shadow token on `Memo` per provider |
| `tests/LittleMonkeyGene.OData.Tests/Http/ETagReadTests.cs`, `tests/LittleMonkeyGene.GraphQL.Tests/Http/ConcurrencyTokenFieldTests.cs` | Modify | Tests through that token |
| `tests/LittleMonkeyGene.EndToEnd.Tests/*` | Modify | Shared-connection mode |
| `tests/LittleMonkeyGene.Testing/SkipReasons.cs` | Modify | New reasons |
| `docs/real-database-findings.md` | Modify | What the runs show (created by plan 1) |

---

### Task 1: OData fixtures on any provider

**Files:**
- Modify: `tests/LittleMonkeyGene.OData.Tests/LittleMonkeyGene.OData.Tests.csproj` (project reference to `tests/LittleMonkeyGene.Testing`)
- Modify: `Http/ODataTestHost.cs:109-208`, `Http/LedgerHost.cs:18-61`, `Query/FilterDatabase.cs:20-83` (shared opened connection: `db.Use(o, sharedConnection: true)`; keep the database for the host's lifetime and dispose it with the host; after seeding call `db.ResetKeySequencesAsync(context)`)
- Modify: `Http/ShopFactory.cs` (connection-string mode, below)
- Modify: `Http/StartupValidationTests.cs:75,91,139,161`, `Models/ModelOf.cs:14` (migrate a site if its host opens a connection; otherwise add the model-only comment)
- Modify: SQL-text assertions in the OData project that match SQLite's text (search `Commands` / `"\""` in `Query/FilterTranslatorTests.cs` and `Http/*Tests.cs`): use `SqlPatterns.Identifier` / `SqlPatterns.LimitClause`
- Test: `tests/LittleMonkeyGene.OData.Tests/Http/ProviderHostTests.cs` (new)

**Interfaces:**
- Consumes (plan 1): `TestDatabase.CreateAsync`, `Use(builder, sharedConnection, executionStrategy = null)` (plan 1 added the optional `Func<ExecutionStrategyDependencies, IExecutionStrategy>?` for fixtures with retrying contexts), `ConnectionString`, `ResetKeySequencesAsync`, `TestProviders.Current`, `SqlPatterns`.
- `ShopFactory` (OData): holds a `TestDatabase`; `ConfigureWebHost` adds `ConfigureTestServices(services => { services.RemoveAll<IDbContextOptionsConfiguration<ShopContext>>(); services.RemoveAll<DbContextOptions<ShopContext>>(); services.AddDbContext<ShopContext>(o => _db.Use(o)); })`; `StartAsync` seeds through `ShopSeed.Add` unchanged, then `ResetKeySequencesAsync`; `DisposeAsync` disposes the database after the host. The `ConnectionStrings:Shop` setting stays (the sample reads it) but no longer decides the provider.

- [ ] **Step 1: Write failing tests** in `ProviderHostTests`:

```csharp
[Fact] public async Task Factory_uses_the_test_provider()
// await using var factory = await ShopFactory.StartAsync(); a scope's ShopContext.Database.ProviderName ends with
// "Sqlite" / "SqlServer" / "PostgreSQL" for TestProviders.Current Sqlite / SqlServer / PostgreSql.

[Fact] public async Task Two_factories_do_not_share_rows()
// Two factories started in parallel (Task.WhenAll); POST a product named "Only-A" to the first (as tenant 1);
// GET /odata/Products?$filter=Name eq 'Only-A' on the second (tenant 1) → empty "value".

[Fact] public async Task Insert_after_bulk_seed_gets_a_new_key()
// ShopFactory.StartAsync(bulkProducts: 248); POST a product as tenant 1 → 201, and its Id is greater than every
// seeded product id (read the max with GET /odata/Products?$orderby=Id desc&$top=1 before the POST).
```

- [ ] **Step 2: Run on SQLite to verify they fail**

Run: `dotnet test --project tests/LittleMonkeyGene.OData.Tests --filter-class "*ProviderHostTests"`
Expected: `Factory_uses_the_test_provider` may pass on SQLite; run once more with `LMG_TEST_PROVIDER=sqlserver` — FAIL ("Services for database providers 'Microsoft.EntityFrameworkCore.Sqlite', 'Microsoft.EntityFrameworkCore.SqlServer' have been registered", or the provider name assertion).

- [ ] **Step 3: Migrate the fixtures listed under Files**

- [ ] **Step 4: Run the whole OData suite on SQLite**

Run: `dotnet test --project tests/LittleMonkeyGene.OData.Tests`
Expected: PASS, the same test count as before the task plus the three new tests.

- [ ] **Step 5: Run the new tests on both servers**

Run: `LMG_TEST_PROVIDER=sqlserver dotnet test --project tests/LittleMonkeyGene.OData.Tests --filter-class "*ProviderHostTests"`, then the same with `postgres`.
Expected: PASS. (The rest of the suite on servers is task 5.)

- [ ] **Step 6: Commit**

```bash
git add tests/LittleMonkeyGene.OData.Tests
git commit -m "tests: the OData fixtures run on the provider LMG_TEST_PROVIDER names"
```

---

### Task 2: GraphQL fixtures on any provider

**Files:**
- Modify: `tests/LittleMonkeyGene.GraphQL.Tests/LittleMonkeyGene.GraphQL.Tests.csproj` (project reference)
- Modify: `Http/GraphQLTestHost.cs:25-187`, `Http/LedgerHost.cs:19-104`, `Http/ManyToManyTests.cs:121-192` (`BlogHost`) — connection-string mode (`db.Use(o)`), seeding then `ResetKeySequencesAsync`
- Modify: `Http/ShopFactory.cs` — as OData's in task 1, and its `_contextFactory` branch registers `AddDbContextFactory<ShopContext>(o => _db.Use(o), ServiceLifetime.Scoped)` after the same removals
- Modify: `Http/ScalarTests.cs:301-367` (`SampleHost`; seeds below), `Http/RegistrationTests.cs:83`, `Http/StartupValidationTests.cs:73,89,138,163`, `Models/ModelOf.cs:14` (migrate or model-only comment, as in task 1)
- Modify: `Http/NestingTests.cs`, `Http/PagingTests.cs` (per provider, below)
- Modify: `tests/LittleMonkeyGene.Testing/SkipReasons.cs`
- Test: `tests/LittleMonkeyGene.GraphQL.Tests/Http/ProviderHostTests.cs` (new)

**Interfaces:**
- Produces, in `SkipReasons`:
  ```csharp
  public const string SqliteStoresTextValues = "SQLite stores TimeSpan and DateTimeOffset as text and EF Core cannot order by them; other providers can.";
  public const string SqliteNestedLimitBehaviour = "Asserts how nested-list limits behave on SQLite, which lacks APPLY.";
  ```

- [ ] **Step 1: Write failing tests** in `ProviderHostTests` (GraphQL):

```csharp
[Fact] public async Task Context_factory_uses_the_test_provider()
// A ShopFactory with the context factory on: the IDbContextFactory<ShopContext>'s context has the provider of
// TestProviders.Current (same mapping as task 1).

[Fact] public async Task Nested_lists_are_limited_in_sql_by_default_on_servers()
// GraphQLTestHost with default options; query "{ products { nodes { name stockLevels { quantity } } } }":
// on SqlServer/PostgreSql the captured commands contain SqlPatterns.LimitClause inside the StockLevels subquery;
// on Sqlite they do not (the list is loaded in full).
```

- [ ] **Step 2: Run on SQL Server to verify they fail**

Run: `LMG_TEST_PROVIDER=sqlserver dotnet test --project tests/LittleMonkeyGene.GraphQL.Tests --filter-class "*ProviderHostTests"`
Expected: FAIL (two providers registered, or still SQLite).

- [ ] **Step 3: Migrate the fixtures listed under Files**

- [ ] **Step 4: Make the SQLite-specific GraphQL tests provider-aware**
- `ScalarTests.Ordering_sqlite_cannot_translate_is_INTERNAL`: `[Theory(SkipUnless = nameof(TestProviders.IsSqlite), SkipType = typeof(TestProviders), Skip = SkipReasons.SqliteStoresTextValues)]`; add `Ordering_by_span_and_when_works_on_servers` (`SkipWhen = nameof(TestProviders.IsSqlite)`): ordering by each field ascending returns the five ids in value order.
- `NestingTests.Forced_on_SQLite_…` and `Automatic_on_SQLite_…` (lines 205, 248, 264): `SkipUnless = IsSqlite` with `SkipReasons.SqliteNestedLimitBehaviour`. The `FROM "StockLevels"` and `"row" <=` matches (lines 237 and near) use `SqlPatterns.Identifier("StockLevels")` / `SqlPatterns.Identifier("row")`.
- Command counts (`NestingTests.cs:334` `Be(3)`, `PagingTests.cs:255`): run them on each server first; where the count differs, assert the count per provider with a comment saying why (nested limiting on by default).

- [ ] **Step 5: `ScalarTests` seeds in UTC**
- The seed's `When` becomes `new DateTimeOffset(2026, 12, 4, 9, id, 0, TimeSpan.Zero)` (the same instants); the `Filters` row `{ "when", … }` becomes `"\"2026-12-04T09:03:00Z\""`.
- A new `[Fact(SkipWhen = nameof(TestProviders.IsPostgreSql), …)] Where_on_when_accepts_a_non_utc_offset`: `{ samples(where: { when: { eq: "2026-12-04T10:03:00+01:00" } }) { nodes { id } } }` → id 3. Its skip reason is added in task 5 once the issue exists; until then use `Skip = "Npgsql refuses non-UTC DateTimeOffset values; issue to be filed in task 5."`.
- The same change wherever `WhereTranslatorTests.cs:66` sends a `+01:00` literal to the database (if it only translates, leave it).

- [ ] **Step 6: Run the whole GraphQL suite on SQLite, then the new tests on both servers**

Run: `dotnet test --project tests/LittleMonkeyGene.GraphQL.Tests`
Expected: PASS, same count as before plus the new tests.
Run: `LMG_TEST_PROVIDER=sqlserver dotnet test --project tests/LittleMonkeyGene.GraphQL.Tests --filter-class "*ProviderHostTests"`, then `postgres`.
Expected: PASS.

- [ ] **Step 7: Commit**

```bash
git add tests/LittleMonkeyGene.GraphQL.Tests tests/LittleMonkeyGene.Testing/SkipReasons.cs
git commit -m "tests: the GraphQL fixtures run on the provider LMG_TEST_PROVIDER names, with SQLite-only tests marked"
```

---

### Task 3: End-to-end tests on any provider

**Files:**
- Modify: `tests/LittleMonkeyGene.EndToEnd.Tests/LittleMonkeyGene.EndToEnd.Tests.csproj` (project reference), `EndToEndTests.cs:13-27`, `InProcessEndToEndTests.cs:13-27` (shared-connection mode; `ResetKeySequences` after seeding, if they seed)

- [ ] **Step 1: Migrate both classes**
- [ ] **Step 2: Run on all three providers**

Run: `dotnet test --project tests/LittleMonkeyGene.EndToEnd.Tests`, then with `LMG_TEST_PROVIDER=sqlserver` and `postgres`.
Expected: PASS on SQLite; on servers, failures go to task 5's triage (note them in the commit message if any).

- [ ] **Step 3: Commit**

```bash
git add tests/LittleMonkeyGene.EndToEnd.Tests
git commit -m "tests: the end-to-end tests run on the provider LMG_TEST_PROVIDER names"
```

---

### Task 4: A database-generated concurrency token, through OData and GraphQL

**Files:**
- Modify: `tests/LittleMonkeyGene.OData.Tests/Models/Ledger.cs`, `tests/LittleMonkeyGene.GraphQL.Tests/Models/Ledger.cs` (`OnModelCreating`)
- Modify: `tests/LittleMonkeyGene.OData.Tests/Http/ETagReadTests.cs`, `tests/LittleMonkeyGene.GraphQL.Tests/Http/ConcurrencyTokenFieldTests.cs`
- Modify: `tests/LittleMonkeyGene.Testing/SkipReasons.cs`

**Interfaces:**
- On `Memo` (no token today), in both Ledger models, configured from `Database.ProviderName` inside `OnModelCreating`:
  - SQL Server: `modelBuilder.Entity<Memo>().Property<byte[]>("RowVersion").IsRowVersion();`
  - PostgreSQL: `modelBuilder.Entity<Memo>().Property<uint>("xmin").IsRowVersion();`
  - SQLite: nothing.
- `SkipReasons.SqliteGeneratesNoRowVersions = "SQLite generates no row versions; the client-managed tokens cover it."`

- [ ] **Step 1: Write the tests**, each `[Fact(SkipWhen = nameof(TestProviders.IsSqlite), SkipType = typeof(TestProviders), Skip = SkipReasons.SqliteGeneratesNoRowVersions)]`:

```csharp
// OData, ETagReadTests:
Database_generated_token_gives_an_etag_that_changes_on_update
// GET /odata/Memos(1) → ETag header present; PATCH it with that If-Match → 200/204; GET again → a different ETag.
Stale_database_generated_token_is_412
// GET Memos(1) → tag; PATCH with that tag → success; PATCH again with the first tag → 412.

// GraphQL, ConcurrencyTokenFieldTests:
Database_generated_token_round_trips
// memo lookup with concurrencyToken; updateMemo(input: { id: 1, text: "x", concurrencyToken: <it> }) succeeds;
// a second update with the first token fails with the error code the existing stale-token update test asserts.
```

(Use the Memo seed rows and field names the Ledger seeds and descriptor tables already have; if Memo is not exposed for update in a host, use the entity of the Ledger model that is and has no token, and say which in the commit message.)

- [ ] **Step 2: Run on SQLite (skipped) and on both servers (fail)**

Run: `dotnet test --project tests/LittleMonkeyGene.OData.Tests --filter-class "*ETagReadTests"` → the new tests are reported skipped with the reason.
Run: `LMG_TEST_PROVIDER=sqlserver dotnet test --project tests/LittleMonkeyGene.OData.Tests --filter-class "*ETagReadTests"` → FAIL (no ETag on Memo).

- [ ] **Step 3: Configure the token in both Ledger models**
- [ ] **Step 4: Run both classes on SQLite, SQL Server and PostgreSQL**

Expected: PASS on the servers, skipped on SQLite; existing tests in both classes unchanged.

- [ ] **Step 5: Commit**

```bash
git add tests/LittleMonkeyGene.OData.Tests tests/LittleMonkeyGene.GraphQL.Tests tests/LittleMonkeyGene.Testing/SkipReasons.cs
git commit -m "tests: a database-generated row version on SQL Server and PostgreSQL gives ETags and GraphQL tokens"
```

---

### Task 5: All suites on all providers, triaged and recorded

**Files:**
- Modify: whatever the triage touches; `tests/LittleMonkeyGene.Testing/SkipReasons.cs`; `docs/real-database-findings.md`
- Test: `tests/LittleMonkeyGene.OData.Tests/Http/ProviderHostTests.cs` (one more test)

- [ ] **Step 1: Write the skip-reason test**

```csharp
[Fact] public void Bug_skip_reasons_link_an_issue()
// Every public const string in SkipReasons whose name ends with "Bug" contains
// "https://github.com/NocoreNL/little-monkey-gene/issues/"; there is at least one such constant only if a bug was filed
// (the test passes vacuously otherwise).
```

- [ ] **Step 2: Run every database project on each server, one project per run, and note the time of each run**

```bash
for p in sqlserver postgres; do
  for t in Core OData GraphQL EndToEnd; do
    LMG_TEST_PROVIDER=$p dotnet test --project tests/LittleMonkeyGene.$t.Tests
  done
done
```

- [ ] **Step 3: Triage each failure into exactly one of:**
- **a per-provider expectation** (collation, null ordering already fixed by plan 1, precision, command counts): change the test to state the expectation per provider, with a comment; commit as `tests: …`;
- **a small library bug** (a fix of a few lines with a clear test): fix it in its own commit with a test that fails before the fix, area of the code it touches;
- **a large library bug**: `gh issue create --title "<provider>: <symptom>" --body "<failing test, error, why it is a library question>"`, add `SkipReasons.<Name>Bug = "<symptom> on <provider>; see <issue url>."`, and mark the test `SkipWhen = nameof(TestProviders.Is<Provider>)` with it. The PostgreSQL `+01:00` `DateTimeOffset` test from task 2 is filed this way (`NpgsqlNonUtcOffsetBug`).
Known candidates to check explicitly: the sample's supplier codes on SQL Server's case-insensitive collation (`"A/B"`, `"O'Brien"`), `decimal(18,2)` warnings, `DateTime` precision in token tests.

- [ ] **Step 4: Rerun until every run is green or skipped with a reason**

Same loop as step 2. Expected: 0 failures on every provider.

- [ ] **Step 5: Append to `docs/real-database-findings.md`**

A section per project with: each per-provider expectation and why, each fix (commit hash), each skip with its issue, the run time per provider and project measured in step 4.

- [ ] **Step 6: Commit**

```bash
git add -A tests docs/real-database-findings.md
git commit -m "tests: the OData, GraphQL and end-to-end suites pass on SQLite, SQL Server and PostgreSQL; findings recorded"
```
