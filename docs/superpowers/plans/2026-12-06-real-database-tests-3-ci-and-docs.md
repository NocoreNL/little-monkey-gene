# Real Database Tests, Plan 3: CI, Script and Docs Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** CI runs the whole suite on SQL Server and PostgreSQL as well as SQLite and gates publishing on it, a script runs all three providers locally, the README explains both, and the findings of the first full runs are written down.

**Architecture:** A matrix job `test-provider` in `ci.yml` builds again and runs `dotnet test` with `LMG_TEST_PROVIDER` set and one test module at a time; Testcontainers (from plan 1's helper) starts the server on the runner's Docker. `build/test-providers.sh` does the same locally, provider after provider. The `build` job's SQLite test step with SonarCloud does not change. If a provider's job exceeds 15 minutes, a conditional task makes database creation faster for that provider behind the helper's single creation method.

**Tech Stack:** GitHub Actions on `ubuntu-latest` (Docker), .NET SDK from `global.json`, Microsoft.Testing.Platform (`dotnet test --max-parallel-test-modules`), Testcontainers for .NET, bash, `actionlint`.

**Spec:** the vault note *Real Database Tests Design* (`~/Library/Mobile Documents/iCloud~md~obsidian/Documents/little-monkey-gene-vault/Real Database Tests Design.md`, approved 2026-12-06), sections "CI", "Locally", "Run time", "Findings". Background: *Delivery Pipeline*, `docs/release-process.md`.

## Global Constraints

- Branch `feature/real-database-tests`, after plans 1 and 2 (`2026-12-06-real-database-tests-1-…`, `-2-…`) are on it. This plan ends with the pull request to `main`.
- Third-party actions pinned to a full commit SHA with the version tag in a trailing comment, reusing the SHAs `ci.yml` already pins (`actions/checkout@3d3c42e5…`, `actions/setup-dotnet@0f4a354d…`, `actions/upload-artifact@cf430e03…`).
- Workflow top-level `permissions: contents: read` stays; the new job declares `permissions: contents: read` and nothing more.
- Every commit touching `.github/workflows` is checked with `actionlint` (`/opt/homebrew/bin/actionlint`) first.
- The `build` job's `Test` step (SQLite, coverage, TRX, SonarCloud) is not changed.
- Pushing the branch, opening the pull request and anything done on GitHub's settings are confirmed with the user first; branch protection is the user's step, never the executor's.
- Commit messages: a lower-case area, a colon, a sentence (`ci: …`, `build: …`, `docs: …`, `tests: …`).
- `docs/api/` is generated; do not edit it.

## Review Focus

1. **A server container that fails to start in CI** (image pull error, SQL Server refusing the password policy) must fail the job with the Testcontainers error in the log, never pass with tests skipped. Pinned in task 1 (step 5: the job's test count must equal the SQLite job's count minus the documented SQLite-only skips; `--minimum-expected-tests` guards a run that silently started nothing).
2. **The script run with an unknown provider** (`build/test-providers.sh mysql`) must exit 2 with the list of valid values, before running anything. Pinned in task 2 (`test-providers.test.sh`).
3. **One provider failing in an `all` run locally** must not stop the next provider from running, and the script must exit non-zero with the failing provider named in the summary. Pinned in task 2.
4. **`LMG_TEST_PROVIDER` already set in the user's shell** must not leak into the script's per-provider runs or into a plain `dotnet test`. Pinned in task 2 (the script sets it per run and the test checks the value each run receives).
5. **A release tag pushed while a provider job is red** must not publish. Pinned in task 1 (step 3 asserts `test-provider` is in both publish jobs' `needs`).

## File Structure

| File | Change | Responsibility |
|---|---|---|
| `.github/workflows/ci.yml` | Modify | The `test-provider` matrix job; `needs` of `publish-preview` and `publish-release` |
| `build/test-providers.sh` | Create | Runs the suite once per provider locally, with a summary |
| `build/test-providers.test.sh` | Create | Tests the script's argument handling and summary with a stubbed `dotnet` |
| `tests/LittleMonkeyGene.Testing/TestDatabase*.cs` | Modify (task 4, conditional) | A faster creation strategy behind the creation method |
| `README.md` | Modify | "Running the tests against SQL Server and PostgreSQL" |
| `docs/real-database-findings.md` | Modify | CI timings, every skip with its issue |
| `docs/release-process.md` | Modify | The documented `main` ruleset requires the two new checks |
| Vault: `Delivery Pipeline.md`, `Real Database Tests Design.md` | Modify | New checks; design status |

---

### Task 1: The `test-provider` job in CI

**Files:**
- Modify: `.github/workflows/ci.yml` (new job after `build`; `needs` of `publish-preview` at line ~374 and `publish-release` at line ~447)

**Interfaces:**
- Consumes (plan 1): `LMG_TEST_PROVIDER` values `sqlserver` and `postgres`; the helper starts the server through Testcontainers when `LMG_TEST_SQLSERVER` / `LMG_TEST_POSTGRES` are unset.
- Produces: check names `test-provider (sqlserver)` and `test-provider (postgres)`; artifacts `test-results-sqlserver` and `test-results-postgres`.

- [ ] **Step 1: Add the job**

```yaml
  test-provider:
    runs-on: ubuntu-latest
    timeout-minutes: 45
    permissions:
      contents: read
    strategy:
      fail-fast: false
      matrix:
        provider: [sqlserver, postgres]
    env:
      LMG_TEST_PROVIDER: ${{ matrix.provider }}
    steps:
      - uses: actions/checkout@<same SHA as build> # v7.0.1
        with:
          fetch-depth: 0 # MinVer
      - uses: actions/setup-dotnet@<same SHA as build> # v6.1.0
        with:
          global-json-file: global.json
      - run: dotnet tool restore
      - run: dotnet build -c Release
      - name: Test on ${{ matrix.provider }}
        run: >
          dotnet test -c Release --no-build
          --max-parallel-test-modules 1
          --results-directory TestResults
          --report-trx
          --minimum-expected-tests <the SQLite count minus the SQLite-only skips, from plan 2's findings>
      - uses: actions/upload-artifact@<same SHA as build> # v7.0.2
        if: always()
        with:
          name: test-results-${{ matrix.provider }}
          path: TestResults
```

No dependency on `build` (it builds itself, so both run in parallel). `timeout-minutes: 45` is the safety net; the 15-minute rule is task 4's.

- [ ] **Step 2: Gate publishing**

`publish-preview`: `needs: [build, sign, test-provider]`. `publish-release`: `needs: [build, sign, aikido-release-gate, publish-trimmed, publish-aot, test-provider]`. Their `if:` conditions are unchanged (a matrix job in `needs` waits for every leg; a failed leg fails the dependent job).

- [ ] **Step 3: Lint and check the gates**

Run: `actionlint .github/workflows/ci.yml && grep -n 'needs:.*test-provider' .github/workflows/ci.yml`
Expected: no actionlint output; two matching lines (`publish-preview`, `publish-release`).

- [ ] **Step 4: Commit**

```bash
git add .github/workflows/ci.yml
git commit -m "ci: the whole suite runs on SQL Server and PostgreSQL in a test-provider matrix, and publishing waits for it"
```

- [ ] **Step 5: Verify on GitHub (ask the user before pushing)**

Push `feature/real-database-tests` and open a draft pull request to `main` (both confirmed with the user first). Run: `gh run watch <run id> --exit-status`.
Expected: `build`, `test-provider (sqlserver)` and `test-provider (postgres)` pass; each provider's TRX shows the expected test count and only the documented skips. Note both jobs' durations for task 4 (`gh run view <run id> --json jobs --jq '.jobs[] | "\(.name) \(.startedAt) \(.completedAt)"'`).

---

### Task 2: `build/test-providers.sh`

**Files:**
- Create: `build/test-providers.sh` (executable), `build/test-providers.test.sh` (executable)
- Modify: `.github/workflows/ci.yml` (`build` job: run `build/test-providers.test.sh` on pull requests, next to "Test the release tag check")

**Interfaces:**
- Produces: `build/test-providers.sh [sqlite|sqlserver|postgres|all] [-- <extra dotnet test arguments>]`.
  - Default `all` = `sqlite sqlserver postgres`, in that order.
  - Per provider: `LMG_TEST_PROVIDER=<p> dotnet test --max-parallel-test-modules 1 <extra>`; `sqlite` also runs with the flag, for one code path.
  - Prints `==> <provider>` before each run, and at the end one summary line per provider: `<provider>: passed` or `<provider>: FAILED (exit <code>)`.
  - Exit 0 if all passed, 1 if any failed, 2 for an unknown argument (message: `unknown provider '<x>'; use sqlite, sqlserver, postgres or all`), before running anything.
  - `DOTNET` environment variable overrides the `dotnet` command (default `dotnet`), so the test can stub it.

- [ ] **Step 1: Write the failing test script**

`build/test-providers.test.sh`, in the style of `build/check-release-tag.test.sh` (`expect`-style lines, a failure counter, exit 1 on any failure), with a stub `DOTNET` script in a temp directory that records `LMG_TEST_PROVIDER` and its arguments to a log and exits with a code taken from `STUB_FAIL_FOR=<provider>`. Cases:
- `mysql` → exit 2, message contains `use sqlite, sqlserver, postgres or all`, stub never called.
- no argument → stub called three times with `LMG_TEST_PROVIDER` `sqlite`, `sqlserver`, `postgres` in that order, each with `--max-parallel-test-modules 1`; exit 0; three `passed` summary lines.
- `postgres` with `LMG_TEST_PROVIDER=sqlserver` already exported → stub sees `postgres`.
- `all` with `STUB_FAIL_FOR=sqlserver` → stub still called for `postgres`; exit 1; summary has `sqlserver: FAILED (exit 1)`.
- `sqlite -- --filter-class "*ProjectionTests"` → the extra arguments reach the stub unchanged.

- [ ] **Step 2: Run to verify it fails**

Run: `build/test-providers.test.sh`
Expected: FAIL lines (the script does not exist), exit 1.

- [ ] **Step 3: Write `build/test-providers.sh`** to the interface above (`set -uo pipefail`, not `-e`, so a failing provider does not stop the loop).

- [ ] **Step 4: Run the tests, then the script for real on SQLite**

Run: `build/test-providers.test.sh` then `build/test-providers.sh sqlite`
Expected: all `ok:` lines, exit 0; then the SQLite suite passes and the summary reads `sqlite: passed`.

- [ ] **Step 5: Wire the test into CI, lint, commit**

```bash
actionlint .github/workflows/ci.yml
git add build/test-providers.sh build/test-providers.test.sh .github/workflows/ci.yml
git commit -m "build: test-providers.sh runs the suite on SQLite, SQL Server and PostgreSQL one after another, with a summary"
```

---

### Task 3: README

**Files:**
- Modify: `README.md` (new section "Running the tests against SQL Server and PostgreSQL", after the existing testing or contributing section)

- [ ] **Step 1: Write the section.** It states, with the exact names:
  - `dotnet test` alone runs on SQLite and needs no container runtime.
  - `LMG_TEST_PROVIDER=sqlserver|postgres dotnet test --max-parallel-test-modules 1`, or `build/test-providers.sh [sqlite|sqlserver|postgres|all]`.
  - Requirements: a running Docker-compatible runtime that Testcontainers finds. With Podman: a rootful machine (`podman machine set --rootful`) and `/var/run/docker.sock` linked to it (Podman's `podman-mac-helper`); how to check (`ls -l /var/run/docker.sock`, `podman machine inspect`).
  - SQL Server's image is x64 only: on Apple Silicon it runs under Rosetta and needs at least 2 GB of memory in the machine; which SQL Server version local runs test (2025, or 2022 if plan 1's check fell back, as plan 1 recorded).
  - From an IDE, run one test project at a time with a real provider (each project starts its own server).
  - `LMG_TEST_SQLSERVER` / `LMG_TEST_POSTGRES`: a server-level connection string to use an existing server instead of a container.
  - CI runs all three on every pull request; see `docs/real-database-findings.md` for differences and skips.

- [ ] **Step 2: Check the commands in the section run as written**

Run: `build/test-providers.sh sqlite -- --filter-class "*ProjectionTests"` and, with the container runtime up, `build/test-providers.sh postgres -- --filter-class "*ProjectionTests"`
Expected: both summaries `passed`.

- [ ] **Step 3: Commit**

```bash
git add README.md
git commit -m "docs: the README explains running the tests against SQL Server and PostgreSQL, locally and in CI"
```

---

### Task 4 (conditional): Faster database creation for a slow provider

**Run this task only if task 1's CI run shows `test-provider (sqlserver)` or `test-provider (postgres)` taking longer than 15 minutes.** Otherwise mark it skipped, record both durations in the findings (task 5), and go on. If only one provider is over, do only that provider's part.

**Files:**
- Modify: `tests/LittleMonkeyGene.Testing/` (the `TestDatabase` creation method and a new strategy class per provider)
- Test: the helper's own tests (plan 1's `TestDatabaseTests`)

**Interfaces:**
- Consumes (assumption, from plan 1): database creation goes through one private method of `TestDatabase`, `CreateDatabaseAsync` (plan 1, task 3), called by every fixture; schema creation and seeding are the fixture's (`EnsureCreated`, then its seed, then plan 1's key-sequence restart).
- Produces: no change to any fixture or test; only the creation method's implementation per provider.
  - **PostgreSQL:** per fixture type (keyed by the context type and a seed identity the fixture passes), the first fixture builds and seeds a template database `lmg_tpl_<hash>`, closes every connection to it, and marks it a template; later fixtures run `CREATE DATABASE <name> TEMPLATE lmg_tpl_<hash>`. Creation of one template is serialised within the process.
  - **SQL Server:** a per-process pool of leased databases per fixture type; a lease returns a database already built and seeded; on release it is reset by deleting all rows in reverse dependency order and re-seeding (or dropped and rebuilt if the reset fails), then returned to the pool.

- [ ] **Step 1: Write failing tests** (run only on the affected provider, via plan 1's skip attributes):
  - `Cloned_databases_are_isolated`: two fixtures from one template; a write in one is not seen in the other.
  - `Clone_has_the_seed_and_restarted_sequences`: an insert without a key in a clone gets max + 1.
  - `Leased_database_is_reset_between_leases` (SQL Server): a row written in lease 1 is gone in lease 2; the seed is intact.
  - `Creation_is_faster_than_per_test_build`: creating 20 databases takes less than half the time of the per-test strategy measured in the same test (a loose bound, to catch a strategy that silently falls back).

- [ ] **Step 2: Run to verify they fail**

Run: `LMG_TEST_PROVIDER=<provider> dotnet test --project tests/LittleMonkeyGene.Testing.Tests --filter-class "*TestDatabaseTests"` (or wherever plan 1 put the helper's tests)
Expected: the new tests FAIL.

- [ ] **Step 3: Implement the strategy behind `TestDatabase.CreateDatabaseAsync`**

- [ ] **Step 4: Run the provider's whole suite and compare**

Run: `build/test-providers.sh <provider>`
Expected: passes; local time noticeably lower than before (record both).

- [ ] **Step 5: Commit, push, and read the CI duration again**

```bash
git add tests/LittleMonkeyGene.Testing
git commit -m "tests: databases for <provider> are cloned from a seeded template (or leased from a pool) instead of built per test"
```

Expected after the push: the provider's job under 15 minutes. If it is still over, record it in the findings and tell the user; do not try a third strategy unasked.

---

### Task 5: Findings, docs and the pull request

**Files:**
- Modify: `docs/real-database-findings.md` (begun by plans 1 and 2)
- Modify: `docs/release-process.md` (step 5: the `main` ruleset's required checks gain `test-provider (sqlserver)` and `test-provider (postgres)`)
- Modify: `CHANGELOG.md` (only if warranted, see step 2)
- Modify (vault): `Delivery Pipeline.md`, `Real Database Tests Design.md`

- [ ] **Step 1: Complete the findings**

Add: CI duration per job (`build`, `test-provider (sqlserver)`, `test-provider (postgres)`) from the last green run; local durations from `build/test-providers.sh all`; whether task 4 ran and its effect; the full list of skips per provider, each with its reason and GitHub issue link (`gh issue list --label real-database` or as plans 1 and 2 recorded them). Check every skip in the code has an entry: `grep -rn "SkipUnless\|SkipWhen" tests --include=*.cs` against the list.

- [ ] **Step 2: CHANGELOG**

No entry for the tests themselves (the changelog lists what library users see). The null-ordering fix already has its entry from plan 1; check it is there. If plans 1 or 2 fixed any other library bug, check each has an entry.

- [ ] **Step 3: Release process and vault notes**

- `docs/release-process.md` step 5: the documented `main` ruleset requires `build`, `test-provider (sqlserver)` and `test-provider (postgres)`.
- Vault `Delivery Pipeline.md`: a row for the new jobs, and in its step 3 the two new required checks. State that applying them is the user's step on GitHub.
- Vault `Real Database Tests Design.md`: `status: built (…)` with the pull request number, once merged; until then `status: approved (2026-12-06); built on feature/real-database-tests`.
- Commit the vault notes in the vault repo, only those two files.

- [ ] **Step 4: Commit**

```bash
git add docs/real-database-findings.md docs/release-process.md CHANGELOG.md
git commit -m "docs: findings of the first full runs on SQL Server and PostgreSQL, and the new required checks"
```

- [ ] **Step 5: Whole-branch verification**

Run: `dotnet build` (0 warnings), `dotnet test` (SQLite, passes), `build/test-providers.sh all` (all three `passed`), `build/test-providers.test.sh` and `build/check-release-tag.test.sh` (exit 0), `actionlint .github/workflows/ci.yml` (no output).

- [ ] **Step 6: Mark the pull request ready (ask the user first)**

The pull request from task 1 becomes ready for review, its description listing the providers, the skips with their issues, and the user's remaining step: add `test-provider (sqlserver)` and `test-provider (postgres)` to the required checks of the `main` ruleset on GitHub.
