# CI/CD findings

Date: 2026-12-03. Design: `docs/superpowers/specs/2026-12-03-ci-cd-design.md`. Plan: `docs/superpowers/plans/2026-12-03-ci-cd.md`.

## DotNetDocs (task 1 spike)

- `DotNetDocs.Sdk` 2.0.1 builds the API reference on macOS with the .NET 11 SDK. It did not ask for `CloudNimble.EasyAF.Tools` or any access-restricted tool.
- It does not build the documented projects; it reads `bin/<Configuration>/<tfm>/<name>.dll` and its XML file. The solution must be built in the same configuration first.
- It finds documented projects by scanning the folder above the `.docsproj` for packable projects. `docs/api/` is two levels down, so the project sets `SolutionDir` to the repository root.
- Output, all generated: `api-reference/`, `conceptual/` (placeholder `.mdz` files) and `docs.json`, next to the `.docsproj`. It warns when `index.mdx` is missing.
- The extension method class in `Microsoft.Extensions.DependencyInjection` gets its own `Microsoft` namespace folder.

## Packaging

- The generator reaches the Core package through a `ProjectReference` with `ReferenceOutputAssembly="false"` and a target on `TargetsForTfmSpecificContentInPackage` that asks the generator project for its `GetTargetPath`. `build/check-package.sh` and `tests/PackageConsumer` prove the layout and that the generator runs from the package.
- The consumer restores into its own `obj/packages`, because locally every pack before the first tag has the same version and the global packages folder would serve a stale copy.

## Coverage

- On Microsoft.Testing.Platform, `--coverage --coverage-output-format xml --report-trx` needs `Microsoft.Testing.Extensions.CodeCoverage` and `Microsoft.Testing.Extensions.TrxReport`; xunit.v3 4.0.3 did not conflict with the TRX extension.
- The run writes the same coverage three times: top-level `TestResults/*.xml`, a per-machine copy and a `merged/` file. SonarCloud and ReportGenerator read only the top level.

## SonarCloud

- The SonarScanner's MSBuild targets set `TreatWarningsAsErrors` to `false` for the build they analyse (`SonarQube.Integration.targets`). The workflow therefore builds once with warnings as errors before `sonarscanner begin`, and again for analysis.

## Signing

- `sign` 0.9.1-beta.26552.4 names the provider `artifact-signing` (`trusted-signing` is kept as an alias); the options are `--artifact-signing-endpoint`, `--artifact-signing-account`, `--artifact-signing-certificate-profile`. The README does not document them; they were read from the tool itself.
- The tool restores on macOS but only runs on Windows.

## Aikido

- Aikido's documented secret name is `AIKIDO_CLIENT_API_KEY`; the design said `AIKIDO_SECRET_KEY`. The workflow follows Aikido.

## Review follow-up

- `IsSourceProject` used to test whether the project path contains `/src/`. A clone under any folder named `src` (for example `~/src/little-monkey-gene`) made the test projects source projects too, and on Windows nothing matched. It now compares against this repository's own `src` folder with native separators; checked with a worktree under `/tmp/src/`.
- `SONAR_TOKEN` and the Aikido key reach only the steps that use them; the jobs see whether they exist, not their values. Push tokens go through `env:`, not into the generated scripts.
- The Aikido CLI is installed from `build/aikido/package-lock.json` with `npm ci --ignore-scripts`. The CLI's published shrinkwrap lists its development packages (`ts-node` and others, 44 entries, one with a low-severity advisory in `diff`) as extraneous; a second `--package-lock-only` pass drops them, leaving 87 packages and no advisories. The `diff` override stays as a guard.
- Pushes to `main` and tags no longer share a concurrency group, so no queued run is replaced. A `main` run whose commit already carries its `v*` tag does not publish a preview of the release version.

## SonarCloud secretless analysis

- SonarCloud's onboarding offered `SonarSource/sonarqube-auth-action`, which exchanges the job's GitHub OIDC token for a 30-minute token scoped to the bound project and returns the organisation and project key. It replaces the `SONAR_TOKEN` secret and the two repository variables of the design. The token is passed only to the begin and end steps (`export-env: false`).
- The onboarding's own workflow (Windows, a second build, no coverage) was not added; the login step went into the existing `build` job.
- Because `build` now holds `id-token: write` on same-repository pull requests, the Azure federated credential and the nuget.org trusted publishing policy must both be bound to their environments (`signing`, `nuget-org`), never to the workflow alone.

## Azure signing setup

- The existing Artifact Signing account `as-weu-artifact-signing` (Noclan tenant) has one Public Trust profile, `cert-noc-services`, subject *Nocore Services B.V.*; the packages, licence and signature description use that name.
- App registration `little-monkey-gene-signing` has no secret, one federated credential (`repo:NocoreNL/little-monkey-gene:environment:signing`) and only the *Artifact Signing Certificate Profile Signer* role on that profile. With no role on a subscription, `azure/login` runs with `allow-no-subscriptions`, and `AZURE_SUBSCRIPTION_ID` is not used.
- The `signing` environment accepts `main` and `v*` tags; `nuget-org` accepts `v*` tags. Signing cannot be tried from a feature branch: the first real signing run is the merge of pull request 3.

## First signing run (merge of pull request 3)

- The first `sign` job failed at `azure/login` with `AADSTS700213`: the repository presents OIDC subjects with immutable IDs, `repo:NocoreNL@122021653/little-monkey-gene@1482104088:environment:signing`, not `repo:NocoreNL/little-monkey-gene:environment:signing`. After the federated credential was changed to that subject, the re-run signed both DLLs as *Nocore Services B.V.*, the verification passed, and `0.0.0-alpha.0.3` reached GitHub Packages. Nothing was signed or published by the failed attempt.
- The immutable form is the safer one: renaming the organisation or repository cannot hand the trust to someone else.

## Docs hosting

- `DocsJsonTemplatePath` takes a `docs.json` template for the site settings; DotNetDocs appends the API reference navigation. `ConceptualDocsEnabled=false` and `ShowPlaceholders=false` stop the placeholder `.mdz` pages, but an empty "Getting Started" group is still added; the workflow removes empty groups with `jq` before publishing.
- The site is published to an orphan `docs-site` branch (one force-pushed commit per publication) so that `main` holds no generated files and Mintlify deploys a branch that contains only the site.
- Connecting the repository failed with "No docs.json was found on this repository's default branch": Mintlify checks `main` when the repository is connected. `docs/api/docs.json` on `main` is now a complete one-page site and doubles as the DotNetDocs template; the generated site is written to `docs/api/site/` and published under `docs/api/` on `docs-site`, so both branches use the Mintlify path `/docs/api`.
