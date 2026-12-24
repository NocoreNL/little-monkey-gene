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

## Mutation testing (2026-12-24)

Stryker.NET 5.2.0, set up after the mutation leg of the peppol-factory gate: a manifest of projects and thresholds (`build/mutation/mutation-required.json`), a script that writes Stryker's configuration and judges the JSON report (`build/mutation/verify-mutation.py`, with its tests in `verify-mutation.test.py`), and a workflow (`.github/workflows/mutation.yml`). The factory's trust split (a trusted judge running untrusted agent code) and its incremental baselines were not carried over; every run here is a full run of the projects it selects.

- The tests run on Microsoft.Testing.Platform, so Stryker uses its `mtp` runner (`test-runner: mtp`, still marked preview). Per-test coverage works with it: each mutant runs only the tests that cover it. xunit v3 has no `--filter` option, so a `testCaseFilter` in the manifest is applied by Stryker itself and accepts only `FullyQualifiedName`, `Name`, `DisplayName` and `ClassName`, not traits.
- Mutants in `static readonly` field initializers are under-reported: the runner reuses its test hosts, so a type's statics are initialised under whichever mutant was active first. In `DiagnosticDescriptors.cs`, every other descriptor's id, message and `isEnabledByDefault` mutant still "survived" after `DiagnosticCatalogueTests` was added, although changing `"LMG019"` to `""` by hand fails that test. That file is therefore not pinned.
- Stryker's safe mode turns a whole method into `CompileError` when one of its mutants leaves a local unassigned (CS0165): 746 of 2941 mutants in the generators, 688 of 4382 in Core. Those are not scored, so the score covers less than the full code.
- The OData project compiles the OpenAPI converter's submodule; its mutants are created and then dropped by the `!**/OpenApi/Upstream/**` filter (7465 of 11655), which costs compile time but no test time.
- Each set is scored with its own test project only. Core is also exercised by the OData, GraphQL, parity and end-to-end tests, but adding them would multiply the run time; its score is that of `LittleMonkeyGene.Core.Tests`.

Calibration on `main` at 25ea743 (local, Apple silicon, the four projects at once on 16 cores):

| Set | Mutants (created / scored) | Score | Time |
|---|---|---|---|
| Core | 4382 / 2931 | 69.3% | 24 min, 4 test hosts |
| Generators | 2941 / 1839 | 81.6%, then 90.6% with the new tests | 1 h 15 min, 8 hosts; 1 h 47 min, 6 hosts |
| OData | 11655 / 2222 | 68.6% | 2 h 20 min, 4 hosts |
| GraphQL | 1978 / 1438 | 73.4% | 2 h 54 min, 4 hosts |

The first generators run showed two gaps, closed in the same change:

- `DiagnosticDescriptors.cs` scored 15.2%: the analyzer tests compare reported ids with the descriptors themselves, so an emptied id, title or message, or `isEnabledByDefault: false`, failed nothing. `DiagnosticCatalogueTests` holds every descriptor against `AnalyzerReleases.Shipped.md` (now embedded in the test assembly): 83.5%, the rest being the static-initializer effect above.
- `CallerChainAnalyzer.cs` scored 37.5%: LMG017 was tested through `Where`, `Skip` and `ToListAsync` only, so removing any other query member or terminal from its lists went unnoticed. `LMG017_through_every_query_member_and_terminal` covers each one: 87.5%.

The thresholds sit about 5 to 6 points below these scores, and each pinned file must keep at least 70% of its measured mutants. The weakest files with many surviving mutants, where new tests buy the most: OData `Http/ResourceWriter.cs` (49.3% of 136), `Edm/ODataSchema.cs` (42.6% of 61) and `Http/ExpandReader.cs` (49.2% of 59); Core `Sets/EntitySet{T}.cs` (36.2% of 47), `Pipeline/TargetLocator{T}.cs` (52.6% of 76) and `Operations/Running/OperationSteps.cs` (59.3% of 91); GraphQL `Schema/FilterOperators.cs` (14.3% of 21), `Execution/GraphQLRequestState.cs` (46.2% of 26) and `Execution/OperationResolver.cs` (57.8% of 45).
