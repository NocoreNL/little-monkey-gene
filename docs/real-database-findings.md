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
| SQLite (in memory) | about 2.6 s | 549 | 532 | 17 | 0 |
| SQL Server 2022 | about 40 s, of which about 15 s is the container start | 549 | 535 | 14 | 0 |
| PostgreSQL 18.7 | about 9.5 s | 549 | 535 | 14 | 0 |

The wall-clock figures predate the OData expand work (multi-hop `ApiQuery`, nested options and counts, the nested-limit probes); the test counts include it and the small items of the `$expand` reviews (549 tests, against the 472 first measured). The first whole-suite run on each provider was already green, because the earlier tasks of this work ran each fixture's classes on both servers while moving them onto the shared helper, and fixed what failed there. When the timings were measured, a second run of each gave the same counts and times within a second; the counts in the table are from the latest run. No provider's Core run comes near 5 minutes. One SQL Server container and one PostgreSQL container are started per test process and removed by Testcontainers afterwards; each fixture gets its own database on that server.

### Skips

| Test | Skipped on | Reason |
| --- | --- | --- |
| `ProjectionTests.On_sqlite_a_limited_collection_that_selects_a_navigation_does_not_translate` | SQL Server, PostgreSQL | SQLite lacks APPLY; pinned so a provider change shows up. |
| `ProjectionTests.On_servers_a_limited_collection_that_selects_a_navigation_translates` | SQLite | The server sibling of the test above: the limited collection translates there. |
| `NestedLimitProbeTests.On_sqlite_a_limited_collection_that_selects_a_navigation_does_not_translate`, `On_sqlite_a_limited_collection_with_an_unlimited_collection_below_does_not_translate`, `On_sqlite_a_limited_collection_that_selects_a_reference_does_not_translate` | SQL Server, PostgreSQL | EF-level probes of the nested shapes SQLite cannot translate (it lacks APPLY). |
| `NestedLimitProbeTests.On_servers_a_limited_collection_that_selects_a_navigation_is_limited_in_sql`, `On_servers_a_limited_collection_with_an_unlimited_collection_below_is_limited_in_sql`, `On_servers_a_limited_collection_that_selects_a_reference_is_limited_in_sql` | SQLite | The server siblings: the same shapes translate and are limited in SQL (`ROW_NUMBER`, or `APPLY` / `LATERAL` with `TOP`, `FETCH NEXT` or `LIMIT`). |
| `ProjectionTests.On_sqlite_the_projection_fails_exactly_where_a_lateral_join_is_needed` (10 cases) | SQL Server, PostgreSQL | SQLite fails with the APPLY error exactly for the shapes `ProjectionBuilder.NeedsLateralJoin` reports. |
| `ProjectionTests.On_servers_every_probed_shape_is_limited_through_the_projection` (8 cases) | SQLite | The server sibling: every probed shape that cuts a collection is limited in SQL through the projection. |
| `ConcurrencyTests.Database_token_is_read_and_changes_on_update`, `Database_token_is_read_inside_a_projection`, `Stale_database_token_is_PreconditionFailed`, `Shadow_token_is_refused_by_ConcurrencyTokenOf` | SQLite | They need a database-generated concurrency token (`rowversion`, `xmin`), which SQLite lacks. |
| `ExpandProviderTests.On_sqlite_collections_with_a_navigation_below_are_windowed_in_memory`, `Forced_on_sqlite_a_navigation_below_an_expanded_collection_fails`, `Sqlite_listed_as_a_lateral_join_provider_fails_as_forced_on` | SQL Server, PostgreSQL | They pin SQLite's behaviour (no `APPLY`: the in-memory window, and the `500` when the database path is forced or SQLite is added to `LateralJoinProviders`), skipped on the servers so that a provider change shows up. |
| `ExpandProviderTests.On_servers_expanded_collections_are_limited_in_the_database_by_default`, `On_servers_the_in_memory_window_matches_the_sql_window`, `On_servers_a_provider_left_out_of_the_lateral_join_providers_is_limited_in_memory` | SQLite | They need `APPLY` or `LATERAL` to see the servers' limit in SQL, or its absence when the server is left out of `LateralJoinProviders`. |
| `TestDatabaseTests.Drop_succeeds_with_an_open_connection` | SQLite | It drops a server database, which SQLite does not have. |

No test is skipped for a library bug, so no issue was needed.

### Per-provider expectations

- SQL text checks (`EfTranslationTests`, `ProjectionTests`) build their patterns from `SqlPatterns.IdentifierPattern`: SQL Server quotes with brackets, SQLite and PostgreSQL with double quotes, and Npgsql leaves an identifier bare when it needs no quoting (EF's lower-case table aliases such as `a`), so on PostgreSQL such a name is matched unquoted. The pattern takes the quoting from the provider's own `ISqlGenerationHelper.DelimitIdentifier`, so a lower-case reserved word such as `order` or `user` is quoted on PostgreSQL too. The row-limit check matches `ROW_NUMBER() OVER(PARTITION BY`, which all three providers emit for a limited collection inside a projection.
- The ledger's journal stamp is a UTC `DateTime`, because Npgsql writes only UTC values to `timestamp with time zone`. SQLite and SQL Server do not keep the kind: the value comes back as `Unspecified`, so a concurrency token built from the UTC value (its round-trip text ends in `Z`) never equals the token of the stored value. `ConcurrencyTests.Token_from_an_update_is_the_stored_one_when_the_store_changes_the_value` therefore reads the token a client would have read from the store rather than building it from the constant; it still checks that the token returned by an update is the stored one. This is a provider difference, not a library bug: a client always sends back a token it read.
- On the servers the `Vault` entity of the ledger model has a database-generated shadow token (`rowversion` on SQL Server, `xmin` on PostgreSQL). The tests read it with `WithConcurrencyTokens`; `ConcurrencyTokenOf` refuses shadow tokens by design, which `InProcessUpdateDeleteTests.ConcurrencyTokenOf_refuses_a_shadow_token` already pins on every provider (`Posting`'s shadow `Stamp`) and `ConcurrencyTests.Shadow_token_is_refused_by_ConcurrencyTokenOf` pins on the servers for the database-generated token (an `InvalidOperationException` that names the token and points to `WithConcurrencyTokens`).

### Library fixes

- Guarded ordering ranks nulls itself, so nulls sort first ascending and last descending on every provider, as OData requires. PostgreSQL sorted them last ascending, which `InProcessApiTests.Ordering_is_guarded` and `GuardOwnedTests.Owned_member_behind_a_hidden_reference_ranks_last` showed. Commit 80e1dd9, with a CHANGELOG entry.

## Adapters and end-to-end: how the runs were made

The OData, GraphQL and end-to-end suites ran on each provider on 2026-12-06, on the same machine and containers as the Core runs above, one project per run and one server container at a time:

```bash
dotnet test --project tests/LittleMonkeyGene.<Project>.Tests
LMG_TEST_PROVIDER=sqlserver dotnet test --project tests/LittleMonkeyGene.<Project>.Tests --max-parallel-test-modules 1
LMG_TEST_PROVIDER=postgres dotnet test --project tests/LittleMonkeyGene.<Project>.Tests --max-parallel-test-modules 1
```

Times are wall-clock with the projects already built; on SQL Server about 15 s of each run is the container start, on PostgreSQL a few seconds. The Core suite was rerun with them and gave the figures in the Core section again (SQLite about 3 s, SQL Server about 41 s, PostgreSQL about 10 s).

Candidates checked explicitly on the servers, with no change needed:

- The sample's supplier codes `A/B` and `O'Brien` under SQL Server's case-insensitive default collation: the two codes differ in more than case, and no test reads a supplier by a key that differs from a stored one only in case, so every key read, insert conflict, update and delete of a supplier behaves as on SQLite.
- `decimal` properties without a store type (the GraphQL `Sample.Decimal`, the GraphQL test shop's prices and totals, the Core ledger's amounts): EF Core warns on SQL Server that they become `decimal(18,2)`. Every value the tests write has at most two decimals, so nothing is truncated; the warning is left as it is.
- `DateTime` precision in tokens: no OData or GraphQL model uses a `DateTime` concurrency token. The one in Core (the journal stamp) is covered in the Core section above.
- Tests that seed explicit keys through the OData test host's services (`ReadTests.Reference_navigation_to_a_hidden_target_is_204`, `InsertTests.Failed_read_back_after_commit_is_201_without_body_and_logged` and `After_commit_hook_that_throws_is_logged_once_and_the_insert_still_answers_201`, `PatchTests.Failed_read_back_after_an_update_is_204_and_logged`) do not reset key sequences. None of them then inserts through the API into a table it seeded with explicit keys (the inserts go to `Products`, which those tests seed with none), so no key collides on the servers. `ReadTests.Orderby_through_navigation_does_not_sort_on_a_hidden_category` seeds explicit keys into the sample factory's database after its reset and inserts nothing afterwards.

## OData

| Provider | Wall-clock (already built) | Tests | Passed | Skipped | Failed |
| --- | --- | --- | --- | --- | --- |
| SQLite (in memory) | about 3.5 s | 625 | 597 | 28 | 0 |
| SQL Server 2022 | about 37 s | 625 | 600 | 25 | 0 |
| PostgreSQL 18.7 | about 13 s | 625 | 599 | 26 | 0 |

The figures are those of the run after the small items of the `$expand` reviews (the 461 tests of the first whole-suite run grew with the ETag, navigation-path and `$expand` tests). The first whole-suite run on each server was already green (460 tests before `ProviderHostTests.Bug_skip_reasons_link_an_issue` was added; SQL Server 35 s, PostgreSQL 9 s).

### Skips

| Test | Skipped on | Reason |
| --- | --- | --- |
| The published and in-process smoke scenarios (`SmokeScenarios`, 23 cases, among them the new `Expand_with_nested_options`) | every provider | They run only against a published sample (reachable, AOT or with data), as before this work. |
| `ETagReadTests.Database_generated_token_gives_an_etag_that_changes_on_update`, `Stale_database_generated_token_is_412` | SQLite | They need a database-generated concurrency token (`rowversion`, `xmin`), which SQLite lacks. |

### Per-provider expectations

- The one SQL text check (`FilterTranslatorTests`) builds the table name with `SqlPatterns.Identifier`.
- On the servers the ledger's `Branch` has a database-generated shadow token (`rowversion` on SQL Server, `xmin` on PostgreSQL), so the ETag tests above run there.
- Expanded collections with a navigation below them are windowed in memory on SQLite (it is not in `ODataOptions.LateralJoinProviders`, so `LimitNestedCollectionsInDatabase` left at `null` limits in memory there) and limited in SQL on SQL Server and PostgreSQL (`APPLY` / `LATERAL`); the tests that assert one path say so in their names and are skipped elsewhere, and every test that asserts results gives the same body on all three.

No library fix and no issue came from this suite.

## GraphQL

| Provider | Wall-clock (already built) | Tests | Passed | Skipped | Failed |
| --- | --- | --- | --- | --- | --- |
| SQLite (in memory) | about 17 s | 642 | 623 | 19 | 0 |
| SQL Server 2022 | about 35 s | 642 | 618 | 24 | 0 |
| PostgreSQL 18.7 | about 22 s | 642 | 617 | 25 | 0 |

The 632 first measured corrected a count of 631 that had been stale since the parity test was added (21a7cd7); `GraphQLOptions.LateralJoinProviders` (its decision, defaults, validation and log, and the two provider tests in the Skips table) then added 10, so the project has 642 tests on every provider. The first whole-suite run failed two cases on each server (SQL Server 37 s, PostgreSQL 16 s): `PagingTests.Nullable_column_is_ordered_by_its_null_rank_first` (ascending and descending), a per-provider expectation described below.

### Skips

| Test | Skipped on | Reason |
| --- | --- | --- |
| The published and in-process smoke scenarios (`SmokeScenarios`, 12 cases) | every provider | They run only against a published sample (reachable, AOT or with data), as before this work. |
| `ConcurrencyTokenFieldTests.Database_generated_token_round_trips` | SQLite | It needs a database-generated concurrency token, which SQLite lacks. |
| `ScalarTests.Ordering_by_span_and_when_works_on_servers` (4 cases) | SQLite | SQLite stores `TimeSpan` and `DateTimeOffset` as text and EF Core cannot order by them. |
| `ScalarTests.Ordering_sqlite_cannot_translate_is_INTERNAL` (2 cases) | SQL Server, PostgreSQL | Its sibling: it pins SQLite's refusal, so a provider change shows up. |
| `NestingTests.Forced_on_SQLite_nested_lists_of_scalars_are_limited_in_sql`, `Forced_on_SQLite_a_navigation_below_a_nested_list_answers_INTERNAL`, `Automatic_on_SQLite_nested_lists_are_loaded_in_full_and_navigations_below_them_work` (3 tests in 3 host variants) | SQL Server, PostgreSQL | They assert how nested-list limits behave on SQLite, which lacks APPLY; `ProviderHostTests.Nested_lists_are_limited_in_sql_by_default_on_servers` covers the servers. |
| `ProviderHostTests.Sqlite_listed_as_a_lateral_join_provider_answers_INTERNAL_as_forced_on` | SQL Server, PostgreSQL | It pins SQLite's behaviour when it is added to `GraphQLOptions.LateralJoinProviders` (no `APPLY`: the same `INTERNAL` as forcing `LimitNestedCollectionsInDatabase = true`), skipped on the servers so that a provider change shows up; `SkipReasons.SqliteLacksApply`. |
| `ProviderHostTests.On_servers_a_provider_left_out_of_the_lateral_join_providers_loads_nested_lists_in_full` | SQLite | It needs `APPLY` or `LATERAL` to see the default run limit in SQL, and their absence when the running server is removed from `GraphQLOptions.LateralJoinProviders`, with the same results; `SkipReasons.ServerApplyBehaviour`. |

### Per-provider expectations

- `PagingTests.Nullable_column_is_ordered_by_its_null_rank_first` matched the `ORDER BY` with SQLite's quoting (`"p"."ReplacedById"`). SQL Server writes `[p].[ReplacedById]` and PostgreSQL `p."ReplacedById"` (Npgsql leaves the lower-case alias bare). The pattern is now built from `SqlPatterns.IdentifierPattern`; the shape it checks (the null rank first, then the column, then the key, in the requested direction) is the same on every provider. Commit 115cac3.
- `PagingTests.Total_count_runs_only_when_selected` matches `COUNT(` without regard to case, because Npgsql writes `count(*)::int`; the number of commands is the same on every provider.
- The seed's `DateTimeOffset` values are UTC, because Npgsql writes only UTC values to `timestamp with time zone`.
- On the servers nested lists are limited in SQL with a `ROW_NUMBER() OVER(PARTITION BY ...)` window by default; on SQLite they are loaded in full (`ProviderHostTests`).
- On the servers the ledger's `Branch` has a database-generated shadow token, so the token round-trip test runs there.

No library fix came from this suite.

## End-to-end

| Provider | Wall-clock (already built) | Tests | Passed | Skipped | Failed |
| --- | --- | --- | --- | --- | --- |
| SQLite (in memory) | about 2 s | 12 | 12 | 0 | 0 |
| SQL Server 2022 | about 10 s | 12 | 12 | 0 | 0 |
| PostgreSQL 18.7 | about 5 s | 12 | 12 | 0 | 0 |

The first run on each provider was already green. The seed uses generated keys only, so no key sequence needs a reset. No skips, no per-provider expectations, no library fixes.

### IDENTITY keys on SQL Server

Every other fixture's SQL Server context replaces IDENTITY with key sequences (`TestDatabase.Use`, `KeySequenceModelCustomizer`), so that seeds can insert explicit keys. Most applications have IDENTITY keys, and SQL Server refuses an explicit value for one ("Cannot insert explicit value for identity column"), so a library bug that sent one would go unnoticed there. [Issue 19](https://github.com/NocoreNL/little-monkey-gene/issues/19) added `Use(..., keySequences: false)`, which keeps IDENTITY, and runs these fixtures with it:

- The end-to-end fixtures (`EndToEndTests`, `InProcessEndToEndTests`), whose seeds already left every key to the database: in-process inserts, updates and deletes. `EndToEndTests.Inserts_get_keys_from_identity_columns` checks that the key column is IDENTITY (`TestDatabase.IsIdentityKeyAsync`, through `COLUMNPROPERTY`).
- `ShopFactory.StartWithIdentityKeysAsync` in the OData and GraphQL tests, which seeds one category with a generated key: `IdentityKeyTests` posts and patches products through OData, and creates and updates them through GraphQL's `createProduct` and `updateProduct`. The update runs the sample's `ProductAudit` step, which inserts an audit entry, also on an IDENTITY key.

They passed on every provider on the first run; no library bug was found.

## Whole suite: CI and local durations

### CI

Last green CI run that is recorded here (run 47641331648 on draft pull request 17, 2026-12-06, before the `$expand` work): the whole suite, 1800 tests, on each provider. The CI minimum has followed the growing total since (see the closing paragraph).

| Job | Provider | Duration | Passed | Skipped | Failed |
| --- | --- | --- | --- | --- | --- |
| `build` | SQLite (in memory), with coverage, SonarCloud, pack | 2 min 28 s | 1753 | 47 | 0 |
| `test-provider (sqlserver)` | SQL Server 2025 container | 7 min 45 s | 1754 | 46 | 0 |
| `test-provider (postgres)` | PostgreSQL 18.7 container | 2 min 53 s | 1753 | 47 | 0 |

The two provider jobs run in parallel with `build` and with each other. Both are under the 15-minute limit set in the plan, so the optional work on faster database creation (task 4) was not done: there was nothing to win that the limit asked for.

### Local

`build/test-providers.sh all` on the machine described at the top (SQL Server 2022-CU27 under Rosetta, PostgreSQL 18.7, projects already built), run on 2026-12-07 after the operations in Core and the in-process API (2314 tests on every provider):

| Provider | Duration | Passed | Skipped | Failed |
| --- | --- | --- | --- | --- |
| SQLite (in memory) | 33 s | 2249 | 65 | 0 |
| SQL Server 2022 | 2 min 10 s | 2250 | 64 | 0 |
| PostgreSQL 18.7 | 50 s | 2248 | 66 | 0 |

All three together take about 3.5 minutes. The projects run one at a time on a provider (`--max-parallel-test-modules 1`), each with its own server container. These local timings are not comparable with CI's: CI runs SQL Server 2025 natively on x64 runners, while the local runs use SQL Server 2022 under Rosetta on Apple Silicon.

The review fixes after these runs added 10 tests (6 on guarded ordering's null rank, 3 on the shared container start, 1 on the server-level connection string), the follow-ups after the merge added 5 more (1 on descending guarded ordering through a missing reference, 3 on `SqlPatterns` quoting reserved words and escaping, 1 on `ConcurrencyTokenOf` refusing a database-generated shadow token), and the OData expand work (multi-hop `ApiQuery`, nested options and counts, and the probes of which nested limits SQLite translates and the servers limit in SQL) added 61 more. The OData navigation paths (reads through keys, collections and references of any length, and `ODataOptions.MaxPathNavigations`) then added 26 more, with no new skip on any provider, so the suite had 1902 tests on every provider. The `$expand` work (nested options, refusals, the SQLite in-memory fallback, paging with nested next links, the caps, and the filter-coverage, parity and smoke tests) added 104 more, so the suite had 2006 tests on every provider. The fixes of the final `$expand` review (`$this` in nested next links, the outer `$it` in a nested `$orderby`, the worst-case check before the anchor, a nested link with `$skip` and `$top`, and the archived category through `Product.Category`) added 8 more, with no new skip on any provider, so the suite had 2014 tests on every provider. The small items the reviews left (a denied middle hop, the key ordering of a page left to the caller, pinned refusal messages, percent-encoded `*` and `$levels`, comparison chains in a nested filter's depth, `$this` through a navigation and inside a lambda in nested next links, a loud failure for a node a link cannot rewrite, a request path with a trailing slash, a derived runtime type's key, the entity cap on a key read, its saturation and its cut with `$top`, links planned only for the entities a cut page keeps, and the SQL limit matched only in a limit position) added 28 more, with no new skip on any provider, so the suite had 2042 tests on every provider. The fixes of the PR 21 review (`$expand` of a navigation Core cannot project or of a type whose key has no setter, inserts through the precompiled factory, the restored refusal of a navigation in `$select` without `$expand`, `$ref` and `$count` with `$select`, `ODataOptions.LateralJoinProviders` with its decision, validation and log, a registration the projection cannot set, an entry with only the factory expression, and duplicate expand terms) added 30 more, with one new skip on each provider (the SQLite-only `Sqlite_listed_as_a_lateral_join_provider_fails_as_forced_on` on the servers, the server-only `On_servers_a_provider_left_out_of_the_lateral_join_providers_is_limited_in_memory` on SQLite), so the suite had 2072 tests on every provider. `GraphQLOptions.LateralJoinProviders`, the GraphQL counterpart of the OData option (its decision, defaults, validation and event 205), added 10 more, with one new skip on each provider (the SQLite-only `Sqlite_listed_as_a_lateral_join_provider_answers_INTERNAL_as_forced_on` on the servers, the server-only `On_servers_a_provider_left_out_of_the_lateral_join_providers_loads_nested_lists_in_full` on SQLite), so the suite had 2082 tests on every provider. The review fix that makes the `$expand` translator refuse a too-deep or too-wide clause as it walks (two tests on the depth and count limits at the translator, with no new skip) brought it to 2084. The operations in Core and the in-process API (the operation interfaces and contexts, functions and composable functions, actions as one unit of work with their retries and after-commit work, the operation table, the generator's discovery, registrations and typed methods, analyzers LMG020 to LMG030, the startup warning for operations without an authorizer, and the sample's operations) added 230 more, with no new skip on any provider, so the suite had 2314 tests on every provider. The local runs above passed everything: SQLite 2249 passed and 65 skipped, SQL Server 2022 2250 and 64, PostgreSQL 18.7 2248 and 66. The fixes of the review of the sample's operations (a failed read through `ctx.Api` failing its function, two of them, the sample's anonymous `CategorySummary` and `ArchiveDiscontinued`, and the library namespace kept as the library's) added 5 more, with no new skip, so the suite had 2319 tests on every provider. The OData operations (functions over `GET` with inline and aliased parameters, actions over `POST` with JSON bodies and `If-Match`, operations bound to entities, collections and navigation paths, composable results with every query option, complex-type, primitive and collection results, `$metadata` with `Core.DefaultNamespace`, and the smoke scenarios for `PriceCount`, `CheapProducts`, `CategorySummary` and `Discontinue`) added 131 more, with no new skip that depends on the provider, so the suite had 2450 tests on every provider. The local run of `build/test-providers.sh all` passed everything: SQLite 2381 passed and 69 skipped, SQL Server 2022 2382 and 68, PostgreSQL 18.7 2380 and 70. The GraphQL operations (functions as `Query` fields and actions as `Mutation` fields with their naming rule, flat arguments and `input` types with the key and the concurrency token, record object and input types, composable functions as connections and `after` without `order` refused on one that orders itself, the startup checks on colliding names, the answer of a committed action whose selection cannot be read in full, and the parity of the sample's operations through OData, GraphQL and the typed in-process methods) added 103 more, with no new skip on any provider, so the suite had 2553 tests on every provider. The fixes of the final review of the operations (auto-included navigations left unloaded by every read, `IgnoreQueryFilters` refused in a composable function, public fields of parameter and result records checked by LMG023 and LMG024, and query results over a type that is not an exposed entity refused at model build) added 23 more, with no new skip on any provider, so the suite had 2576 tests on every provider. The local run of `build/test-providers.sh all` passed everything: SQLite 2507 passed and 69 skipped, SQL Server 2022 2508 and 68, PostgreSQL 18.7 2506 and 70. The follow-ups of the operations (the SDL endpoint pinned outside development, LMG031 on typed in-process methods that would collide, path-bound actions located through the walked path and a `Target` refused where it cannot apply, parameter aliases pinned as refused in `$filter`, the operations-without-authorizer warning logged once per model, and the clean-ups of the final review: only `OperationArgumentException` answered as a bad argument by OData and GraphQL, the exception a failed read replaces logged at Debug as event 5, and the parity of `CategoryStats.AveragePrice` within `1e-9`) added 22 more, with no new skip on any provider, so the suite had 2598 tests on every provider. The fixes of the final review of the follow-ups (a `Target`'s locate ordered by key before it reads two rows, pinned with EF Core's row-limit-without-ordering warning thrown) added 1 more, with no new skip on any provider, so the suite has 2599 tests on every provider. The local run of `build/test-providers.sh all` passed everything: SQLite 2530 passed and 69 skipped, SQL Server 2022 2531 and 68, PostgreSQL 18.7 2529 and 70. The exposure rules of `IConfigureApi` (hidden sets, nested-only sets and hidden navigations in Core, the in-process API, OData and GraphQL, analyzers LMG032 and LMG033, the Shop sample's configuration and its parity test across the three surfaces, the audit step rolled back with its update, and the expand coverage of filtered references from an unfiltered root moved to the sales model) added 117 more, with no new skip on any provider, so the suite has 2716 tests on every provider. The local run of `build/test-providers.sh all` passed everything: SQLite 2647 passed and 69 skipped, SQL Server 2022 2648 and 68, PostgreSQL 18.7 2646 and 70. The fixes of the final review of the exposure rules (a navigation hidden on its declaring type dropped on every derived registration, `Hide<Derived>` refused when a base type registers it, analyzer LMG037 for `IConfigureApi` of another context, and LMG033 on a navigation to a derived type without a set) added 12 more (4 in Core, 2 in OData, 6 in the generators), with no new skip on any provider, so the suite has 2728 tests on every provider. The local run of `build/test-providers.sh all` passed everything: SQLite 2659 passed and 69 skipped, SQL Server 2022 2660 and 68, PostgreSQL 18.7 2658 and 70. Generated operation tables turning an `ArgumentException` of an argument record's constructor into a bad argument (`OperationArgumentException.Guard`, the sample's `RestockArgs` refusing a quantity that is not positive, and its `400` and `INVALID_ARGUMENT` with the record's message) added 7 more (2 in Core, 1 in the generators, 1 in OData, 3 in GraphQL), with no new skip on any provider, so the suite has 2735 tests on every provider. The local run of `build/test-providers.sh all` passed everything: SQLite 2666 passed and 69 skipped, SQL Server 2022 2667 and 68, PostgreSQL 18.7 2665 and 70. Steps, wrappers, validators and authorizers on base types and interfaces (the `EntityBuilder<T>.Base{Kind}` registrations and their `WriteContext<TBase>` view, the generator's base registrations and their order, LMG009 for hooks on derived types, scopes on base-type filters with their startup check, and the sample's tenant stamp and check for suppliers) added 25 more (16 in Core, 7 in the generators, 2 in OData), with no new skip on any provider, so the suite has 2760 tests on every provider. The local run of `build/test-providers.sh all` passed everything: SQLite 2691 passed and 69 skipped, SQL Server 2022 2692 and 68, PostgreSQL 18.7 2690 and 70. The fixes of its review (a supplier of another tenant answering `404` to `PATCH` and `DELETE`, and the sample's `TenantCheck` refusing an update or a `PUT` that changes the tenant of a product or a supplier) added 8 more (7 in OData, 1 in GraphQL), with no new skip on any provider, so the suite has 2768 tests on every provider. The local run of `build/test-providers.sh all` passed everything: SQLite 2699 passed and 69 skipped, SQL Server 2022 2700 and 68, PostgreSQL 18.7 2698 and 70. The fixes of its final review (hooks on `object` registered on every entity and left alone by the analyzer, LMG009 for a step or authorizer on a type derived from an entity that is also the base of another entity, and a class registered directly and through a base type running twice in registration order) added 8 more (1 in Core, 7 in the generators), with no new skip on any provider, so the suite has 2776 tests on every provider. The local run of `build/test-providers.sh all` passed everything: SQLite 2707 passed and 69 skipped, SQL Server 2022 2708 and 68, PostgreSQL 18.7 2706 and 70. Hooks in other projects (the `LittleMonkeyGeneHooks` listing of a project without a marked context, LMG034, the new meaning of LMG018, the context's project registering the listed classes of its references after its own, LMG035 for a stale listing, the startup log of a listed hook that matches no entity, and the sample's tenancy hooks moved to `LittleMonkeyGene.Samples.Tenancy`) added 28 more (2 in Core, 26 in the generators), with no new skip on any provider, so the suite has 2804 tests on every provider, and the local run of `build/test-providers.sh all` passed everything: SQLite 2735 passed and 69 skipped, SQL Server 2022 2736 and 68, PostgreSQL 18.7 2734 and 70. The CI minimum is 2794, the total minus 10. The fixes of the final review of hooks in other projects (LMG009 for a listed step, wrapper, validator or authorizer on a type derived from an entity, with its message naming the hook's assembly; LMG017 for a required caller context class a referenced assembly lists; and the startup log naming a hook without any `global::` qualifier) added 7 more (all in the generators), with no new skip on any provider, so the suite has 2811 tests on every provider, and the local run of `build/test-providers.sh all` passed everything: SQLite 2742 passed and 69 skipped, SQL Server 2022 2743 and 68, PostgreSQL 18.7 2741 and 70. The CI minimum is 2801, the total minus 10. Query sources (`IQuerySource<T>` in Core with where it applies, its refusals and the check that it runs on the operation's context, the generator's registration with LMG036 and LMG038, the OData and GraphQL reads over a source with that refusal answered and logged, the parent of a nested path, and the sample's `SupplierSource` over the `SupplierList` view, which `ShopDatabase` creates on each provider, with its smoke scenarios) added 42 more (11 in Core, 23 in the generators, 4 in OData, 4 in GraphQL), with no new skip that depends on the provider (the two published smoke scenarios skip without a running sample, as the others do), so the suite has 2853 tests on every provider, and the local runs of `build/test-providers.sh` passed everything: SQLite 2782 passed and 71 skipped, SQL Server 2022 2783 and 70, PostgreSQL 18.7 2781 and 72. The fixes of its review (an OData nested path whose parent starts from the parent's source, while the same entity reached at the end of a navigation does not) added 1 more (in OData), with no new skip on any provider, so the suite has 2854 tests on every provider. The CI minimum is 2844, the total minus 10. The OpenAPI document (the converter compiled in, the Capabilities annotations in `$metadata`, `$openapi` with its versions, options, per-endpoint cache and hook, the post-processing, the truth tests that request every advertised option and method, the sample's hook and the `OpenApi_document` smoke scenario) added 55 more (all in OData), with no new skip that depends on the provider (the published `OpenApi_document` scenario skips without a running sample, as the others do), so the suite has 2909 tests on every provider, and the local run of `build/test-providers.sh all` passed everything: SQLite 2837 passed and 72 skipped, SQL Server 2022 2838 and 71, PostgreSQL 18.7 2836 and 73. The CI minimum is 2899, the total minus 10. The fixes of the final review of the OpenAPI document (the server URL `./`, which no path base or forwarded prefix can change; a failed conversion kept and logged once; the `x-ms-pageable` and `If-Match` claims of the README pinned) added 4 more (all in OData), with no new skip and no database change, so the suite has 2913 tests on every provider; the providers were not rerun, and the local SQLite run passed 2841 and skipped 72. The CI minimum is 2903, the total minus 10. The fixes of the review of the release branch (operation results of a nested-only type read again for `$expand` and GraphQL navigations, an operation bound to a base type pinned as `404` on a derived type's set and `400` on a derived entity through the base set, no startup warning for a navigation to a derived type of a hidden hierarchy, and the sample's `SupplierList` view created whenever it is missing) added 13 more (3 in Core, 9 in OData, 1 in GraphQL), with no new skip on any provider, so the suite has 2926 tests on every provider, and the local run of `build/test-providers.sh all` passed everything: SQLite 2854 passed and 72 skipped, SQL Server 2022 2855 and 71, PostgreSQL 18.7 2853 and 73. The CI minimum is 2916, the total minus 10. The fixes of the minor findings of PR 23 (the sample's `SupplierList` view created under a lock by instances starting at once, and a collection-bound operation of a base type pinned as ODataLib's `400` on a derived type's set and through a navigation) added 6 more (1 in Core, 5 in OData), with no new skip on any provider, so the suite has 2932 tests on every provider, and the local run of `build/test-providers.sh all` passed everything: SQLite 2860 passed and 72 skipped, SQL Server 2022 2861 and 71, PostgreSQL 18.7 2859 and 73. The CI minimum is 2922, the total minus 10. Hidden properties (`Hide<T>` of a scalar property with its startup errors and warning, their absence from `$metadata`, `$openapi`, the GraphQL schema and every response, refusals that match those of an unknown name, the SQL spies on `$expand` and GraphQL selections, the in-process guard, the reset in place of reads, operation results and write results, the insert reset before the steps, the reset and detach after the last commit, and the sample's hidden `Product.CostPrice` with its parity test and smoke scenarios) added 172 more, with no new skip that depends on the provider (the two published `Hidden_cost_price` smoke scenarios skip without a running sample, as the others do), so the suite has 3104 tests on every provider, and the local run of `build/test-providers.sh all` passed everything: SQLite 3030 passed and 74 skipped, SQL Server 2022 3031 and 73, PostgreSQL 18.7 3029 and 75. The CI minimum is 3094, the total minus 10. The fixes of the final review of hidden properties (a shadow concurrency token that survives the reset and detach of a write, through the in-process `Versioned` token and the OData ETag) added 2 more (1 in Core, 1 in OData), with no new skip and no database change, so the suite has 3106 tests on every provider; the providers were not rerun, and the local SQLite run passed 3032 and skipped 74. The CI minimum is 3096, the total minus 10. The fixes of issues 16, 18 and 19 (non-UTC `DateTimeOffset` literals at offset zero, with the two skipped tests running on every provider and a top-level `$filter` test; the null rank of `Min`, `Max` and `Average` over a collection, and the pinned refusal of a cast to a derived type; and writes on IDENTITY keys through the in-process API, OData and GraphQL) added 10 more (6 in Core, 2 in OData, 1 in GraphQL, 1 end-to-end) and removed two skips on SQLite and PostgreSQL, so the suite has 3116 tests on every provider, and the local run of `build/test-providers.sh all` passed everything: SQLite 3044 passed and 72 skipped, SQL Server 2022 3043 and 73, PostgreSQL 18.7 3043 and 73. The CI minimum is 3106, the total minus 10.

## Skips per provider

Every skip in the code (`SkipUnless` and `SkipWhen` in `tests/`) is listed in the Skips tables of the Core, OData and GraphQL sections; here they are by provider. Generators.Tests and Parity.Tests have none.

| Provider | Skips | Where |
| --- | --- | --- |
| SQLite | 70 | Core 17 (the server-only tests: 4 concurrency, `Drop_succeeds_with_an_open_connection`, the server sibling of the projection test, the 3 server nested-limit probes, the 8 cases of the server projection theory); OData 34 (29 smoke cases, 2 database-generated ETag tests, the 3 server `$expand` tests); GraphQL 19 (13 smoke cases, the token round trip, 4 ordering cases on `TimeSpan` and `DateTimeOffset`, the server `LateralJoinProviders` test) |
| SQL Server | 71 | Core 14 (the SQLite projection pin, the 3 SQLite nested-limit probes, the 10 cases of the SQLite projection theory); OData 32 (29 smoke, the 3 SQLite `$expand` tests); GraphQL 25 (13 smoke, 2 SQLite ordering refusals, 9 nested-list SQLite behaviour cases, the SQLite `LateralJoinProviders` test) |
| PostgreSQL | 71 | Core 14; OData 32 and GraphQL 25, the same as SQL Server |

Reasons:

- Smoke scenarios (42 cases, every provider): they need a published sample.
- Database-generated tokens (`rowversion`, `xmin`), `TimeSpan` and `DateTimeOffset` ordering, dropping a server database: SQLite lacks them.
- Tests that pin SQLite's behaviour (no APPLY, refusal to order by `TimeSpan` or `DateTimeOffset`), skipped on the servers so that a provider change shows up.
- No skip stands for a library bug. The two that did, `ScalarTests.Where_on_when_accepts_a_non_utc_offset` (GraphQL) and `ExpandOptionsTests.Nested_filter_accepts_a_non_utc_offset` (OData), run on every provider since the fix of [issue 16](https://github.com/NocoreNL/little-monkey-gene/issues/16). `ProviderHostTests.Bug_skip_reasons_link_an_issue` fails a bug skip reason (a `SkipReasons` constant ending in `Bug`) that does not link a numbered issue.

## Library fixes

Only one: guarded ordering's null rank (commit 80e1dd9, see the Core section), with its entry in `CHANGELOG.md`. No other library bug was fixed on this branch.

After the branch was merged, two of its issues were fixed, each with its entry in `CHANGELOG.md`: non-UTC `DateTimeOffset` literals reach the provider at offset zero ([issue 16](https://github.com/NocoreNL/little-monkey-gene/issues/16)), and a `Min`, `Max` or `Average` over a collection in an ordering key gets the null rank ([issue 18](https://github.com/NocoreNL/little-monkey-gene/issues/18), `GuardOrderingTests.Aggregate_over_an_empty_collection_sorts_as_null`).
