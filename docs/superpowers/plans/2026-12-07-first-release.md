# First Release (v0.1.0) Plan

> **For agentic workers:** this plan mixes repository tasks (subagent-executable: tasks 1–3) with settings only the owner can apply on nuget.org and GitHub (task 4, a checklist for Jan-Willem). Do not attempt task 4's steps; report them.

**Goal:** Publish `LittleMonkeyGene.Core` and `LittleMonkeyGene.OData`, and `LittleMonkeyGene.GraphQL` if decided, as `0.1.0` to nuget.org through the existing signed, trusted-publishing pipeline.

**Architecture:** The pipeline exists, as `ci.yml`'s `publish-release` job:
- triggers on `v*` tags;
- environment `nuget-org`;
- `NuGet/login` with `vars.NUGET_USER`, then `dotnet nuget push` to nuget.org;
- the GraphQL package goes only when `vars.GRAPHQL_NUGET_RELEASE == 'true'`;
- gates: the Aikido release scan, signing, the provider matrix, and the trimmed and AOT smoke runs.

What's missing is configuration outside the repository, plus the release housekeeping inside it.

**Spec:** the vault note *Delivery Pipeline* ("Open work", items 3–6) and `docs/release-process.md` ("Setup" step 4 and "Cutting a release"). Memory: OIDC subjects are immutable-ID (`repo:NocoreNL@122021653/little-monkey-gene@1482104088:environment:nuget-org`).

## Global Constraints

- Release from `main` only. `build/check-release-tag.sh` refuses a tag that is not semver, does not match the package version, or is not on `main`.
- The first tag is `v0.1.0`. MinVer derives the version from it; there are no tags yet.
- Do not register a signing certificate on nuget.org: Artifact Signing renews its certificate daily (`docs/release-process.md`).
- Every plan meant for v0.1.0 (operations, follow-ups, OpenAPI, the designed-but-unbuilt items the owner includes) is merged before task 3.

## Review Focus

1. **A tag pushed before the nuget.org policy exists.** `NuGet/login` fails and nothing is published. GitHub Packages must not get a partial set either; check the job's step order. Pinned in task 2 (dry-run review).
2. **The GraphQL package's licence gate.** If `GRAPHQL_NUGET_RELEASE` stays unset, the release notes and README must not promise a nuget.org GraphQL package. Pinned in task 1.
3. **Analyzer release tracking.** Rules left in `AnalyzerReleases.Unshipped.md` after the tag would carry the wrong release for 0.2.0. Pinned in task 1.

---

### Task 1: Release housekeeping in the repository

**Files:** `src/LittleMonkeyGene.Generators/AnalyzerReleases.Shipped.md`, `AnalyzerReleases.Unshipped.md`, `CHANGELOG.md`, `README.md`, `docs/release-process.md`

- [ ] **Step 1:** Move every rule from `AnalyzerReleases.Unshipped.md` into `AnalyzerReleases.Shipped.md` under `## Release 0.1.0`, in the format Roslyn's release-tracking analyzer expects. Leave the Unshipped file with its headers only. `dotnet build` must stay at 0 warnings, because RS2000-series diagnostics check these files.
- [ ] **Step 2:** In `CHANGELOG.md`, rename "Unreleased" to `## 0.1.0 — <release date>` and add an empty "Unreleased" above it. Keep the heads-up sections under 0.1.0.
- [ ] **Step 3:** README "Install": `dotnet add package LittleMonkeyGene.OData` (which brings Core and the generator). Say whether GraphQL is on nuget.org, depending on the owner's decision (task 4, step 5).
- [ ] **Step 4:** `docs/release-process.md`: update the status banner, and record the immutable-ID subject for the `nuget-org` environment.
- [ ] **Step 5:** `dotnet build`, `dotnet test`. Commit: `release: prepare 0.1.0 (analyzer releases, changelog, install docs)`.

### Task 2: Dry run of the release job

- [ ] **Step 1:** Read `ci.yml`'s `publish-release` job and confirm:
  - `needs` includes every gate;
  - `NuGet/login` runs before any push;
  - the GitHub Packages push comes after the nuget.org push, so a failed login publishes nothing anywhere;
  - `--skip-duplicate` is on both pushes.

  If the order is wrong, fix it. Commit: `ci: push to GitHub Packages only after nuget.org accepted the release`.
- [ ] **Step 2:** Run `build/check-package.sh` on a local `dotnet pack -c Release -p:MinVerVersionOverride=0.1.0`. Expected: README, MIT, repository commit and exact Core dependency all pass, plus `THIRD-PARTY-NOTICES.md` if the OpenAPI plan is merged.
- [ ] **Step 3:** Run `dotnet new` and install into `tests/PackageConsumer` from the local packages. Expected: the consumer builds and the generator runs (CI's consumer step does this; run it locally once).

### Task 3: Tag and verify (after task 4)

- [ ] **Step 1:** On `main` with everything merged: `git tag v0.1.0 && git push origin v0.1.0`. This is an outward-facing action; the owner runs it, or approves it explicitly.
- [ ] **Step 2:** Watch the `ci.yml` run for the tag. Every gate must pass.
- [ ] **Step 3:** Verify on nuget.org that the packages exist, with version 0.1.0, the README, the licence, the repository commit, the author signature (Nocore Services B.V.) and symbols. Install `LittleMonkeyGene.OData` into a fresh project from nuget.org and build the sample model.
- [ ] **Step 4:** Vault: set the *Delivery Pipeline* rows to done, and add a dated line for v0.1.0.

### Task 4: Checklist for the owner (outside the repository)

1. **nuget.org account:** decide the profile that publishes, and set the repository variable `NUGET_USER` to that profile name (`gh variable set NUGET_USER --body <profile>`).
2. **Trusted publishing policy** on nuget.org for that profile: owner `NocoreNL`, repository `little-monkey-gene`, workflow `ci.yml`, environment `nuget-org`. Check that the policy accepts the immutable-ID subject; this repository's OIDC subjects use the `NocoreNL@122021653/little-monkey-gene@1482104088` form.
3. **Reserve the prefix** `LittleMonkeyGene.` on nuget.org (optional; it needs a request to the nuget.org team).
4. **Rulesets:** finish the rulesets still open in *Delivery Pipeline*, item 3. Required checks on `main`; tags `v*` restricted to admins.
5. **GraphQL package:** decide whether `LittleMonkeyGene.GraphQL` ships on nuget.org with 0.1.0. It pulls in `ChilliCream.Nitro.App`, which is not MIT (*Delivery Pipeline*, item 5). If yes: `gh variable set GRAPHQL_NUGET_RELEASE --body true`, and make sure the README states the Nitro licence. If no: leave it unset; it still goes to GitHub Packages.
6. **Environment `nuget-org`:** required reviewers, if wanted; deployment branches restricted to tags `v*`.
7. Tell the executor that 1–6 are done, then task 3 runs.
