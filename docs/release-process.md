# Release process

> **Status on 2026-12-23.** SonarCloud, Aikido and Azure signing are in place since 2026-12-03 (the first run on `main` signed `LittleMonkeyGene.Core 0.0.0-alpha.0.3` as *Nocore Services B.V.* and published it to GitHub Packages), and the API docs are live at https://nocore.mintlify.site since 2026-12-04. The repository is prepared for `v0.1.0`: the analyzer rules are shipped under `## Release 0.1.0`, `CHANGELOG.md` has a `0.1.0` section, and a local dry run (pack as 0.1.0, package layout check, consumer project) passed. The `main` and release-tag rulesets are active and the `NUGET_USER` variable is set since 2026-12-10 (steps 4 and 5). No `v*` tag exists yet. `GRAPHQL_NUGET_RELEASE` is `true` since 2026-12-26, so a release publishes the GraphQL package to nuget.org too. Open before the tag: nuget.org trusted publishing (step 4).

How the pipeline builds, signs and publishes `LittleMonkeyGene.Core`, what has to be set up outside the repository, and how to cut a release. Design: `docs/superpowers/specs/2026-12-03-ci-cd-design.md`.

The OData package compiles Microsoft's OpenAPI converter from a git submodule (`src/LittleMonkeyGene.OData/OpenApi/Upstream`, our fork NocoreNL/OpenAPI.NET.OData). Clones need it: `git clone --recursive`, or `git submodule update --init` in an existing clone; without it the build stops with that instruction. Every job of `ci.yml` and `docs.yml` that builds checks out with `submodules: true`, and the `build` job runs `build/check-submodule.sh` first.

## What runs when

| Event | `ci.yml` jobs | Result |
|---|---|---|
| Pull request to `main` | `build`, `test-provider`, `publish-trimmed`, `publish-aot`, `aikido-cli`; `sonar-skipped` on Dependabot pull requests | Build (warnings as errors), tests with coverage, SonarCloud analysis, pack, package layout check, install in a consumer project; the whole suite on SQL Server and PostgreSQL; the trimmed and Native AOT publishes of the sample with their smoke lists; the locked Aikido CLI installs and starts |
| Push to `main` | `build`, `test-provider`, `publish-trimmed`, `publish-aot`, `sign`, `publish-preview` | The same build, test and publish jobs as a pull request, then a signed preview, for example `0.1.1-alpha.0.5`, on the NocoreNL GitHub Packages feed, once `test-provider` has passed. `sign` and `publish-preview` are skipped until `AZURE_CLIENT_ID` is set. When the commit already carries its `v*` tag, the version is a release and only the tag run publishes it |
| Tag `v*` | `build`, `test-provider`, `publish-trimmed`, `publish-aot`, `sign`, `aikido-release-gate` (only while `AIKIDO_RELEASE_GATE` is `'true'`), `publish-release` | Signed release on nuget.org (the GraphQL package only when `GRAPHQL_NUGET_RELEASE` is `'true'`, see "The GraphQL package and nuget.org") and GitHub Packages. Before signing, the tag must be `vMAJOR.MINOR.PATCH[-prerelease]`, match the package version and point at a commit on `main`; SonarCloud analysis and the Aikido scan are required |

`mutation.yml` runs Stryker.NET mutation testing (`build/mutation/verify-mutation.py`, thresholds in `build/mutation/mutation-required.json`): on a pull request for each project whose source or tests it touches (all four when it touches a shared test path, a root build file or `build/mutation/`), one job per project, and for every project on Mondays and on a manual run. It publishes nothing; the HTML reports are uploaded per project. See "Mutation testing" in the README.

`docs.yml` builds the API reference with DotNetDocs on changes to `src/`, `docs/api/` or the build configuration, and on `main` publishes it to the `docs-site` branch that Mintlify deploys (see "API docs").

Aikido also checks every pull request through its GitHub app (dashboard PR gating); that needs no workflow.

## Setup outside the repository

Until a step is done, the jobs that need it skip on pull requests and `main`, and fail on a version tag: a release never ships without signing or SonarCloud analysis. The Aikido scan is the exception while it is switched off (step 2).

### 1. SonarCloud

Analysis is secretless: the `build` job exchanges its GitHub OIDC token for a 30-minute token scoped to this project (`SonarSource/sonarqube-auth-action`), which also supplies the organisation (`nocorenl`) and project key (`NocoreNL_little-monkey-gene`). No secret or variable is stored in GitHub.

- [x] Bind `NocoreNL/little-monkey-gene` to a SonarCloud project in the `nocorenl` organisation, with CI-based analysis (Automatic Analysis off: Administration → Analysis Method).
- [x] As an organisation administrator, enable **Secretless analysis for GitHub Actions** in the `nocorenl` organisation settings. Without it the login step fails with "Access denied".

Pull requests from forks get no OIDC token from GitHub, so they are built and tested without analysis; Dependabot pull requests are treated the same way. Every push to `main` and every release tag is analysed, and a failed SonarCloud login fails the run.

### 2. Aikido

- [x] Connect the repository in Aikido and turn on PR gating in the dashboard.
- [x] Create a CI token (Settings → Integrations → Continuous Integration) and store it as repository secret `AIKIDO_CLIENT_API_KEY`. Stored 2026-12-03.
- [ ] **The release gate is switched off.** Aikido's release gating needs a paid plan: the first `v0.1.0` run (2026-12-26) got `402 You need be on a paid plan to use this feature. (is_release_gating)`. The `aikido-release-gate` job runs only while the repository variable `AIKIDO_RELEASE_GATE` is `'true'`; until then `publish-release` accepts the skipped gate and notes in the run's summary that the release was not scanned. Once the plan is paid, run `gh variable set AIKIDO_RELEASE_GATE --body true`; from then on a release fails if the scan fails or cannot run.
- The release gate runs the CLI pinned in `build/aikido/package-lock.json`; Dependabot keeps it current. To regenerate the lock by hand, run `npm install --package-lock-only --ignore-scripts` twice in `build/aikido`: the first pass still lists the extraneous development packages from the CLI's published shrinkwrap, the second drops them.

### 3. Azure Artifact Signing

In place since 2026-12-03, in the Noclan tenant (`762a0d46-b8f8-40fe-a246-1c4cbb22055a`): account `as-weu-artifact-signing` (West Europe, resource group `rg_artifact_signing`), Public Trust profile `cert-noc-services` (subject *Nocore Services B.V.*), and app registration `little-monkey-gene-signing` (client ID `4678b149-5560-42a7-a4d9-d32ffdc95f88`, no client secret). The signing account and a **Public Trust** certificate profile must exist (nuget.org only accepts certificates that chain to a root Windows trusts).

- [x] An Entra app registration (or user-assigned managed identity) with a federated credential for GitHub Actions: organisation `NocoreNL`, repository `little-monkey-gene`, entity type **Environment**, environment `signing`. Subject: `repo:NocoreNL@122021653/little-monkey-gene@1482104088:environment:signing`. This repository presents **immutable-ID subjects** (organisation ID 122021653, repository ID 1482104088; check with `gh api repos/NocoreNL/little-monkey-gene/actions/oidc/customization/sub`); the name-only form `repo:NocoreNL/little-monkey-gene:...` fails with `AADSTS700213`. Use only this subject: other jobs of the workflow hold OIDC tokens too.
- [x] Give it the *Artifact Signing Certificate Profile Signer* role (formerly *Trusted Signing Certificate Profile Signer*) on the certificate profile.
- [x] Repository variables: `AZURE_CLIENT_ID`, `AZURE_TENANT_ID`, `SIGNING_ENDPOINT` (the regional endpoint, for example `https://weu.codesigning.azure.net`), `SIGNING_ACCOUNT`, `SIGNING_CERTIFICATE_PROFILE`. No subscription: the identity has a role on the certificate profile only, and the workflow logs in with `allow-no-subscriptions`.

### 4. nuget.org

- [ ] Add a trusted publishing policy (account menu → Trusted Publishing): repository owner `NocoreNL`, repository `little-monkey-gene`, workflow file `ci.yml`, environment `nuget-org`. **The environment is required, not optional:** the `build` job also holds an OIDC token (for SonarCloud) on pull requests from branches of this repository, and only the environment keeps it from being exchanged for a nuget.org key.
  The `publish-release` job presents the immutable-ID subject `repo:NocoreNL@122021653/little-monkey-gene@1482104088:environment:nuget-org` (as for signing in step 3, where Entra refused the name-only form `repo:NocoreNL/little-monkey-gene:...`). Check that the policy accepts it; if it does not, `NuGet/login` fails and nothing is published. The policy cannot be seen from GitHub; check it on nuget.org.
- [x] Repository variable `NUGET_USER`: the nuget.org profile name (not the e-mail address) of the account that owns the package. Set 2026-12-10.
- [ ] **Do not register a signing certificate on nuget.org.** Artifact Signing issues a new short-lived certificate every day; once any certificate is registered, nuget.org accepts only packages signed with a registered one, and every release after the next renewal would fail validation. Without a registered certificate nuget.org refuses author-signed packages too (the first `v0.1.0` push, 2026-12-26: `400 The package was signed. The owner 'Nocore' must register the signing certificate to publish signed packages.`). So `publish-release` removes the package signature (`.signature.p7s`) from the copies it pushes to nuget.org: the LittleMonkeyGene DLLs inside keep their Authenticode signature, and nuget.org adds its repository signature. GitHub Packages gets the author-signed packages.
- [ ] Optional: reserve the `LittleMonkeyGene.` ID prefix.

Deferred on 2026-12-03 until the first release. Nothing needs it before a `v*` tag; a tag pushed before this step fails at the nuget.org login with nothing published.

### 5. GitHub environments and rules

The repository is public, so the Free plan allows these.

- [x] Environments `signing` (`main`, tags `v*`) and `nuget-org` (tags `v*`), created 2026-12-03. No reviewers are required on either.
- A third environment, `staging` (created 2026-12-04, no protection rules), belongs to Mintlify: its GitHub app records its preview deployments of the `docs-site` branch there. No workflow uses it.
- [x] The `main` ruleset ("Protect main branch") and the tag ruleset ("Protect release tags") below, active since 2026-12-10 (checked 2026-12-23). Every change to `main` needs a pull request, with its review threads resolved, and passing `build`, `test-provider (sqlserver)`, `test-provider (postgres)`, `publish-trimmed`, `publish-aot`, `aikido-cli` and `SonarCloud Code Analysis` checks (the `test-provider` runs are the whole suite on SQL Server and PostgreSQL). Deletion and force pushes of `main` are blocked. Only admins may create, move or delete `v*` tags. Organisation and repository admins may bypass both rulesets.

The commands that set this up, as a repository admin. All of them have been run; they are kept to recreate the setup:

```bash
repo=NocoreNL/little-monkey-gene

# Environment "signing": only main and v* tags may use it.
gh api -X PUT "repos/$repo/environments/signing" --input - <<'JSON'
{ "deployment_branch_policy": { "protected_branches": false, "custom_branch_policies": true } }
JSON
gh api -X POST "repos/$repo/environments/signing/deployment-branch-policies" -f name=main -f type=branch
gh api -X POST "repos/$repo/environments/signing/deployment-branch-policies" -f name='v*' -f type=tag

# Environment "nuget-org": only v* tags. Add "reviewers" to require an approval before each release.
gh api -X PUT "repos/$repo/environments/nuget-org" --input - <<'JSON'
{ "deployment_branch_policy": { "protected_branches": false, "custom_branch_policies": true } }
JSON
gh api -X POST "repos/$repo/environments/nuget-org/deployment-branch-policies" -f name='v*' -f type=tag

# main: changes through pull requests, the required checks must pass, no force pushes or deletion; admins may bypass.
gh api -X POST "repos/$repo/rulesets" --input - <<'JSON'
{
  "name": "Protect main branch",
  "target": "branch",
  "enforcement": "active",
  "conditions": { "ref_name": { "include": ["~DEFAULT_BRANCH"], "exclude": [] } },
  "bypass_actors": [ { "actor_type": "OrganizationAdmin", "bypass_mode": "always" },
                     { "actor_id": 5, "actor_type": "RepositoryRole", "bypass_mode": "always" } ],
  "rules": [
    { "type": "deletion" },
    { "type": "non_fast_forward" },
    { "type": "pull_request", "parameters": {
        "required_approving_review_count": 0,
        "dismiss_stale_reviews_on_push": false,
        "require_code_owner_review": false,
        "require_last_push_approval": false,
        "required_review_thread_resolution": true } },
    { "type": "required_status_checks", "parameters": {
        "strict_required_status_checks_policy": false,
        "required_status_checks": [ { "context": "build" },
                                 { "context": "test-provider (sqlserver)" },
                                 { "context": "test-provider (postgres)" },
                                 { "context": "publish-trimmed" },
                                 { "context": "publish-aot" },
                                 { "context": "aikido-cli" },
                                 { "context": "SonarCloud Code Analysis" } ] } }
  ]
}
JSON

# v* tags: only organisation and repository admins may create, move or delete them.
gh api -X POST "repos/$repo/rulesets" --input - <<'JSON'
{
  "name": "Protect release tags",
  "target": "tag",
  "enforcement": "active",
  "conditions": { "ref_name": { "include": ["refs/tags/v*"], "exclude": [] } },
  "rules": [ { "type": "creation" }, { "type": "update" }, { "type": "deletion" } ],
  "bypass_actors": [ { "actor_type": "OrganizationAdmin", "bypass_mode": "always" },
                     { "actor_id": 5, "actor_type": "RepositoryRole", "bypass_mode": "always" } ]
}
JSON
```

The quality gate check (`SonarCloud Code Analysis`) is one of the `required_status_checks` of the `main` ruleset. For Dependabot pull requests, which are not analysed, the `sonar-skipped` job of `ci.yml` posts a successful status with that name once the build has passed, saying the analysis was skipped; `main` is analysed after the merge. Fork pull requests get no such status (their token cannot write statuses), so they wait for an admin merge.

## Cutting a release

1. On a branch, move the entries of `src/LittleMonkeyGene.Generators/AnalyzerReleases.Unshipped.md` to `AnalyzerReleases.Shipped.md` under a `## Release X.Y.Z` heading (leave the Unshipped file with its headers only). In `CHANGELOG.md`, turn "Unreleased" into `## X.Y.Z` and add an empty "Unreleased" above it. For 0.1.0 both are done: everything up to the first tag goes in the `0.1.0` section, which has no "Unreleased" above it; add one after the tag.
2. On the same branch, date the version heading in `CHANGELOG.md` (`## X.Y.Z — YYYY-MM-DD`, the day of the tag) and, for 0.1.0, drop its "in preparation" sentence and the matching status lines in `README.md` and `docs/api/index.mdx`, so the commit that is tagged carries the date, and merge the branch to `main`.
3. Tag the merge commit on `main` and push the tag:
   ```bash
   git switch main && git pull
   git tag vX.Y.Z
   git push origin vX.Y.Z
   ```
4. `ci.yml` builds version `X.Y.Z` (MinVer reads the tag), signs it, runs the Aikido release scan (when `AIKIDO_RELEASE_GATE` is `'true'`), checks that the tag is on `main`, and publishes to nuget.org and GitHub Packages. If `nuget-org` requires a reviewer, approve the deployment in the run.

### The GraphQL package and nuget.org

`LittleMonkeyGene.GraphQL` depends on Hot Chocolate's `ChilliCream.Nitro.App`, which is not MIT-licensed. On 2026-12-26 the owner decided to release it to nuget.org from 0.1.0 on, with that dependency documented; `GRAPHQL_NUGET_RELEASE` is `true` since then. The switch stays, so the package can be held back again:

- The step *Choose the packages for nuget.org* in `publish-release` copies the signed packages (and their symbol packages) to the folder the nuget.org push reads, **skipping `LittleMonkeyGene.GraphQL*.nupkg` and `.snupkg` unless the repository variable `GRAPHQL_NUGET_RELEASE` is `'true'`**. Each skipped package is logged as a notice (*GraphQL package not released to nuget.org*) in the run's summary, and the step lists what does go to nuget.org.
- GitHub Packages is unaffected: the release job pushes every package there, and so do the previews from `main`.
- To release the GraphQL package to nuget.org once the licence is settled: Settings → Secrets and variables → Actions → Variables → New repository variable `GRAPHQL_NUGET_RELEASE` = `true` (or `gh variable set GRAPHQL_NUGET_RELEASE --body true`).
- If `GRAPHQL_NUGET_RELEASE` is unset again, say in the "Install" section of `README.md`, in `docs/api/index.mdx`, in the GraphQL and getting-started guides and in the CHANGELOG that the GraphQL package is on GitHub Packages only.

A failed release can be re-run from the Actions tab; pushes skip versions that a feed already has. A version that reached nuget.org cannot be replaced; fix forward with a new patch version.

## Versions

MinVer derives the version from the latest `v*` tag reachable from the commit:

| Commit | Version |
|---|---|
| Tagged `v0.1.0` | `0.1.0` |
| Five commits after `v0.1.0` | `0.1.1-alpha.0.5` |
| No tag yet | `0.0.0-alpha.0.<height>` |

The assembly version is `<major>.0.0.0`; the file version and informational version carry the full version and commit.

## API docs

`docs.yml` builds the API reference with DotNetDocs on every pull request and push that touches `src/`, `docs/api/` or the build configuration. On a push to `main`, the `publish` job force-pushes the site as a single commit to the **`docs-site`** branch: the generated `docs.json` and `api-reference/`, with `index.mdx` and `guides/` from `docs/api/`. Mintlify deploys that branch. `main` never holds generated pages.

Site settings (name, colours, links) live in `docs/api/docs.template.json`; DotNetDocs adds the API reference navigation to it. The workflow removes empty navigation groups, because DotNetDocs adds an empty "Getting Started" group when there are no conceptual pages.

One-time Mintlify setup:

- [x] Mintlify account (2026-12-03).
- [x] Mintlify GitHub app connected to `NocoreNL/little-monkey-gene`, deploying branch **`docs-site`** from the repository root (2026-12-04).
- [x] The site is live at **https://nocore.mintlify.site** (checked 2026-12-04: home page and API reference pages).
- [ ] Optional: a custom domain.

When connecting, Mintlify may complain that the default branch has no `docs.json`; choosing the `docs-site` branch in the dashboard was enough on 2026-12-04.

The `docs-site` branch exists after the first push to `main` that runs `docs.yml` (the merge of the pull request that added the `publish` job does that).

## Open work

As of 2026-12-23:

1. ~~Connecting Mintlify~~ Done 2026-12-04: https://nocore.mintlify.site deploys the `docs-site` branch.
2. ~~Rulesets for `main` and `v*` tags~~ Done 2026-12-10 (see step 5).
3. **nuget.org trusted publishing** (step 4): before the first release. Check that nuget.org accepts the immutable-ID subject `repo:NocoreNL@122021653/little-monkey-gene@1482104088:environment:nuget-org`.
4. **First release** `v0.1.0`: the `0.1.0` heading is dated 2026-12-26 and the "in preparation" lines are gone; tag once step 4 is done. Afterwards add an empty "Unreleased" section above `0.1.0` in `CHANGELOG.md`.
