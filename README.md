# Little Monkey Gene

[![CI](https://github.com/NocoreNL/little-monkey-gene/actions/workflows/ci.yml/badge.svg)](https://github.com/NocoreNL/little-monkey-gene/actions/workflows/ci.yml)
[![Quality Gate Status](https://sonarcloud.io/api/project_badges/measure?project=NocoreNL_little-monkey-gene&metric=alert_status)](https://sonarcloud.io/summary/new_code?id=NocoreNL_little-monkey-gene)

Little Monkey Gene generates OData and GraphQL APIs from an Entity Framework Core model, as a successor to RESTier. It uses code generation instead of reflection: hooks that filter, authorize, validate and extend the pipeline are typed interfaces, wired up and checked at compile time by a source generator. A typed in-process API runs the same pipeline for code in the same process.

The name comes from Dutch: "API gen" sounds like "aapie gen", my little monkey gene.

**Documentation:** https://nocore.mintlify.site, with usage guides and the API reference

**Status:** 0.1.0, the first release, is in preparation and not released yet; until then only preview packages exist on GitHub Packages. The core pipeline, the generators, the in-process API and the OData and GraphQL endpoints exist. Update, replace and delete exist in Core and the in-process API; the OData endpoint offers all three and the GraphQL endpoint offers update and delete. Operations (functions and actions) are served by Core, the in-process API, OData and GraphQL, and OData serves an OpenAPI document at `$openapi`. The API will change before 1.0.

## Install

```bash
dotnet add package LittleMonkeyGene.OData
```

The OData package brings `LittleMonkeyGene.Core` and its source generator; there is nothing else to install. For the in-process API alone, add `LittleMonkeyGene.Core`.

`LittleMonkeyGene.GraphQL` is published to GitHub Packages only for now (`https://nuget.pkg.github.com/NocoreNL/index.json`, which needs a GitHub token with `read:packages`), because it depends on `ChilliCream.Nitro.App`, which is not MIT; see [the GraphQL adapter pulls in a non-MIT package](https://github.com/NocoreNL/little-monkey-gene#the-graphql-adapter-pulls-in-a-non-mit-package). Whether it goes to nuget.org is still to be decided.

## Guides

The documentation site, https://nocore.mintlify.site, has a guide for each part of the library, next to the API reference:

- [Getting started](https://nocore.mintlify.site/guides/getting-started): install, mark a context, serve it over OData and GraphQL, and send a first request.
- [Hooks](https://nocore.mintlify.site/guides/hooks): filters, scopes, authorizers, the write pipeline (insert, update, replace and delete), validators, their order, and caller contexts.
- [Hooks on base types and in other projects](https://nocore.mintlify.site/guides/hooks-across-types-and-projects): one hook for every entity that shares a base class or an interface, and hook libraries that several contexts reference.
- [Shaping the API](https://nocore.mintlify.site/guides/shaping-the-api): hide sets, navigations and properties, or make a set reachable only through its parent, with `IConfigureApi`.
- [Query sources](https://nocore.mintlify.site/guides/query-sources): start an entity's top-level reads from a view, raw SQL or another query, with `IQuerySource<T>`.
- [Operations](https://nocore.mintlify.site/guides/operations): functions and actions, bound or unbound, as one unit of work, over OData, GraphQL and the in-process API.
- [OData](https://nocore.mintlify.site/guides/odata): queries, navigation paths, `$expand`, writes, ETags and `If-Match`, `$metadata` and the limits.
- [GraphQL](https://nocore.mintlify.site/guides/graphql): the schema, connections, `where` and `order`, mutations, `concurrencyToken`, the SDL endpoint and the limits.
- [In-process API](https://nocore.mintlify.site/guides/in-process-api): typed queries, writes and operation calls from code in the same process.
- [OpenAPI](https://nocore.mintlify.site/guides/openapi): the document every OData endpoint serves at `$openapi`, and the hook that changes it.
- [Analyzer rules](https://nocore.mintlify.site/guides/analyzer-rules): every `LMG` diagnostic, with its fix.
- [Trimming, AOT and databases](https://nocore.mintlify.site/guides/trimming-aot-and-databases): trimmed and Native AOT publishing, the compiled model, and the databases the library is tested on.
- [Moving from RESTier](https://nocore.mintlify.site/guides/moving-from-restier): RESTier's concepts mapped to this library's, and the steps to a running API.

## Build and test

Requires the .NET SDK from `global.json`. The OpenAPI converter is a git submodule (`src/LittleMonkeyGene.OData/OpenApi/Upstream`), so clone with `--recursive`, or run `git submodule update --init` in an existing clone; without it the build stops with that instruction.

```bash
git clone --recursive https://github.com/NocoreNL/little-monkey-gene.git
cd little-monkey-gene
dotnet build
dotnet test
```

## Running the tests against SQL Server and PostgreSQL

`dotnet test` on its own runs on SQLite and needs no container runtime. To run the whole suite on a real database, set `LMG_TEST_PROVIDER` to `sqlserver` or `postgres`, or use the script, which runs the providers one after another and prints a summary for each. `--max-parallel-test-modules 1` runs the test projects one at a time, so only one server container runs at once (each test project starts its own):

```bash
LMG_TEST_PROVIDER=postgres dotnet test --max-parallel-test-modules 1

build/test-providers.sh [sqlite|sqlserver|postgres|all] [-- <extra dotnet test arguments>]
build/test-providers.sh postgres -- --filter-class "*ProjectionTests"
```

The script defaults to `all` and exits `0` when every provider passed, `1` when a run failed (a failing test, or a missing container runtime) and `2` only for an unknown provider. Each test project starts its own server, so from an IDE run one test project at a time with a real provider.

The real providers start containers through Testcontainers, so they need a running Docker-compatible runtime; no `docker` CLI is required. With Podman on macOS:

- the Podman machine must be rootful: `podman machine set --rootful`;
- `/var/run/docker.sock` must link to the machine, which Podman's `podman-mac-helper` does;
- check with `ls -l /var/run/docker.sock` and `podman machine inspect`.

SQL Server's image is x64 only, so on Apple Silicon it runs under Rosetta and the machine needs at least 2 GB of memory. SQL Server 2025 does not start under Rosetta (an AVX assertion, exit 133), so a local run, with the `CI` environment variable unset, uses the SQL Server 2022 image; CI uses 2025 on native x64. The pinned image tags are in `tests/LittleMonkeyGene.Testing/TestImages.cs`.

To use a server that already runs instead of a container, set `LMG_TEST_SQLSERVER` or `LMG_TEST_POSTGRES` to a server-level connection string. The tests then create and drop their own `lmg_*` databases in it.

CI runs the whole suite on SQLite in the `build` job and on SQL Server and PostgreSQL in the `test-provider` matrix job, on every pull request and push, and publishing waits for all of them. `docs/real-database-findings.md` lists the differences between providers and the skipped tests.

## Coverage

The tests run on Microsoft.Testing.Platform, so coverage comes from the Microsoft code coverage extension; `--collect:"XPlat Code Coverage"` does not apply.

```bash
dotnet test --results-directory TestResults --coverage --coverage-output-format xml --report-trx

# HTML or text report (one-time: dotnet tool install -g dotnet-reportgenerator-globaltool)
reportgenerator "-reports:TestResults/*.xml" -targetdir:TestResults/CoverageReport -reporttypes:"Html;TextSummary"
```

Read only the top-level `TestResults/*.xml`: the folders below it hold copies of the same coverage.

## Mutation testing

Coverage shows which lines the tests run; mutation testing shows whether the tests fail when those lines are wrong. [Stryker.NET](https://stryker-mutator.io/docs/stryker-net/introduction/) (pinned as a local tool in `.config/dotnet-tools.json`) changes the code of one project at a time, one small fault per mutant, and runs that project's tests against each one. `build/mutation/verify-mutation.py` writes Stryker's configuration from `build/mutation/mutation-required.json` and checks the score against the thresholds there: an overall minimum per project and minimums for pinned files.

```bash
build/mutation/verify-mutation.py --set Generators    # one project: Core, Generators, OData or GraphQL
build/mutation/verify-mutation.py                     # all four (an hour or more)
build/mutation/verify-mutation.py --merge-base main   # only the projects this branch touches
```

The HTML report is in `TestResults/Mutation/<set>/full/reports/mutation-report.html`; its surviving mutants are the faults no test notices. The `mutation` workflow runs the projects a pull request touches, and every project weekly. Raise a threshold when a score rises; never lower one to pass a run.

## Known issues

### The GraphQL adapter pulls in a non-MIT package

The GraphQL adapter (`LittleMonkeyGene.GraphQL`) builds on Hot Chocolate's `HotChocolate.AspNetCore`, which is needed for HTTP, WebSockets and subscriptions. That package depends on `ChilliCream.Nitro.App`, the middleware that serves ChilliCream's Nitro GraphQL IDE, so every application that uses the adapter gets it too:

- `ChilliCream.Nitro.App` is not MIT. It is under the source-available [ChilliCream License 1.0](https://chillicream.com/licensing/chillicream-license). Check it against your licence policy.
- It adds about 17 MB to the output and pulls in `Yarp.ReverseProxy`.
- The IDE can be switched off, but the package is still referenced.

Hot Chocolate plans to make Nitro optional in version 17 ([ChilliCream/graphql-platform#9687](https://github.com/ChilliCream/graphql-platform/issues/9687)). We will move to it when it ships. The OData adapter and the core package are not affected.

The licence decision is revisited before the GraphQL package's first nuget.org release; until then a release publishes it to GitHub Packages only (see [the release process](https://github.com/NocoreNL/little-monkey-gene/blob/main/docs/release-process.md#the-graphql-package-and-nugetorg)).

### Nested lists on SQLite and unlisted providers are loaded in full

The GraphQL adapter limits every nested list in SQL to one more than `MaxEntitiesPerField` on the providers that can. A limited list of scalars only needs `ROW_NUMBER`, which SQLite has, but a limited list with a navigation below it (a category's `products { category { ... } }`) needs `APPLY` or `LATERAL`, which SQLite lacks. Which providers limit in SQL is decided as in the OData adapter: `GraphQLOptions.LimitNestedCollectionsInDatabase` (`null` by default; `true`/`false` take precedence for the whole schema), and where it is `null`, `GraphQLOptions.LateralJoinProviders`, the EF Core provider names (`Database.ProviderName`, case-sensitive) that translate `APPLY`/`LATERAL`: SQL Server and PostgreSQL by default. On a provider that is not listed (SQLite, any provider you have not added, and one whose name is not known) nested lists are not limited: they are loaded in full and only then counted against the row caps, and the response is bounded but the database work is not (event 205 says so once at startup, naming the provider, whether it is listed and the option). In production, use a database with `APPLY` / `LATERAL` support and list its provider: add yours with, for example, `options.LateralJoinProviders.Add("Pomelo.EntityFrameworkCore.MySql")` for MySQL 8.0.14+; a null or blank entry is refused at startup. A listed provider without `APPLY` / `LATERAL` (adding SQLite, or forcing `LimitNestedCollectionsInDatabase = true` on it) makes such selections answer `INTERNAL`. Even where it is limited, the bound is per parent and multiplies across levels: one nested level can read the page times `MaxEntitiesPerField + 1` rows (100 × 10 001 at the defaults) before the field is refused. See `GraphQLOptions.LimitNestedCollectionsInDatabase`, `GraphQLOptions.LateralJoinProviders` and `docs/spike-2-findings.md`. The OData adapter's `$expand` has the same fallback, in memory while writing, under `ODataOptions.LimitNestedCollectionsInDatabase` and `ODataOptions.LateralJoinProviders` (see [Trimming, AOT and databases](https://nocore.mintlify.site/guides/trimming-aot-and-databases#limiting-nested-collections)).

## Releases

Every merge to `main` publishes a signed preview package to the GitHub Packages feed of NocoreNL. A tag `vX.Y.Z` on `main` publishes release `X.Y.Z` to nuget.org and GitHub Packages (the GraphQL package to GitHub Packages only, see "Install"). See `docs/release-process.md`; what changed is in [`CHANGELOG.md`](https://github.com/NocoreNL/little-monkey-gene/blob/main/CHANGELOG.md).

## License

MIT, see `LICENSE`.
