# Usage Guides on the Documentation Site — Design

**Status:** approved 2026-12-10. It ships in PR #23 with 0.1.0.

## Intent
Readers of the 0.1.0 documentation site (https://nocore.mintlify.site) should be able to learn the whole library from the site itself. Today the site holds only the generated API reference and a landing page. Usage material lives in a 350-line README that leaves out getting started, the basic hook kinds, GraphQL and the in-process API.

## Reader
The owner's answer: a .NET developer, comfortable with ASP.NET Core and EF Core, who is new to this library. The guides draw no comparisons with RESTier: its docs are poor, and its usage would conflict with this library's. The one exception is a separate page, "Moving from RESTier". It maps RESTier's concepts to this library's, for readers making the move, and gets them to a running API.

## Goals
- Usage guides cover every feature that ships in 0.1.0.
- The examples come from the Shop sample (`samples/LittleMonkeyGene.Samples.Shop`, `samples/LittleMonkeyGene.Samples.Tenancy`), so they match code the tests exercise.
- Every behavioural claim matches the code. Refusals, messages and limits are stated as they actually are.
- The guides are published by the existing pipeline when PR #23 merges.

## Non-goals
- Contributor or internal documentation (spikes, findings, release process). Those stay in `docs/`.
- A versioned docs site.
- Changes to the generated API reference.

## Anti-goals
- Claims the code doesn't back up, such as advertising features that are refused.
- Duplicating the API reference member by member. The guides link to it instead.

## Approaches
1. **Chosen: hand-written `.mdx` guides in `docs/api/guides/`.** They are added to the navigation in `docs.template.json` and to the upload list in `docs.yml`. This is simple, it fits the existing pipeline, and the guides are reviewed in pull requests like code.
2. DotNetDocs conceptual pages (`ConceptualDocsEnabled`). Rejected: they generate placeholder structure per namespace that we would fight.
3. Keep growing the README. Rejected: it is already unwieldy, and it is not on the site.

## Guides (navigation group "Guides", in this order)
1. Getting started: install, a marked context, the generated registration, `MapOData`, GraphQL, a first request.
2. Hooks: filters, scopes, authorizers, write steps, wrappers, validators, after-commit, order, caller contexts.
3. Hooks on base types and in other projects.
4. Shaping the API (`IConfigureApi`: hidden sets, nested-only sets, hidden navigations).
5. Query sources (`IQuerySource<T>`).
6. Operations: functions and actions, binding, units of work, arguments and validation.
7. OData: queries, navigation paths, `$expand`, writes, ETags, limits.
8. GraphQL: schema, queries, mutations, operations, limits, the Nitro licence note.
9. In-process API: typed calls and caller contexts.
10. OpenAPI.
11. Analyzer rules: a table of LMG001–LMG038, each with a one-line fix.
12. Trimming, AOT and databases: providers, the compiled model, the lateral-join setting.
13. Moving from RESTier: a table mapping each RESTier concept to its counterpart here (the `ApiBase`/`EntityFrameworkApi` class, the `OnFilter`/`CanInsert`/`OnInserting` conventions, `[Operation]` methods, query and submit interceptors, routing setup), followed by the steps to a running API. It is the last page of the group.

## Other changes
- `index.mdx` links to Getting started.
- The README becomes an overview that links to the guides. It keeps install, build and test, and the licence.
- `docs.yml` uploads `docs/api/guides`, and its "Require generated pages" step also checks for one guide.

## Left to the builder
- The exact headings inside each page.
- Mintlify components (`<Steps>`, `<Tabs>`, `<Warning>`), used where they help.
- How much code each page shows.
