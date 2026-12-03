# CI/CD, analysis, signing, packaging and documentation

Date: 2026-12-03. Status: approved 2026-12-03.

## Intent

The engineering standards of little-monkey-gene (see "Engineering standards" in the vault note *Introduction*) list five things as planned after spike 3: a CI/CD pipeline, SonarCloud analysis, an Aikido security scan, and a DotNetDocs help file. Jan-Willem added Authenticode signing and NuGet publishing when starting this task. Spike 3 and the in-process API (pull requests 1 and 2) are merged, so the library has a real public surface to build, check, sign, ship and document.

These are standing requirements, not polish: every change to `main` must be built, tested, analysed and scanned, and what we ship must be signed and traceable to a commit.

## Goals

1. Every pull request and every push to `main` builds the solution, runs all tests with coverage, and reports to SonarCloud. Warnings stay errors.
2. Aikido checks every pull request, and blocks a public release on open findings.
3. The two `src` projects ship as NuGet packages whose DLLs and package are Authenticode-signed through Azure Artifact Signing (formerly Trusted Signing).
4. Publishing is staged: every merge to `main` publishes a preview to the private GitHub Packages feed of NocoreNL; a version tag `v*` publishes a release to nuget.org.
5. API reference documentation is generated from the XML doc comments with DotNetDocs, and its build runs in CI.

## Non-goals

- Strong-name signing. Decided: Authenticode only, no `.snk`.
- Hosting the documentation site. The docs build produces a Mintlify site as a CI artifact; publishing it on Mintlify needs a Mintlify account and is a later step.
- Multi-targeting the Core library. It stays `net11.0`.
- Release notes automation, changelog generation, GitHub Releases.

## Anti-goals (failure even if it works)

- A long-lived secret that can publish to nuget.org or sign code is stored in GitHub. Signing and nuget.org publishing use OIDC only.
- A package reaches nuget.org that was not built, tested and scanned from the exact tagged commit.
- An unsigned package, or a package with unsigned `LittleMonkeyGene.*` DLLs, is published to either feed.
- Pull requests from forks or Dependabot can reach the signing or publishing credentials.
- The pipeline needs Windows minutes on pull requests.

## Constraints

- Repository: `NocoreNL/little-monkey-gene`, made public on 2026-12-03 for this work (the NocoreNL organisation is on GitHub Free, which offers environments, branch protection and rulesets only for public repositories). GitHub Actions; default branch `main`. Actions minutes, Windows included, are free for public repositories.
- SDK `11.0.100` from `global.json`; tests run on Microsoft.Testing.Platform (`global.json` `test.runner`). `dotnet test --collect:"XPlat Code Coverage"` does not apply on that runner.
- `TreatWarningsAsErrors` is on for all projects; StyleCop and XML docs are enforced for `src`.
- SonarCloud and Aikido are paid plans owned by Jan-Willem.
- Azure Artifact Signing signs PE files only on Windows (`dotnet/sign` limitation).
- `LittleMonkeyGene.Generators` is a `netstandard2.0` Roslyn component; it must reach users as an analyzer, not as a library reference.

## Approaches considered

| | Approach | Trade-off |
|---|---|---|
| **A (chosen)** | Build, test, analyse and pack on Ubuntu; one small Windows job signs with `dotnet/sign`; publish from Ubuntu | Windows only on `main` and tags; signing through Microsoft's own tool |
| B | Everything on a Windows runner | Simpler YAML, but every PR runs slower; no other gain |
| C | Sign DLLs with `azure/artifact-signing-action` before packing, then sign the package | Two signing passes for the same result as A |
| A' | As A, but sign on Linux with SignUniversal.Cli | No Windows at all, but a single-maintainer tool from mid-2026 (1 star, ~1.2k downloads) handling the signing account, and DLL signatures cannot be verified on Linux |

Jan-Willem picked **A** on 2026-12-03, after weighing A' explicitly.

## Design

### Workflows

Two workflow files under `.github/workflows/`.

**`ci.yml`** — triggers: `pull_request` to `main`, `push` to `main`, `push` of tags `v*`, `workflow_dispatch`.

Jobs:

1. **`build`** (ubuntu-latest; runs always)
   - Checkout with full history (`fetch-depth: 0`; MinVer and SonarCloud need it).
   - Setup .NET from `global.json`; setup Java 17+ for the Sonar scanner.
   - `dotnet sonarscanner begin` (skipped when the `SONAR_TOKEN` secret is unavailable, which is the case on PRs from forks; Dependabot gets `SONAR_TOKEN` as a Dependabot secret so its PRs are analysed — it is neither a signing nor a publishing credential).
   - `dotnet build -c Release`.
   - `dotnet test -c Release --no-build` with coverage (see "Coverage").
   - `dotnet sonarscanner end`.
   - `dotnet pack -c Release --no-build -o artifacts/unsigned`.
   - Upload `artifacts/unsigned` as artifact `packages-unsigned`.
   - Upload test results (TRX) and coverage as artifacts, also on failure.
2. **`sign`** (windows-latest; only on push to `main` and tags `v*`, never on PRs; needs `build`; GitHub environment `signing`)
   - Download `packages-unsigned`.
   - `azure/login` with OIDC (federated credential; client ID, tenant ID, subscription ID as non-secret variables).
   - `dotnet tool` install `sign` (pinned version) and run `sign code artifact-signing` (or `trusted-signing`, whichever the pinned version names it) over `*.nupkg`. This signs the `LittleMonkeyGene.*` DLLs inside each package and then the package itself. Timestamp server: `http://timestamp.acs.microsoft.com`.
   - Verify: `dotnet nuget verify --all` on each package, and an Authenticode check (`Get-AuthenticodeSignature`) on the DLLs extracted from each package. Fail the job if any check fails.
   - Upload as artifact `packages-signed`.
3. **`publish-preview`** (ubuntu-latest; only on push to `main`; needs `sign`; permissions `packages: write`)
   - Download `packages-signed`; `dotnet nuget push` to `https://nuget.pkg.github.com/NocoreNL/index.json` with `GITHUB_TOKEN`.
4. **`aikido-release-gate`** (ubuntu-latest; only on tags `v*`; needs `build`)
   - Runs Aikido's CI release-gating scan with the `AIKIDO_SECRET_KEY` secret; fails on open findings at or above the threshold configured in Aikido.
5. **`publish-release`** (ubuntu-latest; only on tags `v*`; needs `sign` and `aikido-release-gate`; GitHub environment `nuget-org`; permissions `id-token: write`)
   - Check that the tagged commit is reachable from `main` (`git merge-base --is-ancestor`); fail otherwise.
   - `NuGet/login` (trusted publishing, nuget.org user from a non-secret variable), then `dotnet nuget push` to nuget.org with the short-lived key. Also push to GitHub Packages so the private feed holds the release.

**`docs.yml`** — triggers: `pull_request` and `push` to `main` touching `src/**`, `docs/api/**` or the workflow; `workflow_dispatch`. Builds the DotNetDocs project and uploads the generated Mintlify site as an artifact. PR builds fail on documentation build errors.

Workflow-wide: `permissions: contents: read` at the top, widened per job; `concurrency` cancels superseded PR runs but never runs on `main` or tags; third-party actions pinned to a commit SHA with the version in a comment.

### Coverage

Add `Microsoft.Testing.Extensions.CodeCoverage` to the three test projects (central version in `Directory.Packages.props`) and run `dotnet test` with `--coverage --coverage-output-format xml` (Visual Studio coverage XML, which SonarCloud reads via `sonar.cs.vscoveragexml.reportsPaths`). TRX via `Microsoft.Testing.Extensions.TrxReport` for `sonar.cs.vstest.reportsPaths`.

The user-level instructions describe Coverlet with `--collect:"XPlat Code Coverage"`; that no longer works with this repository's test runner. The README documents the new local command, which keeps the `TestResults/Coverage` folder and the ReportGenerator flow (ReportGenerator reads Visual Studio coverage XML as well).

### SonarCloud

- Scanner: `dotnet-sonarscanner` as a local tool in `.config/dotnet-tools.json`.
- Organisation key and project key as repository variables `SONAR_ORGANIZATION` and `SONAR_PROJECT_KEY`; token as secret `SONAR_TOKEN`.
- Automatic Analysis in SonarCloud must be turned off for the project (it conflicts with CI analysis).
- Exclusions: test projects are marked as test code (`sonar.cs.*` handles this through the `IsTestProject` detection); `docs/**` excluded from analysis.
- Pull request decoration through SonarCloud's GitHub app; the quality gate result is reported as a check. Making it a required check is a branch-protection setting, see "Setup outside the repository".

### Aikido

- **Pull requests:** Aikido's dashboard PR gating via its GitHub app (Aikido's current recommendation; no CI minutes). Configured in the Aikido dashboard, not in the repository.
- **Releases:** the `aikido-release-gate` job above, so a nuget.org release cannot bypass the scan even if the dashboard gate was snoozed on a PR.

### Packaging

- **Package IDs:** `LittleMonkeyGene` is not used yet; IDs follow project names. `LittleMonkeyGene.Core` is the one package users install. It carries the generator in `analyzers/dotnet/cs/LittleMonkeyGene.Generators.dll`, so installing Core gives the hooks and the generator together. `LittleMonkeyGene.Generators` is not packed separately (`IsPackable=false`).
  - Mechanism: a `ProjectReference` from Core to Generators with `ReferenceOutputAssembly="false"`, plus a pack target that adds the generator DLL under `analyzers/dotnet/cs`. The generator DLL is therefore inside the Core package and is signed by the same `sign` run.
- **Metadata** in `Directory.Build.props` for `src` projects: `Authors`, `Company` (`Nocore`), `Copyright`, `PackageProjectUrl`, `RepositoryUrl`, `PackageLicenseExpression` `MIT`, `PackageReadmeFile` (a short package README in the repository root), `PackageTags`, `PackageIcon` (left out until an icon exists).
- **Deterministic and traceable:** `ContinuousIntegrationBuild=true` when `GITHUB_ACTIONS` is set, SourceLink (built into the SDK for GitHub; works because the repository is public), `EmbedUntrackedSources`, symbol packages (`.snupkg`) published alongside, `PublishRepositoryUrl`.
- **Versions:** MinVer reads the latest `v*` tag. A tag `v0.1.0` gives `0.1.0`; commits after it on `main` give `0.1.1-alpha.0.<height>`. Before any tag: `0.0.0-alpha.0.<height>`. `MinVerTagPrefix=v`. The assembly version is `<major>.0.0.0`, the file version carries the full version.
- **Analyzer release tracking:** `AnalyzerReleases.Unshipped.md` moves to `Shipped.md` as part of cutting the first release; the plan does this when `v0.1.0` is tagged, not now.

### Signing (Azure Artifact Signing)

- Authentication: OIDC from GitHub Actions to an Entra app registration with a federated credential scoped to the `signing` environment of this repository. The app has the *Artifact Signing Certificate Profile Signer* role (or the current name) on the certificate profile.
- Non-secret repository variables: `AZURE_CLIENT_ID`, `AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID`, `SIGNING_ENDPOINT`, `SIGNING_ACCOUNT`, `SIGNING_CERTIFICATE_PROFILE`.
- What is signed: the `LittleMonkeyGene.*.dll` files inside the packages, and the `.nupkg` files themselves (author signature). Third-party DLLs are never in our packages.
- The certificate profile must be **Public Trust**: nuget.org accepts an author signature only from a certificate that chains to a root Windows trusts by default.
- **No certificate is registered on nuget.org (decision).** Artifact Signing renews its certificate daily, while nuget.org, once a certificate is registered, accepts only packages signed with a registered certificate. Registering one would make every release after the next renewal fail validation. With no registered certificate, nuget.org accepts packages signed with any valid certificate, so the author signature is kept and checked by consumers, and nuget.org adds its repository signature.
- The `signing` environment is restricted to `main` and `v*` tags (deployment branch policy), which is what keeps PRs from forks and Dependabot away from it.

### Documentation (DotNetDocs)

- A documentation project `docs/api/LittleMonkeyGene.Docs.docsproj` using the `DotNetDocs.Sdk` MSBuild SDK (pinned version), referencing the two `src` projects, with `DocumentationType` Mintlify.
- Conceptual pages (getting started, hooks, in-process API) are left for later; the first version is the API reference plus a short index page (what the library is, link to the repository).
- Generated output goes to a git-ignored folder; CI uploads it as artifact `docs-site`.
- Risk: `DotNetDocs.Sdk` tries to install `CloudNimble.EasyAF.Tools` for Mintlify features, which may need access approval from CloudNimble. The plan starts with a short spike that builds the docs project locally; if that tool is required and unavailable, we stop and report before building the rest of the docs work.
- The `.docsproj` is added to `LittleMonkeyGene.slnx` only if it does not break `dotnet build` of the solution on machines without the docs tooling; otherwise it builds from its own workflow only.

### Repository files added

- `.github/workflows/ci.yml`, `.github/workflows/docs.yml`
- `.github/dependabot.yml`: weekly updates for `nuget` and `github-actions`, grouped.
- `.config/dotnet-tools.json`: `dotnet-sonarscanner`, `sign`, `dotnetdocs` (pinned).
- `LICENSE`: MIT.
- `README.md`: what the library is, the local build/test/coverage commands, how releases work (tag `vX.Y.Z` on `main`), CI badges. Also used as the package README.
- `docs/release-process.md`: the setup outside the repository (below) and how to cut a release.
- Updates to `Directory.Build.props`, `Directory.Packages.props`, `.gitignore`, the `src` and test project files.

### Setup outside the repository (Jan-Willem)

Things the pipeline needs that cannot be done from the repository. `docs/release-process.md` lists them as a checklist:

1. SonarCloud: import the repository, turn off Automatic Analysis, add `SONAR_TOKEN` secret and the two variables.
2. Aikido: connect the repository, enable PR gating, create a CI token, add `AIKIDO_SECRET_KEY` secret.
3. Azure: Artifact Signing account and certificate profile (existing), Entra app with federated credential for `repo:NocoreNL/little-monkey-gene:environment:signing`, signer role on the profile, and the six variables.
4. nuget.org: add a trusted publishing policy for this repository, workflow `ci.yml` and environment `nuget-org`, and set the `NUGET_USER` variable to the owning account's profile name. Do **not** register a signing certificate (see "Signing"). Optionally reserve the `LittleMonkeyGene.*` prefix.
5. GitHub: create environments `signing` (deployment refs: `main` and tags `v*`) and `nuget-org` (tags `v*`, optionally a required reviewer); a ruleset on `main` requiring a pull request, the `build` check and the SonarCloud quality gate; a tag ruleset restricting who may create `v*` tags. The builder may create the environments and rulesets with `gh api` (the repository is public, so the Free plan allows them) after Jan-Willem has seen the exact settings.

Until these exist, the jobs that need them must skip cleanly on `main` (signing and publishing skip when `AZURE_CLIENT_ID` is not set) rather than fail every push. On tags they fail, because a release without them must not happen.

## Testing the pipeline

- Local: `dotnet build`, `dotnet test` with coverage, `dotnet pack`, and inspection of the package layout (`analyzers/dotnet/cs`, README, SourceLink) before the first push.
- A test project consuming the packed Core package from a local folder feed, built in the `build` job after `pack`, proves the generator runs from the package (a sample `[ApiContext]` compiles and its generated wiring is present). This is the one new test this work adds.
- The workflow itself is proven on the pull request (the `build` job), then on the merge to `main` (sign and preview publish, once setup step 3 is done). The first nuget.org release (`v0.1.0`) is not part of this work; it is cut when Jan-Willem decides the API is ready.

## Left to the builder

- Exact action versions and SHAs; exact `sign` CLI subcommand names for the pinned version.
- Whether the generator goes into Core through a pack target or `TfmSpecificPackageFile`, as long as the package-consumption test passes.
- README wording beyond the points listed.
- Dependabot grouping details.

## Decided after the builder check

- **License: MIT** (Jan-Willem, 2026-12-03). A `LICENSE` file in the repository root, copyright holder Nocore; packages use `PackageLicenseExpression` `MIT`.
