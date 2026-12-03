# Release process

How the pipeline builds, signs and publishes `LittleMonkeyGene.Core`, what has to be set up outside the repository, and how to cut a release. Design: `docs/superpowers/specs/2026-12-03-ci-cd-design.md`.

## What runs when

| Event | `ci.yml` jobs | Result |
|---|---|---|
| Pull request to `main` | `build`, `aikido-cli` | Build (warnings as errors), tests with coverage, SonarCloud analysis, pack, package layout check, install in a consumer project; the locked Aikido CLI installs and starts |
| Push to `main` | `build`, `sign`, `publish-preview` | Signed preview, for example `0.1.1-alpha.0.5`, on the NocoreNL GitHub Packages feed. `sign` and `publish-preview` are skipped until `AZURE_CLIENT_ID` is set. When the commit already carries its `v*` tag, the version is a release and only the tag run publishes it |
| Tag `v*` | `build`, `sign`, `aikido-release-gate`, `publish-release` | Signed release on nuget.org and GitHub Packages. Before signing, the tag must be `vMAJOR.MINOR.PATCH[-prerelease]`, match the package version and point at a commit on `main`; SonarCloud analysis and the Aikido scan are required |

`docs.yml` builds the API reference with DotNetDocs on changes to `src/` or `docs/api/` and uploads it as the `docs-site` artifact.

Aikido also checks every pull request through its GitHub app (dashboard PR gating); that needs no workflow.

## Setup outside the repository

Until a step is done, the jobs that need it skip on pull requests and `main`, and fail on a version tag: a release never ships without signing, SonarCloud analysis or the Aikido scan.

### 1. SonarCloud

- [ ] Import `NocoreNL/little-monkey-gene` in SonarCloud.
- [ ] Turn off Automatic Analysis for the project (Administration → Analysis Method).
- [ ] Repository variables `SONAR_ORGANIZATION` and `SONAR_PROJECT_KEY` (the README badge assumes the key `NocoreNL_little-monkey-gene`).
- [ ] Repository secret `SONAR_TOKEN`, and the same token as a Dependabot secret so Dependabot pull requests are analysed:
  `gh secret set SONAR_TOKEN` and `gh secret set SONAR_TOKEN --app dependabot`.

### 2. Aikido

- [ ] Connect the repository in Aikido and turn on PR gating in the dashboard.
- [ ] Create a CI token (Settings → Integrations → Continuous Integration) and store it as repository secret `AIKIDO_CLIENT_API_KEY`.
- The release gate runs the CLI pinned in `build/aikido/package-lock.json`; Dependabot keeps it current. To regenerate the lock by hand, run `npm install --package-lock-only --ignore-scripts` twice in `build/aikido`: the first pass still lists the extraneous development packages from the CLI's published shrinkwrap, the second drops them.

### 3. Azure Artifact Signing

The signing account and a **Public Trust** certificate profile must exist (nuget.org only accepts certificates that chain to a root Windows trusts).

- [ ] An Entra app registration (or user-assigned managed identity) with a federated credential for GitHub Actions: organisation `NocoreNL`, repository `little-monkey-gene`, entity type **Environment**, environment `signing`. Subject: `repo:NocoreNL/little-monkey-gene:environment:signing`.
- [ ] Give it the *Artifact Signing Certificate Profile Signer* role (formerly *Trusted Signing Certificate Profile Signer*) on the certificate profile.
- [ ] Repository variables: `AZURE_CLIENT_ID`, `AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID`, `SIGNING_ENDPOINT` (the regional endpoint, for example `https://weu.codesigning.azure.net`), `SIGNING_ACCOUNT`, `SIGNING_CERTIFICATE_PROFILE`.

### 4. nuget.org

- [ ] Add a trusted publishing policy (account menu → Trusted Publishing): repository owner `NocoreNL`, repository `little-monkey-gene`, workflow file `ci.yml`, environment `nuget-org`.
- [ ] Repository variable `NUGET_USER`: the nuget.org profile name (not the e-mail address) of the account that owns the package.
- [ ] **Do not register a signing certificate on nuget.org.** Artifact Signing renews its certificate daily; once any certificate is registered, nuget.org accepts only packages signed with a registered one, and every release after the next renewal would fail validation. Without a registered certificate nuget.org accepts the author signature from any valid certificate.
- [ ] Optional: reserve the `LittleMonkeyGene.` ID prefix.

### 5. GitHub environments and rules

The repository is public, so the Free plan allows these. Run them once, as a repository admin:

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

# main: changes through pull requests, the build must pass, no force pushes or deletion.
gh api -X POST "repos/$repo/rulesets" --input - <<'JSON'
{
  "name": "main",
  "target": "branch",
  "enforcement": "active",
  "conditions": { "ref_name": { "include": ["~DEFAULT_BRANCH"], "exclude": [] } },
  "rules": [
    { "type": "deletion" },
    { "type": "non_fast_forward" },
    { "type": "pull_request", "parameters": {
        "required_approving_review_count": 0,
        "dismiss_stale_reviews_on_push": false,
        "require_code_owner_review": false,
        "require_last_push_approval": false,
        "required_review_thread_resolution": false } },
    { "type": "required_status_checks", "parameters": {
        "strict_required_status_checks_policy": false,
        "required_status_checks": [ { "context": "build" } ] } }
  ]
}
JSON

# v* tags: only repository admins may create, move or delete them.
gh api -X POST "repos/$repo/rulesets" --input - <<'JSON'
{
  "name": "release tags",
  "target": "tag",
  "enforcement": "active",
  "conditions": { "ref_name": { "include": ["refs/tags/v*"], "exclude": [] } },
  "rules": [ { "type": "creation" }, { "type": "update" }, { "type": "deletion" } ],
  "bypass_actors": [ { "actor_id": 5, "actor_type": "RepositoryRole", "bypass_mode": "always" } ]
}
JSON
```

After SonarCloud has analysed the repository once, add its quality gate check (`SonarCloud Code Analysis`) to the `required_status_checks` of the `main` ruleset.

## Cutting a release

1. On a branch, move the entries of `src/LittleMonkeyGene.Generators/AnalyzerReleases.Unshipped.md` to `AnalyzerReleases.Shipped.md` under a `## Release X.Y.Z` heading, and merge it to `main`.
2. Tag the merge commit on `main` and push the tag:
   ```bash
   git switch main && git pull
   git tag vX.Y.Z
   git push origin vX.Y.Z
   ```
3. `ci.yml` builds version `X.Y.Z` (MinVer reads the tag), signs it, runs the Aikido release scan, checks that the tag is on `main`, and publishes to nuget.org and GitHub Packages. If `nuget-org` requires a reviewer, approve the deployment in the run.

A failed release can be re-run from the Actions tab; pushes skip versions that a feed already has. A version that reached nuget.org cannot be replaced; fix forward with a new patch version.

## Versions

MinVer derives the version from the latest `v*` tag reachable from the commit:

| Commit | Version |
|---|---|
| Tagged `v0.1.0` | `0.1.0` |
| Five commits after `v0.1.0` | `0.1.1-alpha.0.5` |
| No tag yet | `0.0.0-alpha.0.<height>` |

The assembly version is `<major>.0.0.0`; the file version and informational version carry the full version and commit.
