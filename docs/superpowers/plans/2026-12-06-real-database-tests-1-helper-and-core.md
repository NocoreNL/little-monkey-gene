# Real Database Tests, Plan 1: The Helper and Core Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A shared test helper lets every Core test run on SQLite, SQL Server or PostgreSQL, chosen by `LMG_TEST_PROVIDER`; the whole Core suite passes on all three (or skips with a stated reason), and the first timings and findings are recorded.

**Architecture:** A new test-only library `tests/LittleMonkeyGene.Testing` holds the provider switch (`TestProviders`), one fresh database per fixture (`TestDatabase`), one server per test process started through Testcontainers (`TestServers`, internal), skip reasons and SQL text patterns. Core's fixtures (`SalesDb`, `LedgerDb`, `ShopDb`) and its ad-hoc `UseSqlite` sites go through it; model-only sites stay on SQLite. Two library-side changes come with it: guarded ordering ranks nulls itself (PostgreSQL sorts them last), and the Core Ledger model gains a database-generated shadow token on SQL Server and PostgreSQL. Plans 2 (OData, GraphQL, end-to-end) and 3 (CI, script, README) build on the helper's interface.

**Tech Stack:** .NET 11, EF Core 11 (SQLite, SQL Server, Npgsql 11.0.0), Testcontainers 4.17.0, xUnit v3 4.0.3 on Microsoft.Testing.Platform, AwesomeAssertions.

**Spec:** the vault note *Real Database Tests Design* (`~/Library/Mobile Documents/iCloud~md~obsidian/Documents/little-monkey-gene-vault/Real Database Tests Design.md`, approved 2026-12-06).

## Global Constraints

- Branch `feature/real-database-tests` from `main`. Plans 2 and 3 continue on it.
- Warnings are errors, StyleCop applies. `dotnet build` ends with 0 warnings after every task. Test projects follow the existing test-project conventions (no XML docs required unless the repo's test projects require them).
- `tests/LittleMonkeyGene.Testing` references `xunit.v3.extensibility.core` (4.0.3), **never** `xunit.v3`; it is a class library (no `OutputType`), `IsPackable=false`, `<SonarQubeTestProject>true</SonarQubeTestProject>`.
- New package versions go in `Directory.Packages.props`: `Microsoft.EntityFrameworkCore.SqlServer` 11.0.0, `Npgsql.EntityFrameworkCore.PostgreSQL` 11.0.0, `Testcontainers.MsSql` 4.17.0, `Testcontainers.PostgreSql` 4.17.0, `xunit.v3.extensibility.core` 4.0.3.
- `LMG_TEST_PROVIDER` values: `sqlite`, `sqlserver`, `postgres`, case-insensitive; unset or empty means `sqlite`.
- Without `LMG_TEST_PROVIDER`, `dotnet test` behaves as today: SQLite only, no container runtime touched, no slower.
- Real-provider runs use `--max-parallel-test-modules 1`.
- Per-test server databases: unique name, `Pooling=false`, dropped by force on disposal (SQL Server `ALTER DATABASE … SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE …`; PostgreSQL `DROP DATABASE … WITH (FORCE)`); never `EnsureDeleted`. SQL Server `CREATE DATABASE` retried on error 1807. PostgreSQL container started with `-c max_connections=500`.
- Images: SQL Server 2025 and PostgreSQL 18, tags pinned as constants in one file (`TestImages.cs`).
- Skips are attribute-level (`[Fact(Skip = …, SkipUnless/SkipWhen = nameof(TestProviders.X), SkipType = typeof(TestProviders))]`), never `Assert.Skip` in a test body. A skip for a library bug names a GitHub issue in its reason: `"<what fails> on <provider>: https://github.com/NocoreNL/little-monkey-gene/issues/<n>"`.
- Seeds keep their explicit keys; after seeding, fixtures call `TestDatabase.ResetKeySequences(Async)`.
- Tests: run one class with `dotnet test --project tests/<Project> --filter-class "*<Class>"`; a provider with `LMG_TEST_PROVIDER=<p>` in front and `--max-parallel-test-modules 1` after.
- Commit messages: a lower-case area, a colon, a sentence (`tests:` for test infrastructure, `core:` for the library fix).
- `docs/api/` is generated; do not edit it.

## Review Focus

1. **Two fixtures in parallel seeding the same explicit keys on one server.** Each has its own database, so both succeed. Pinned in task 3 (`Parallel_fixtures_with_the_same_keys_are_isolated`).
2. **An insert without a key right after a seed with explicit keys.** It gets max + 1 on every provider, not a duplicate-key error. Pinned in task 3 (`Insert_after_explicit_seed_gets_the_next_key`).
3. **A database with a connection still open when its fixture is disposed.** The drop succeeds and the database is gone. Pinned in task 3 (`Drop_succeeds_with_an_open_connection`).
4. **An invalid `LMG_TEST_PROVIDER`.** Every fixture fails with one `ArgumentException` listing `sqlite, sqlserver, postgres`, not a `TypeInitializationException`. Pinned in task 2 (`Invalid_value_lists_the_valid_ones`, `Current_reads_the_variable_on_each_access`).
5. **Ordering by a nullable value on PostgreSQL.** Nulls come first ascending and last descending, as on SQLite. Pinned in task 6 (`GuardOrderingTests` unchanged on all providers, plus `Nulls_sort_first_ascending_and_last_descending`).

## File Structure

| File | Change | Responsibility |
|---|---|---|
| `Directory.Packages.props` | Modify | Five package versions |
| `LittleMonkeyGene.slnx` | Modify | The new project |
| `tests/LittleMonkeyGene.Testing/LittleMonkeyGene.Testing.csproj` | Create | The helper library |
| `tests/LittleMonkeyGene.Testing/TestProvider.cs`, `TestProviders.cs` | Create | The provider switch |
| `tests/LittleMonkeyGene.Testing/TestImages.cs` | Create | Pinned image tags |
| `tests/LittleMonkeyGene.Testing/TestServers.cs` | Create | One server per process (internal) |
| `tests/LittleMonkeyGene.Testing/TestDatabase.cs` | Create | One fresh database per fixture; connection modes; key sequences |
| `tests/LittleMonkeyGene.Testing/KeySequenceModelCustomizer.cs` | Create | `UseKeySequences()` on SQL Server (internal) |
| `tests/LittleMonkeyGene.Testing/SqlPatterns.cs`, `SkipReasons.cs` | Create | SQL text per provider; skip reasons |
| `tests/LittleMonkeyGene.Core.Tests/Testing/*Tests.cs` | Create | Tests of the helper (inside Core.Tests, so no extra test module) |
| `tests/LittleMonkeyGene.Core.Tests/Sales/SalesDb.cs`, `Ledger/LedgerDb.cs`, `Ledger/Model.cs`, `Shop/ShopDb.cs` | Modify | Through `TestDatabase` |
| Core ad-hoc sites (task 4, 5) | Modify | Through `TestDatabase`, or a model-only comment |
| `src/LittleMonkeyGene.Core/Guards/GuardedKey.cs`, `InProcess/QueryStep.cs` | Modify | Null rank in guarded ordering |
| `docs/real-database-findings.md` | Create | Timings, differences, skips |

---

### Task 1: Check that SQL Server 2025 runs locally

**Files:**
- Create: `docs/real-database-findings.md` (first section only)

- [ ] **Step 1:** In a scratch directory outside the repo (`/tmp/lmg-mssql-check`), create a console app referencing `Testcontainers.MsSql` 4.17.0 and `Microsoft.Data.SqlClient` that starts `mcr.microsoft.com/mssql/server:2025-latest` with Testcontainers, opens a connection, runs `SELECT @@VERSION`, prints it and the start-up time, and disposes the container. Run it on the Mac (Podman machine; `/var/run/docker.sock` already links to it).
- [ ] **Step 2:** If it fails or hangs past 3 minutes, run the same with `mcr.microsoft.com/mssql/server:2022-latest`.
- [ ] **Step 3:** Pick the exact tags to pin (the newest specific tags, not `latest`) for SQL Server 2025, for the 2022 fallback, and for PostgreSQL 18 (`postgres:18.x`), from the registries.
- [ ] **Step 4:** Write `docs/real-database-findings.md` with a heading, a "Local SQL Server" section (machine, image, outcome, start-up time, the error if 2025 failed) and the pinned tags. Delete the scratch directory.
- [ ] **Step 5: Commit**

```bash
git add docs/real-database-findings.md
git commit -m "docs: whether SQL Server 2025 runs under Rosetta in the local container machine, and the pinned image tags"
```

---

### Task 2: The helper project and the provider switch

**Files:**
- Modify: `Directory.Packages.props`, `LittleMonkeyGene.slnx`, `tests/LittleMonkeyGene.Core.Tests/LittleMonkeyGene.Core.Tests.csproj` (reference the helper)
- Create: `tests/LittleMonkeyGene.Testing/LittleMonkeyGene.Testing.csproj`, `TestProvider.cs`, `TestProviders.cs`, `TestImages.cs`, `SkipReasons.cs`
- Test: `tests/LittleMonkeyGene.Core.Tests/Testing/TestProvidersTests.cs`

**Interfaces:**
- Produces (namespace `LittleMonkeyGene.Testing`):
  ```csharp
  public enum TestProvider { Sqlite, SqlServer, PostgreSql }
  public static class TestProviders
  {
      public static TestProvider Parse(string? value);
      public static TestProvider Current { get; }       // Parse(Environment.GetEnvironmentVariable("LMG_TEST_PROVIDER")) on each access
      public static bool IsSqlite { get; }
      public static bool IsSqlServer { get; }
      public static bool IsPostgreSql { get; }
      public static bool IsServer { get; }              // SqlServer or PostgreSql
  }
  public static class SkipReasons
  {
      public const string SqliteLacksApply = "SQLite lacks APPLY; pinned so a provider change shows up.";
      public const string SqliteOnly = "Asserts SQLite behaviour.";
      public const string ServerOnly = "Needs a database-generated concurrency token, which SQLite lacks.";
  }
  internal static class TestImages { internal const string SqlServer = "…"; internal const string SqlServerLocalFallback = "…"; internal const string PostgreSql = "…"; } // tags from task 1
  ```

- [ ] **Step 1: Write the failing tests**

```csharp
[Theory]
[InlineData(null, TestProvider.Sqlite)]
[InlineData("", TestProvider.Sqlite)]
[InlineData("sqlite", TestProvider.Sqlite)]
[InlineData("SqlServer", TestProvider.SqlServer)]
[InlineData("POSTGRES", TestProvider.PostgreSql)]
public void Parse_accepts_the_valid_values(string? value, TestProvider expected) => TestProviders.Parse(value).Should().Be(expected);

[Fact]
public void Invalid_value_lists_the_valid_ones()
// Parse("mysql") throws ArgumentException whose message contains "mysql" and "sqlite, sqlserver, postgres".

[Fact]
public void Current_reads_the_variable_on_each_access()
// Not run in parallel with others ([Collection] with DisableParallelization): save LMG_TEST_PROVIDER, set "postgres" →
// Current == PostgreSql and IsServer; set "bogus" → accessing Current throws ArgumentException (not TypeInitializationException);
// restore the saved value in finally.
```

- [ ] **Step 2: Run to verify they fail**

Run: `dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*TestProvidersTests"`
Expected: compile error (types missing).

- [ ] **Step 3: Create the project, packages and types as specified** (`TestImages` with the tags from task 1).

- [ ] **Step 4: Run to verify they pass, then the whole Core suite on SQLite**

Run: `dotnet test --project tests/LittleMonkeyGene.Core.Tests`
Expected: PASS. Also `dotnet test` lists the same test modules as before (the helper is not a test module).

- [ ] **Step 5: Commit**

```bash
git add Directory.Packages.props LittleMonkeyGene.slnx tests/LittleMonkeyGene.Testing tests/LittleMonkeyGene.Core.Tests
git commit -m "tests: a shared helper project with the LMG_TEST_PROVIDER switch, skip reasons and pinned database images"
```

---

### Task 3: Servers and one fresh database per fixture

**Files:**
- Create: `tests/LittleMonkeyGene.Testing/TestServers.cs`, `TestDatabase.cs`, `KeySequenceModelCustomizer.cs`, `SqlPatterns.cs`
- Test: `tests/LittleMonkeyGene.Core.Tests/Testing/TestDatabaseTests.cs`, `SqlPatternsTests.cs`

**Interfaces:**
- Consumes: task 2.
- Produces:
  ```csharp
  public sealed class TestDatabase : IDisposable, IAsyncDisposable
  {
      public static TestDatabase Create();
      public static Task<TestDatabase> CreateAsync(CancellationToken ct = default);
      public TestProvider Provider { get; }
      public string ConnectionString { get; }
      public DbConnection Connection { get; }
      public DbContextOptionsBuilder<TContext> Use<TContext>(DbContextOptionsBuilder<TContext> builder, bool sharedConnection = false,
          Func<ExecutionStrategyDependencies, IExecutionStrategy>? executionStrategy = null) where TContext : DbContext;
      public DbContextOptionsBuilder Use(DbContextOptionsBuilder builder, bool sharedConnection = false,
          Func<ExecutionStrategyDependencies, IExecutionStrategy>? executionStrategy = null);
      public Task ResetKeySequencesAsync(DbContext context, CancellationToken ct = default);
      public void ResetKeySequences(DbContext context);
  }
  public static class SqlPatterns
  {
      public static string Identifier(string name);
      public static string LimitClause { get; }
  }
  internal static class TestServers { internal static Task<string> ServerConnectionStringAsync(TestProvider provider, CancellationToken ct); }
  ```
  `executionStrategy` is an addition to the interface the other plans were given (optional, trailing, so their calls compile): `LedgerDb` and `ShopDb` build retrying contexts with `RetryOnTransientTestException`, which is set through the provider's options builder today.
- Behaviour:
  - SQLite: `ConnectionString` is `DataSource=lmg-{guid};Mode=Memory;Cache=Shared`; `Connection` is a kept-open `SqliteConnection` to it, which also keeps the database alive; `Use(…, sharedConnection: true)` uses `Connection`, otherwise `ConnectionString`.
  - Servers: `TestServers` returns `LMG_TEST_SQLSERVER` / `LMG_TEST_POSTGRES` when set, else starts the container once per process (`Lazy<Task<…>>`; SQL Server with `ACCEPT_EULA=Y` and a generated SA password, image `TestImages.SqlServer` in CI and `SqlServerLocalFallback` locally only if task 1 found 2025 failing — select by `CI` env var; PostgreSQL with `-c max_connections=500`). `TestDatabase` creates `lmg_{guid:N}` through a server connection (SQL Server retried up to 5 times on `SqlException.Number == 1807`), builds `ConnectionString` with that database, `Pooling=false`, plus `TrustServerCertificate=True;MultipleActiveResultSets=True` on SQL Server; `Connection` is opened lazily.
  - `Use` calls `UseSqlite`/`UseSqlServer`/`UseNpgsql` and sets the execution strategy when given; on SQL Server it also replaces `IModelCustomizer` with `KeySequenceModelCustomizer` (calls `modelBuilder.UseKeySequences()` after the default customizer).
  - `ResetKeySequences(Async)`: for every entity type in `context.Model` whose single key property is an integer generated on add, restart its sequence at max(key) + 1 (SQL Server: `ALTER SEQUENCE … RESTART WITH`; PostgreSQL: `SELECT setval(pg_get_serial_sequence(…), max + 1, false)`); no-op on SQLite.
  - Dispose: close `Connection`, then drop the database by force (servers); SQLite just closes.
  - Database creation sits in one private method (`CreateDatabaseAsync`), so a faster strategy can replace it later.
  - `SqlPatterns.Identifier("Id")` → `"Id"` quoted (`"\"Id\""` on SQLite/PostgreSQL, `"[Id]"` on SQL Server); `LimitClause` → `LIMIT` (SQLite, PostgreSQL) or `(TOP|FETCH NEXT)` (SQL Server).

- [ ] **Step 1: Write the failing tests** (they run on whichever provider is current)

```csharp
[Fact] public async Task Fresh_database_is_empty()
// A tiny test-local DbContext (one entity Item { int Id; string Name }), EnsureCreated, Items.Count() == 0.

[Fact] public async Task Parallel_fixtures_with_the_same_keys_are_isolated()
// Two TestDatabases created and seeded in parallel (Task.WhenAll) with Item { Id = 1 } each: both SaveChanges succeed; each holds one row.

[Fact] public async Task Insert_after_explicit_seed_gets_the_next_key()
// Seed Items 1, 2, 7 with explicit keys, ResetKeySequencesAsync, insert new Item without Id → its Id == 8.

[Fact] public async Task Shared_connection_mode_shares_one_transaction()
// Two contexts from Use(…, sharedConnection: true); BeginTransaction on the first, UseTransaction on the second, insert through the second,
// rollback → no rows.

[Fact] public async Task Drop_succeeds_with_an_open_connection()
// Server providers only (SkipUnless IsServer, Reason ServerOnly-like constant "Drops a server database."): open an extra connection with
// ConnectionString, dispose the TestDatabase → a server connection sees no database of that name; on SQLite skipped.

[Fact] public void SqlPatterns_follow_the_provider()
// Identifier("Id") equals "\"Id\"" when IsSqlite or IsPostgreSql, "[Id]" when IsSqlServer; LimitClause is a valid regex.
```

- [ ] **Step 2: Run to verify they fail**

Run: `dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*TestDatabaseTests"`
Expected: compile error.

- [ ] **Step 3: Implement as specified**

- [ ] **Step 4: Run on every provider**

Run: `dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*TestDatabaseTests"`, then the same with `LMG_TEST_PROVIDER=sqlserver` and with `LMG_TEST_PROVIDER=postgres`.
Expected: PASS on all three (the drop test skipped on SQLite).

- [ ] **Step 5: Commit**

```bash
git add tests/LittleMonkeyGene.Testing tests/LittleMonkeyGene.Core.Tests/Testing
git commit -m "tests: TestDatabase gives each fixture a fresh database on SQLite, SQL Server or PostgreSQL, with a server per test process from Testcontainers"
```

---

### Task 4: Core's connection-string fixtures and ad-hoc sites

**Files:**
- Modify: `tests/LittleMonkeyGene.Core.Tests/Sales/SalesDb.cs` (owns a `TestDatabase`; `ConnectionString` from it; `NewContext` through `Use`; `ResetKeySequences` after the seed; `Dispose` disposes it)
- Modify the sites that pass `Db.ConnectionString` / `db.ConnectionString` to `UseSqlite`: `GuardOwnedTests.cs:20`, `InProcessApiTests.cs:410,419`, `InProcessHopTests.cs`, `InProcessInsertTests.cs`, `ReadFilterTests.cs:122,141`, `RequestScopeTests.cs:242,246`, `ProjectionTests.cs` — each becomes `o => Db.Database.Use(o)` (expose the `TestDatabase` from `SalesDb` as `Database`)
- Model-only sites keep SQLite with a comment `// Model only: no query reaches the database, so the provider does not matter.`: `ApiModelValidatorTests.cs`, `ExposedModelTests.cs`, `GuardGrammarTests.cs`, `GuardPredicateTests.cs:260`, `GuardOrderingTests.cs:213`, `InProcessKeylessTests.cs:23` — confirm each never executes a query; any that does moves to `TestDatabase`
- Modify: `tests/LittleMonkeyGene.Core.Tests/LittleMonkeyGene.Core.Tests.csproj` (provider packages arrive through the helper reference)

**Interfaces:**
- Consumes: task 3.
- Produces: `SalesDb.Database` (`TestDatabase`), `SalesDb.ConnectionString` unchanged in name.

- [ ] **Step 1:** Make the changes.
- [ ] **Step 2: Run on SQLite**

Run: `dotnet test --project tests/LittleMonkeyGene.Core.Tests`
Expected: PASS, same count as before.

- [ ] **Step 3: Run the affected classes on the servers**

Run: `LMG_TEST_PROVIDER=sqlserver dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*InProcessApiTests"` (and `*ReadFilterTests`, `*RequestScopeTests`, `*InProcessHopTests`, `*InProcessInsertTests`, `*GuardOwnedTests`), then with `postgres`.
Expected: PASS, or failures noted for task 8 (do not fix provider differences here unless a fixture is wrong).

- [ ] **Step 4: Commit**

```bash
git add tests/LittleMonkeyGene.Core.Tests
git commit -m "tests: the sales fixture and the Core tests that open their own connections run on any test provider"
```

---

### Task 5: Core's shared-connection fixtures, dates and SQL text

**Files:**
- Modify: `tests/LittleMonkeyGene.Core.Tests/Ledger/LedgerDb.cs` (owns a `TestDatabase`; contexts through `Use(builder, sharedConnection: true, executionStrategy: retrying ? d => new RetryOnTransientTestException(d) : null)`; `ResetKeySequences` after the seed; `JournalStamp` becomes `new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)`)
- Modify: `tests/LittleMonkeyGene.Core.Tests/Shop/ShopDb.cs` (same pattern), `DerivedFilterTests.cs:14,64` (shared connection)
- Modify: `tests/LittleMonkeyGene.Core.Tests/EfTranslationTests.cs:32,47` (`WHERE ""a"".""Id"" = ` → built from `SqlPatterns.Identifier("a")` and `Identifier("Id")`, parameter marker `@\w+` on all three)
- Modify: `tests/LittleMonkeyGene.Core.Tests/ProjectionTests.cs` (`RowLimit()` uses `SqlPatterns.LimitClause`; `LinesFilteredBeforeTheLimit()` and `TenantLiteral()` get a pattern per provider, kept in the test class; `On_sqlite_a_limited_collection_that_selects_a_navigation_does_not_translate` gets `SkipUnless = nameof(TestProviders.IsSqlite)` with `SkipReasons.SqliteLacksApply`, and a sibling test `On_servers_a_limited_collection_that_selects_a_navigation_translates` with `SkipUnless = nameof(TestProviders.IsServer)` asserting the limited projection succeeds and returns the same rows as the unlimited one)

**Interfaces:**
- Consumes: task 3. `LedgerDb.Database` and `ShopDb.Database` (`TestDatabase`) exposed like `SalesDb.Database`.

- [ ] **Step 1:** Make the changes.
- [ ] **Step 2: Run on SQLite**

Run: `dotnet test --project tests/LittleMonkeyGene.Core.Tests`
Expected: PASS, one more test than before (the server sibling, skipped).

- [ ] **Step 3: Run the Ledger, Shop and translation classes on the servers**

Run with `LMG_TEST_PROVIDER=sqlserver` and `postgres`: `--filter-class "*ConcurrencyTests"`, `"*EfTranslationTests"`, `"*ProjectionTests"`, `"*DerivedFilterTests"`, `"*InProcessUpdateDeleteTests"`.
Expected: PASS, or failures noted for task 8. `ConcurrencyTests.ConcurrentWriter` must pass on all three (it joins one transaction across two contexts on the shared connection).

- [ ] **Step 4: Commit**

```bash
git add tests/LittleMonkeyGene.Core.Tests
git commit -m "tests: the ledger and shop fixtures share one connection on any test provider; SQL text checks follow the provider; journal stamps are UTC"
```

---

### Task 6: Guarded ordering ranks nulls itself

**Files:**
- Modify: `src/LittleMonkeyGene.Core/Guards/GuardedKey.cs`, `src/LittleMonkeyGene.Core/InProcess/QueryStep.cs` (the ordering step at `:57-70`)
- Test: `tests/LittleMonkeyGene.Core.Tests/GuardOrderingTests.cs`

**Interfaces:**
- Produces: `internal Expression? GuardedKey.NullRank` — for a key whose type can hold null (a reference type or `Nullable<T>`), `value == null ? 0 : 1` over the guarded value (`KeyBody` before conversion); null otherwise. The ordering step orders by `Rank` (when present), then `NullRank` (when present) in the key's direction, then `KeyBody`. Ascending: nulls first; descending: nulls last, on every provider, matching SQLite and OData's rule. Plan 1 of the `$expand` work orders nested collections through the same `GuardedKey`, so it inherits this.

- [ ] **Step 1: Write the failing test and run the class on PostgreSQL**

```csharp
[Fact]
public async Task Nulls_sort_first_ascending_and_last_descending()
// Orders by o.CustomerId (int?): ascending → order 4 (no customer) first; descending → order 4 last.
```

Run: `LMG_TEST_PROVIDER=postgres dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*GuardOrderingTests" --max-parallel-test-modules 1`
Expected: FAIL — the new test and the existing ones expecting `4, 1, 3, 2` (PostgreSQL sorts nulls last ascending).

- [ ] **Step 2: Implement `NullRank` and use it in the ordering step**

- [ ] **Step 3: Run the class on all three providers, then the Core suite on SQLite**

Expected: PASS everywhere; no other Core test changes result.

- [ ] **Step 4: Commit**

```bash
git add src/LittleMonkeyGene.Core tests/LittleMonkeyGene.Core.Tests/GuardOrderingTests.cs
git commit -m "core: guarded ordering puts nulls first ascending and last descending on every provider, as OData requires; PostgreSQL sorted them last"
```

---

### Task 7: A database-generated concurrency token on real providers

**Files:**
- Modify: `tests/LittleMonkeyGene.Core.Tests/Ledger/Model.cs` (a new entity `Vault { int Id; string Name }` with a `DbSet<Vault> Vaults`; in `OnModelCreating`, by `Database.ProviderName`: SQL Server → shadow `byte[] "RowVersion"` with `IsRowVersion()`; PostgreSQL → shadow `uint "xmin"`, column `xmin`, type `xid`, `ValueGeneratedOnAddOrUpdate()`, `IsConcurrencyToken()`; SQLite → no token), `Ledger/LedgerDb.cs` (seed `Vault { Id = 1, Name = "Main" }`)
- Test: `tests/LittleMonkeyGene.Core.Tests/ConcurrencyTests.cs`

- [ ] **Step 1: Write the tests**, each `[Fact(SkipUnless = nameof(TestProviders.IsServer), SkipType = typeof(TestProviders), Skip = SkipReasons.ServerOnly)]`:

```csharp
Database_token_is_read_and_changes_on_update()
// ConcurrencyTokenOf<Vault> after a read is non-null; after UpdateAsync of Name the returned token differs from the read one.
Stale_database_token_is_PreconditionFailed()
// UpdateAsync with the token read before another update → ProblemKind.PreconditionFailed, message "The entity was changed by someone else since it was read."
Database_token_is_read_inside_a_projection()
// WithConcurrencyTokens() on Query<Vault>() gives the same token as ConcurrencyTokenOf.
```

- [ ] **Step 2: Run on the servers to verify they fail, then implement the model change, then run again**

Run: `LMG_TEST_PROVIDER=sqlserver … --filter-class "*ConcurrencyTests"`, same for `postgres`.
Expected after the model change: PASS on both; on SQLite the three are skipped and the rest unchanged.

- [ ] **Step 3: Commit**

```bash
git add tests/LittleMonkeyGene.Core.Tests
git commit -m "tests: a database-generated row version on SQL Server and xmin on PostgreSQL, read, checked and projected as a concurrency token"
```

---

### Task 8: The whole Core suite on all three providers

**Files:**
- Modify: Core tests as needed; `docs/real-database-findings.md`

- [ ] **Step 1: Run each provider and time it**

```bash
time dotnet test --project tests/LittleMonkeyGene.Core.Tests
time LMG_TEST_PROVIDER=sqlserver dotnet test --project tests/LittleMonkeyGene.Core.Tests --max-parallel-test-modules 1
time LMG_TEST_PROVIDER=postgres dotnet test --project tests/LittleMonkeyGene.Core.Tests --max-parallel-test-modules 1
```

- [ ] **Step 2: Sort every failure into one of four kinds and act**
  - **Fixture or test wrong for the provider** (data where providers disagree on collation, case, trailing spaces; date precision; a hard-coded SQL fragment): change the test data or state the per-provider expectation, keeping the test's point. Commit per area: `tests: <class> states <what> per provider`.
  - **SQLite-only by nature**: `SkipUnless = nameof(TestProviders.IsSqlite)` with a `SkipReasons` constant.
  - **Small library bug**: fix it in `src` with the failing test as proof; commit as `core: …`.
  - **Library bug too large for this work**: stop and ask the user to create the issue (or create it with `gh issue create --title "<provider>: <what fails>" --body "<test, error, cause>"` when the user has said so), then skip the test on that provider with the issue URL in the reason.
  - Expected candidates: `ConcurrencyTests.Token_from_an_update_is_the_stored_one…` (`DateTime` precision on PostgreSQL), any ordering or comparison of strings, the save-failure tests (constraint names in messages are the library's own, so they should pass).
- [ ] **Step 3: Re-run all three until green** (passes and stated skips only).
- [ ] **Step 4: Update `docs/real-database-findings.md`**: a "Core" section with each provider's wall-clock time and test count from step 1 (and after fixes), each per-provider expectation with its reason, each skip with its reason or issue, each library fix with its commit. If a provider's Core run alone is longer than 5 minutes, say so: plan 2's CI estimate depends on it, and the design's 15-minute rule applies to the whole CI job.
- [ ] **Step 5: Whole-repo check on SQLite**

Run: `dotnet build` (0 warnings) and `dotnet test` (all projects pass, same module list as on `main`).

- [ ] **Step 6: Commit**

```bash
git add docs/real-database-findings.md tests src
git commit -m "docs: the Core suite on SQLite, SQL Server and PostgreSQL: timings, differences and skips"
```
