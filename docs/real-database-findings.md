# Real database tests: findings

## Local SQL Server

- Machine: Apple Silicon (arm64) Mac, Podman 5.x machine (applehv, rootful, Rosetta enabled, about 3.5 GB memory), reached through the Docker socket link. SQL Server images are x64 only, so they run under Rosetta.
- Tooling: Testcontainers.MsSql 4.17.0, Microsoft.Data.SqlClient, .NET 11 SDK; a throwaway console app started the container, opened a connection and ran `SELECT @@VERSION`.

| Image | Outcome | Start-up | Version |
| --- | --- | --- | --- |
| `mcr.microsoft.com/mssql/server:2025-latest` | Failed: the container exited with code 133 within about 2 seconds | not applicable | not applicable |
| `mcr.microsoft.com/mssql/server:2025-CU11-ubuntu-24.04` (pinned tag, re-checked) | Failed in the same way | not applicable | not applicable |
| `mcr.microsoft.com/mssql/server:2022-latest` | Worked | about 14 s (about 25 s including the first image start and dispose) | 16.0.4315.2 (RTM-CU27-GDR), Developer Edition, Ubuntu 22.04 |
| `mcr.microsoft.com/mssql/server:2022-CU27-ubuntu-22.04` (pinned tag) | Worked | about 18 s | 16.0.4295.3 (RTM-CU27), Developer Edition, Ubuntu 22.04 |

The error from SQL Server 2025 under Rosetta:

```
assertion failed [x86_avx_state_ptr->xsave_header.xfeatures == kSupportedXFeatureBits]:
(ThreadContextSignals.cpp:414 rt_sigreturn)
```

The process aborts in Rosetta's AVX state handling (signal return), so SQL Server 2025 does not run on this setup. SQL Server 2022 runs, and SQL Server 2025 needs a native x64 host (for example CI on a Linux x64 runner).

## Pinned image tags

Chosen from the registries' tag lists on 2026-12-06 (newest specific tags, not `latest`):

- SQL Server 2025: `mcr.microsoft.com/mssql/server:2025-CU11-ubuntu-24.04` (Microsoft Container Registry; does not run locally under Rosetta)
- SQL Server 2022 (local fallback): `mcr.microsoft.com/mssql/server:2022-CU27-ubuntu-22.04` (Microsoft Container Registry; verified locally). Newer GDR-only security builds exist (`2022-CU27-GDR2-ubuntu-22.04`) but were not tested.
- PostgreSQL 18: `postgres:18.7` (Docker Hub; `18.7-bookworm` is the same release pinned to Debian 12)

## Core

The whole `LittleMonkeyGene.Core.Tests` suite ran on each provider on 2026-12-06, on the local machine described above (SQL Server 2022-CU27 under Rosetta, PostgreSQL 18.7, both through Testcontainers on Podman). Commands:

```bash
time dotnet test --project tests/LittleMonkeyGene.Core.Tests
time LMG_TEST_PROVIDER=sqlserver dotnet test --project tests/LittleMonkeyGene.Core.Tests --max-parallel-test-modules 1
time LMG_TEST_PROVIDER=postgres dotnet test --project tests/LittleMonkeyGene.Core.Tests --max-parallel-test-modules 1
```

| Provider | Wall-clock (already built) | Tests | Passed | Skipped | Failed |
| --- | --- | --- | --- | --- | --- |
| SQLite (in memory) | about 2.6 s | 472 | 467 | 5 | 0 |
| SQL Server 2022 | about 40 s, of which about 15 s is the container start | 472 | 471 | 1 | 0 |
| PostgreSQL 18.7 | about 9.5 s | 472 | 471 | 1 | 0 |

The first whole-suite run on each provider was already green, because the earlier tasks of this work ran each fixture's classes on both servers while moving them onto the shared helper, and fixed what failed there. The figures are the same before and after this task; a second run of each gave the same counts and times within a second. No provider's Core run comes near 5 minutes. One SQL Server container and one PostgreSQL container are started per test process and removed by Testcontainers afterwards; each fixture gets its own database on that server.

### Skips

| Test | Runs on | Reason |
| --- | --- | --- |
| `ProjectionTests.On_sqlite_a_limited_collection_that_selects_a_navigation_does_not_translate` | SQLite | SQLite lacks APPLY; pinned so a provider change shows up. |
| `ProjectionTests.On_servers_a_limited_collection_that_selects_a_navigation_translates` | SQL Server, PostgreSQL | The server sibling of the test above: the limited collection translates there. |
| `ConcurrencyTests.Database_token_is_read_and_changes_on_update`, `Database_token_is_read_inside_a_projection`, `Stale_database_token_is_PreconditionFailed` | SQL Server, PostgreSQL | They need a database-generated concurrency token (`rowversion`, `xmin`), which SQLite lacks. |
| `TestDatabaseTests.Drop_succeeds_with_an_open_connection` | SQL Server, PostgreSQL | It drops a server database, which SQLite does not have. |

No test is skipped for a library bug, so no issue was needed.

### Per-provider expectations

- SQL text checks (`EfTranslationTests`, `ProjectionTests`) build their patterns from `SqlPatterns.IdentifierPattern`: SQL Server quotes with brackets, SQLite and PostgreSQL with double quotes, and Npgsql leaves an identifier bare when it needs no quoting (EF's lower-case table aliases such as `a`), so on PostgreSQL such a name is matched unquoted. The row-limit check matches `ROW_NUMBER() OVER(PARTITION BY`, which all three providers emit for a limited collection inside a projection.
- The ledger's journal stamp is a UTC `DateTime`, because Npgsql writes only UTC values to `timestamp with time zone`. SQLite and SQL Server do not keep the kind: the value comes back as `Unspecified`, so a concurrency token built from the UTC value (its round-trip text ends in `Z`) never equals the token of the stored value. `ConcurrencyTests.Token_from_an_update_is_the_stored_one_when_the_store_changes_the_value` therefore reads the token a client would have read from the store rather than building it from the constant; it still checks that the token returned by an update is the stored one. This is a provider difference, not a library bug: a client always sends back a token it read.
- On the servers the `Vault` entity of the ledger model has a database-generated shadow token (`rowversion` on SQL Server, `xmin` on PostgreSQL). The tests read it with `WithConcurrencyTokens`; `ConcurrencyTokenOf` refuses shadow tokens by design.

### Library fixes

- Guarded ordering ranks nulls itself, so nulls sort first ascending and last descending on every provider, as OData requires. PostgreSQL sorted them last ascending, which `InProcessApiTests.Ordering_is_guarded` and `GuardOwnedTests.Owned_member_behind_a_hidden_reference_ranks_last` showed. Commit 80e1dd9, with a CHANGELOG entry.
