# Usage Guides Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Twelve usage guides on the Mintlify site (https://nocore.mintlify.site), published with 0.1.0 from PR #23.

**Architecture:**
- Hand-written `.mdx` pages live in `docs/api/guides/`.
- `docs/api/docs.template.json` gets a "Guides" navigation group. DotNetDocs merges the API reference navigation into it.
- `docs.yml` uploads the guides with the generated site.
- `build/check-guides.sh` checks that every navigation entry has a page and that every page is in the navigation.

**Tech Stack:** Mintlify MDX, DotNetDocs.Sdk 2.0.1, bash and `jq`.

**Spec:** `docs/superpowers/specs/2026-12-10-usage-guides-design.md`

## Global Constraints

- Branch `docs/v1-plans` (PR #23). Do not push; the controller pushes.
- Reader: a .NET developer who knows ASP.NET Core and EF Core and is new to the library. Never mention or compare with RESTier, except on the one page `guides/moving-from-restier` (task 6).
- Examples come from `samples/LittleMonkeyGene.Samples.Shop` and `samples/LittleMonkeyGene.Samples.Tenancy`, copied or trimmed from the real code, never invented. A snippet that is not taken verbatim must still compile against the public API.
- Every behavioural claim (refusals, messages, limits, defaults, status codes, event ids, rule ids) is checked against `src/` before it is written. Do not advertise anything the service refuses.
- Link to the API reference pages under `/api-reference/...` instead of repeating member lists. Link paths must exist in the generated `docs/api/api-reference` tree, which you get by building the docs project.
- Mintlify page front matter: `title` and `description`. Use `<Steps>`, `<Tabs>`, `<Note>` and `<Warning>` where they help.
- Plain language, short paragraphs, sentence-case headings.
- Commit style is `docs: lower-case summary`. End every commit message with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.

## Review Focus

1. **A guide claims behaviour the code doesn't have.** Examples: a refused `$expand` form described as supported, or a wrong status code or event id. Each task's reviewer checks every claim against `src/`.
2. **A snippet doesn't match the sample.** For example, a renamed type, or a method that doesn't exist. Each task's reviewer greps every type and member named in a snippet.
3. **A link to an API reference page that doesn't exist.** `build/check-guides.sh` checks every `/api-reference/` link against the generated tree (task 1).
4. **The navigation lists a page that doesn't exist, or a page is missing from the navigation.** `build/check-guides.sh` (task 1).
5. **`docs.yml` publishes the site without the guides.** Task 1's check runs in `docs.yml`, and the artifact path includes `docs/api/guides`.

---

### Task 1: Site wiring, the check script and "Getting started"

**Files:**
- Create:
  - `docs/api/guides/getting-started.mdx`
  - `build/check-guides.sh`
- Modify:
  - `docs/api/docs.template.json`
  - `docs/api/index.mdx`
  - `.github/workflows/docs.yml`

**Interfaces:**
- Produces the navigation group `{"group": "Guides", "pages": [...]}` in `docs.template.json`, listing all thirteen pages in the spec's order:
  - `guides/getting-started`
  - `guides/hooks`
  - `guides/hooks-across-types-and-projects`
  - `guides/shaping-the-api`
  - `guides/query-sources`
  - `guides/operations`
  - `guides/odata`
  - `guides/graphql`
  - `guides/in-process-api`
  - `guides/openapi`
  - `guides/analyzer-rules`
  - `guides/trimming-aot-and-databases`
  - `guides/moving-from-restier`

  Later tasks create these files; until then `check-guides.sh` reports them missing, which is expected.
- Produces `build/check-guides.sh [site-dir]`, with `site-dir` defaulting to `docs/api`. It exits non-zero when any of these holds:
  - a navigation page under `guides/` has no `.mdx`;
  - a `.mdx` under `guides/` is not in the navigation;
  - a `/api-reference/...` link in a guide has no matching `.mdx` under `api-reference/` (anchors are ignored).

  The `api-reference` check runs only when that folder exists.

- [ ] **Step 1:** Write `build/check-guides.sh` with `jq` and `grep`, as described above. Run it now; it is expected to fail and list the twelve pages not yet written.
- [ ] **Step 2:** Add the Guides group to `docs.template.json`, before the API reference, which DotNetDocs appends.
- [ ] **Step 3:** Change `docs.yml`:
  - the upload paths gain `docs/api/guides`;
  - after "Remove empty navigation groups", add a step that runs `build/check-guides.sh docs/api`;
  - `test -f docs/api/guides/getting-started.mdx` joins "Require generated pages".
- [ ] **Step 4:** Write `getting-started.mdx`:
  - install (`dotnet add package LittleMonkeyGene.OData`);
  - mark the context with `[ApiContext]`;
  - a first filter;
  - the generated `Add{Context}Api()` registration;
  - `MapOData("odata")`;
  - GraphQL, noting the Nitro licence and that it is on GitHub Packages only for now;
  - a first request and its response;
  - where to go next.

  Take everything from `samples/LittleMonkeyGene.Samples.Shop/Program.cs` and `Shop.cs`.
- [ ] **Step 5:** Link `index.mdx` to Getting started.
- [ ] **Step 6:** Build the site:
  1. `dotnet build src/LittleMonkeyGene.Core -c Release`
  2. `dotnet build src/LittleMonkeyGene.OData -c Release`
  3. `dotnet build src/LittleMonkeyGene.GraphQL -c Release`
  4. `dotnet build docs/api/LittleMonkeyGene.Docs.docsproj -c Release`

  Then run `build/check-guides.sh docs/api`.
  Expected: the only failures are the twelve guides that don't exist yet. No `api-reference` link failures.

  Don't commit generated files. Check that `.gitignore` covers `docs/api/docs.json` and `docs/api/api-reference`; if it doesn't, fix that.
- [ ] **Step 7:** Commit: `docs: a guides section on the site, with getting started`.

### Task 2: Hooks

**Files:**
- Create:
  - `docs/api/guides/hooks.mdx`
  - `docs/api/guides/hooks-across-types-and-projects.mdx`

**Interfaces:** consumes task 1's navigation names and `check-guides.sh`.

- [ ] **Step 1:** `hooks.mdx` covers, each with a sample snippet and the failure behaviour (fail closed, hidden rows, problems and status codes):
  - filters, sync and async;
  - scopes (`IScoped`);
  - authorizers;
  - `IBefore`/`IAround`/`IAfter` steps and the committed steps;
  - validators;
  - ordering with `[HookOrder]`;
  - `WriteContext` and its `Invocation`;
  - caller contexts (`ICallerContext`);
  - hand-built tables (`ApiModelBuilder`), briefly.
- [ ] **Step 2:** `hooks-across-types-and-projects.mdx` covers these topics; take the rules from the README sections "Hooks on base types" and "Hooks in other projects":
  - hooks on base types, interfaces and `object`;
  - the `WriteContext<TBase>` view;
  - derived types and LMG009;
  - registration order;
  - scoped base filters;
  - hooks in other projects: the assembly attribute, LMG034, LMG035, LMG018, startup event 6, and the direct compile-time reference;
  - a project with a marked context lists nothing for other contexts.
- [ ] **Step 3:** Run `build/check-guides.sh docs/api` after building the site as in task 1. These two pages no longer appear as missing.
- [ ] **Step 4:** Commit: `docs: guides on hooks`.

### Task 3: Shaping the API, query sources, operations

**Files:**
- Create:
  - `docs/api/guides/shaping-the-api.mdx`
  - `docs/api/guides/query-sources.mdx`
  - `docs/api/guides/operations.mdx`

- [ ] **Step 1:** `shaping-the-api.mdx` covers `IConfigureApi`:
  - `Hide`, `NestedOnly` and `Hide<T>(navigation)`;
  - what each surface does (in-process, OData, GraphQL);
  - hierarchy rules;
  - LMG032, LMG033 and LMG037.
- [ ] **Step 2:** `query-sources.mdx` covers:
  - where a source applies and where it does not;
  - "never restrict rows";
  - the refusals: `Include`, `ThenInclude`, `IgnoreQueryFilters`, and another `DbContext` or a wrapping provider;
  - nested paths;
  - LMG036 and LMG038, and sources in other projects;
  - the sample's `SupplierSource` over the `SupplierList` view.
- [ ] **Step 3:** `operations.mdx` covers:
  - the function and action interfaces and their binding (unbound, entity, collection);
  - `FunctionContext` and `ActionContext`;
  - an action as a unit of work, with `ctx.Api` (hooked) and `ctx.Db` (direct);
  - arguments, records and `NoArgs`;
  - validation in constructors (400 / `INVALID_ARGUMENT`; generated vs hand-built tables);
  - authorizers on operations;
  - OData and GraphQL shapes;
  - typed in-process methods;
  - the rules LMG020–LMG031.

  Use the sample's `PriceCount`, `CheapProducts`, `RestockAll`, `Discontinue`, `ArchiveDiscontinued` and `CategorySummary`.
- [ ] **Step 4:** Build, then `build/check-guides.sh docs/api`.
- [ ] **Step 5:** Commit: `docs: guides on shaping the API, query sources and operations`.

### Task 4: OData, GraphQL, the in-process API

**Files:**
- Create:
  - `docs/api/guides/odata.mdx`
  - `docs/api/guides/graphql.mdx`
  - `docs/api/guides/in-process-api.mdx`

- [ ] **Step 1:** `odata.mdx` covers:
  - `ODataOptions`, with its defaults read from `src/LittleMonkeyGene.OData/Http/ODataOptions.cs`;
  - the query options that are supported, and the refused ones with their messages;
  - navigation paths and `MaxPathNavigations`;
  - `$expand`: nested options, limits, and the lateral-join setting;
  - writes: POST, PATCH, PUT, DELETE, ETags and `If-Match`, and no writes through navigations;
  - `$count`;
  - `$metadata` with its Capabilities annotations;
  - the error format.
- [ ] **Step 2:** `graphql.mdx` covers:
  - setup;
  - the schema shape: sets, lookups, connections, `where`/`order`, nested selections;
  - mutations and `concurrencyToken`;
  - operations as fields;
  - the SDL endpoint;
  - limits and error codes;
  - the Nitro licence note.
- [ ] **Step 3:** `in-process-api.mdx` covers:
  - `IApiCaller` and the generated `For` overloads;
  - `Query<T>()`;
  - `Insert`, `Update`, `Replace` and `Delete`;
  - typed operation methods;
  - caller values;
  - a `DbContext` per operation;
  - `Validate{Context}Api`.
- [ ] **Step 4:** Build, then `build/check-guides.sh docs/api`.
- [ ] **Step 5:** Commit: `docs: guides on OData, GraphQL and the in-process API`.

### Task 5: OpenAPI, analyzer rules, trimming, AOT and databases

**Files:**
- Create:
  - `docs/api/guides/openapi.mdx`
  - `docs/api/guides/analyzer-rules.mdx`
  - `docs/api/guides/trimming-aot-and-databases.mdx`

- [ ] **Step 1:** `openapi.mdx` covers:
  - `$openapi` and its versions;
  - `OpenApiEnabled` and `ConfigureOpenApi`;
  - the relative server URL;
  - hook failure (500, event 106, retry);
  - what the document describes, and what it doesn't;
  - what is under-advertised;
  - the sample's hook;
  - the third-party notice.
- [ ] **Step 2:** `analyzer-rules.mdx` is a table with one row per rule, LMG001–LMG038: id, severity, title, and a one-line fix. Read the ids, severities and titles from `src/LittleMonkeyGene.Generators/AnalyzerReleases.Shipped.md` and `DiagnosticDescriptors.cs`. All 38 must be present.
- [ ] **Step 3:** `trimming-aot-and-databases.mdx` covers:
  - trim and AOT support: the compiled model, precompiled queries, and the accepted Edm warnings;
  - the tested providers (SQLite, SQL Server 2022, PostgreSQL 18.7);
  - lateral-join providers;
  - SQLite in-memory limits.
- [ ] **Step 4:** Build, then `build/check-guides.sh docs/api`. Expected: only `moving-from-restier` is missing.
- [ ] **Step 5:** Commit: `docs: guides on OpenAPI, analyzer rules, trimming, AOT and databases`.

### Task 6: Moving from RESTier, and the README becomes an overview

**Files:**
- Create:
  - `docs/api/guides/moving-from-restier.mdx`
- Modify:
  - `README.md`
  - `CHANGELOG.md`

- [ ] **Step 0:** Write `moving-from-restier.mdx`:
  - a mapping table from RESTier concepts to this library's: the API class, the `OnFilter{Set}`/`Can{Insert|Update|Delete}{Type}`/`On{Inserting|Updating|Deleting}{Type}` conventions, `[Operation]` functions and actions, query and submit interceptors or filters, and `MapRestier` routing;
  - what has no counterpart, either deliberately or not yet;
  - three steps to a running API, linking into the other guides.

  Check every RESTier claim against RESTier's public source and docs (github.com/OData/RESTier); keep it high-level wherever you can't verify a detail. Every claim about this library follows the Global Constraints. Then run `build/check-guides.sh docs/api`; expected: exit 0.

- [ ] **Step 1:** Replace the README's usage sections with a short overview and links to the matching guides at `https://nocore.mintlify.site/guides/<page>`:
  - Writes
  - Hooks on base types
  - Hooks in other projects
  - Starting queries
  - Operations
  - Shaping the API
  - OData navigation paths
  - OData `$expand`
  - OpenAPI

  Keep these sections: Install; Build and test; Running the tests against SQL Server and PostgreSQL; Coverage; Known issues; Releases; License.

  Before cutting anything, check that every fact in the removed sections now appears in a guide. List any gap in the report and fill it in that guide.
- [ ] **Step 2:** In the CHANGELOG under 0.1.0, add: "Usage guides on the documentation site."
- [ ] **Step 3:** Run `dotnet build` (0 warnings; README changes affect package READMEs) and `build/check-package.sh` on a local pack (`-p:MinVerVersionOverride=0.1.0`), because the README is packed.
- [ ] **Step 4:** Commit: `docs: the README points to the guides`.
