# Multiple Contexts, Plan 3: Guides, README and Changelog Implementation Plan (issue #83)

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The documentation says what plans 1 and 2 built, and nothing says it still refuses a second context:
- Getting started shows two contexts in one application, and the tiered form, `[ApiContext<TContext>]` on an API class, next to `[ApiContext]` on the context. Both are first-class forms.
- The hooks, caller-context, operations, query-source, shaping, in-process, OData, GraphQL, OpenAPI, RESTier and analyzer-rules guides cover one endpoint per context, `IForContext<TContext>`, `ODataOptions.Namespace`, the per-context rules, the extended LMG025 and LMG037, LMG041 and LMG042, and the startup log texts that now name their context.
- The README, `docs/in-process-api-findings.md` and `CHANGELOG.md` (`## Unreleased`) are brought up to date, with breaking changes marked.

**Architecture:** Documentation only: no `src` or test file changes. Every new section goes into an existing guide, so the navigation (`docs/api/docs.template.json`) does not change and `build/check-guides.sh` keeps passing. Code in the guides is copied from the samples and tests plans 1 and 2 added (`samples/LittleMonkeyGene.Samples.Tiered.*`, `tests/LittleMonkeyGene.MultiContext.Tests`), as the existing guides copy from the Shop sample, and names its source file. Message texts are copied from the source that logs or reports them (C `Diagnostics/Log.cs`, O `Edm/ODataLog.cs`, Q `Schema/GraphQLLog.cs`, G `Analyzers/DiagnosticDescriptors.cs`, C `InProcess/OperationRunner.cs`), not from the plans.

**Tech Stack:** Mintlify MDX guides (`docs/api/guides/*.mdx`), DotNetDocs for the API reference (`docs/api/LittleMonkeyGene.Docs.docsproj`), `build/check-guides.sh` (bash, `jq`).

**Spec:** the vault note *Multiple Contexts Design* (`~/Library/Mobile Documents/iCloud~md~obsidian/Documents/little-monkey-gene-vault/Multiple Contexts Design.md`), section "Docs" and build order step 6; plan 1 (`docs/superpowers/plans/2026-12-27-multiple-contexts-1-declaration-and-model.md`) and plan 2 (`…-2-isolation.md`), which must both be merged first. Their "Calls made" lists, plan 1's Task 10 note on the API reference, and plan 2's "Hand-over to plan 3" are part of the spec for this plan: each call that a user can observe is documented. The owner's decision of 2026-12-28 applies: there is no LMG040; LMG025 reports an operation spanning two contexts, as in 0.1.0, and an operation outside the contexts `IForContext` limits it to. Line numbers were read at main 95299eb and will have moved little, since plans 1 and 2 do not edit guides; re-read each place before editing.

Places the plan edits, checked at 95299eb:
- `docs/api/guides/getting-started.mdx`: "Mark the context" step (`:27-70`), "## Add GraphQL" (`:130-157`), "## Send a first request" (`:159`), "## Where to go next" (`:216`).
- `docs/api/guides/hooks-across-types-and-projects.mdx`: "## Hooks in other projects" (`:112`), the text that names `[ApiContext]` at `:118`, `:142` and `:191`, "### Shared libraries and startup event 6" (`:161-171`), "### Only a project without a context lists its hooks" (`:189-195`), "## Where to go next" (`:197`).
- `docs/api/guides/hooks.mdx`: "## Caller contexts" (`:379`), "### Passing the value" (`:415`), "### Required and optional" (`:454-462`: a missing required value "throws `InvalidOperationException`", and "A value that no class takes is refused with `InvalidOperationException`").
- `docs/api/guides/operations.mdx`: "## Authorization" (`:309-329`; `:329` quotes event 3's text), "## Analyzer rules" (`:392-411`; LMG020 at `:398`, LMG021 at `:399`, LMG025 at `:403`, LMG030 at `:408`).
- `docs/api/guides/query-sources.mdx`: "## One source per entity, on the entity itself" (`:91-97`, LMG036 and LMG038), "### Sources in other projects" (`:101-105`, event 6).
- `docs/api/guides/shaping-the-api.mdx`: the example at `:15` (`[ApiContext]` with `IConfigureApi`), "### The warning for required properties" (`:120-128`; `:128` quotes event 7's text), the analyzer list (`:179-183`; LMG037 at `:183`).
- `docs/api/guides/in-process-api.mdx`: "## Register it" (`:10-22`), "### Check the model at startup" (`:24-30`).
- `docs/api/guides/odata.mdx`: "## Map the endpoint" (`:10-37`), "### Options" table (`:39-58`), event 105 quoted at `:308-313`, "## `$metadata`" (`:485`).
- `docs/api/guides/graphql.mdx`: "## Set it up" (`:14-44`), event 200 quoted at `:84`, event 205 quoted at `:372-375`.
- `docs/api/guides/openapi.mdx`: the schema names (find with `grep -n "schema" docs/api/guides/openapi.mdx`).
- `docs/api/guides/moving-from-restier.mdx`: the concept table row at `:16` ("No API class. Put `[ApiContext]` on the `DbContext` itself."), and steps at `:56` and `:59`.
- `docs/api/guides/analyzer-rules.mdx`: front matter `:3` ("LMG001 to LMG039"), intro `:8` ("every rule of 0.1.0"), the table (`:11-52`; LMG011 `:24`, LMG018 `:31`, LMG019 `:32`, LMG025 `:38`, LMG030 `:43`, LMG034 `:47`, LMG037 `:50`), "## Notes on some rules" (`:54-61`).
- `README.md`: "## Guides" (`:24-41`), the getting-started line `:28` and the hooks line `:30`.
- `docs/in-process-api-findings.md:63`: the open item "`ApiModel` is registered unkeyed …", in the style of the struck-through, "Fixed for 0.2.0 (#80)" items at `:67-69`.
- `CHANGELOG.md`: `## Unreleased` (`:5-9`), whose entries begin with the area (`Generators:`, `Core and generators:`, `OData:`) and end with the issue in parentheses. No entry in the file is marked as breaking (`grep -n -i "breaking" CHANGELOG.md` finds nothing), so this plan sets the format.
- `build/check-guides.sh:56-63` strips anchors from links before it checks them, so it does not catch a link to a heading that does not exist.

## Conflicts with the design

None found. The design's docs list is followed; additions come from the plans' calls and review: the OpenAPI guide (`ODataOptions.Namespace` changes OpenAPI schema names), the RESTier and shaping guides (the API class is where a RESTier API class's role now lives, and LMG037's new case), and the operations, query-sources and hooks guides (the per-context rules, the log texts and the caller-value throws).

## Global Constraints

- Branch `docs/multiple-contexts` from `main` after plan 2's pull request merges. One pull request for this plan.
- **`[ApiContext]` on the context is not deprecated.** No guide, comment or changelog entry calls it legacy, old, obsolete or second-best, or recommends one form over the other except by situation: the attribute on the context when the context's project may reference the library, the API class when it may not (a tiered design). Every place that shows one form says the other exists. Task 8 checks this with a search.
- `docs/api/api-reference/` is generated by DotNetDocs in the delivery pipeline; do not edit it by hand. Link to the reference as the guides do (`/api-reference/LittleMonkeyGene/ODataOptions`). Because DotNetDocs keeps one page per type name (plan 1, Facts and Task 10), `/api-reference/LittleMonkeyGene/ApiContextAttribute` shows only one of the two attributes: guides explain both forms themselves and do not send the reader to the reference for the generic one.
- The guides' style: short paragraphs, second person, the exact message text of a rule or log event in a code block, code copied from a named file in the repository (`From samples/…/InventoryApi.cs:`), and a "Where to go next" list at the end.
- `build/check-guides.sh` passes after every task, and every new `#anchor` link resolves (Task 8, Step 3).
- CHANGELOG entries go under `## Unreleased`, one entry per area and change, each ending with `(#83)`. A breaking change starts with `**Breaking.**` before its area (`- **Breaking.** Core: …`), so that `grep -n "Breaking" CHANGELOG.md` lists them; the format is new and this plan introduces it.
- Commit messages: `docs: …`, ending with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. Never stage `.DS_Store`.
- No test or CI change: the test total does not move.

## Review Focus

1. **Both declaration forms read as equals,** and the reader learns when to pick which in one sentence.
2. **Every observable call of plans 1 and 2 is documented:** the API class's namespace and accessibility, `static` allowed, a class and not a record, one context per API class, C# 11 for the generic form, non-public `DbSet` properties not seen across assemblies unless `InternalsVisibleTo` is granted, `IConfigureApi` left on the context under an API class is an error (LMG037), the EDM namespace never following the API class, the namespace rules and reserved names, the startup log texts naming the context (events 3, 7, 100, 105, 200, 205), event 8, the caller-value throws per context, LMG025 for a limited operation, LMG041 only in a project that declares a context, the reworded LMG037, LMG018, LMG030 and LMG034.
3. **The analyzer table matches the release files:** every id in `AnalyzerReleases.Shipped.md` and `AnalyzerReleases.Unshipped.md` has a row with its exact title and severity, no row exists without a descriptor, and there is no LMG040 anywhere.
4. **No guide still says one context per application, or quotes a log text that changed,** and the in-process findings item is closed with a pointer to #83.

---

### Task 1: Getting started: the tiered form and two contexts

**Files:**
- Modify: `docs/api/guides/getting-started.mdx`.

- [x] **Step 1: The "Mark the context" step** (`:27-70`). After the `ShopContext` example, add one paragraph and a `<Tip>`:
  - "Each `DbSet` property becomes an entity set … " stays. Add: "`[ApiContext]` on the context is one of two ways to declare it. When the context lives in a data model project that should not reference LittleMonkeyGene, declare it on a class of your API project instead; see [A data model in its own project](#a-data-model-in-its-own-project)."
- [x] **Step 2: New section "## A data model in its own project"**, after "## Add GraphQL" and before "## Send a first request". Content:
  - Why: in a tiered design the context and its entities sit in a data model assembly that references EF Core only.
  - The two projects, copied from `samples/LittleMonkeyGene.Samples.Tiered.Data/Inventory.cs` (the context, abridged to two sets) and `samples/LittleMonkeyGene.Samples.Tiered.Api/InventoryApi.cs` (the API class with `[ApiContext<InventoryContext>]` and `IConfigureApi<InventoryContext>`), each with its file name as the code block title.
  - The rules, as a list:
    - The API class only declares: the library never creates it. Without `IConfigureApi<TContext>` it may be a `static class`. It is a class, not a record (LMG042). It implements `IConfigureApi` for the context its attribute names, or LMG037 reports it.
    - `ConfigureApi` moves with the attribute. A context that still implements `IConfigureApi<itself>` while an API class declares it is an error (LMG037), because its `ConfigureApi` would no longer be called and everything it hides would be exposed. Quote the message from G `Analyzers/DiagnosticDescriptors.cs` (`ConfigureApiFault`).
    - The generated classes keep the names they have with `[ApiContext]` on the context (`InventoryContextApi`, `AddInventoryContextApi()`, `ValidateInventoryContextApi()`, `InventoryContextOData`, `InventoryContextGraphQL`) and are written in the API class's namespace. Moving the attribute from the context to an API class renames nothing; only the `using` for the generated namespace may change. They are public when the context and the API class are public, and internal otherwise. A type of yours that already has one of those names in that namespace is LMG042.
    - The context and the entity types of its `DbSet` properties must be public, because the generated code is in another assembly (LMG042). A `DbSet` property that is not public is not seen from the API project, so it is not exposed, unless the data project grants `InternalsVisibleTo` to the API project; then an `internal` one is exposed, as it is with `[ApiContext]` on the context.
    - One declaration per context: `[ApiContext]` on the context, or one API class. An API class declares one context. A context that carries `[ApiContext]` in its own project cannot also be declared by an API class. All of these are LMG042 when broken.
    - The generic attribute needs C# 11 or later, the default for .NET 11 projects.
    - Hooks, caller context classes and operations go in the API project (or a hook library); the API project is "the project with the context" for [hooks in other projects](/guides/hooks-across-types-and-projects#hooks-in-other-projects).
    - The OData EDM namespace stays the context's CLR namespace unless you set [`ODataOptions.Namespace`](/guides/odata#the-edm-namespace).
  - In-process callers do not change: `IApi<InventoryContext>.For(user)` returns `ApiCaller<InventoryContext>`.
  - One sentence on the reference: the API reference has one page for both attributes (`/api-reference/LittleMonkeyGene/ApiContextAttribute`), which describes both forms.
- [x] **Step 3: New section "## Two contexts in one application"**, after the previous one. Content, with code copied from `tests/LittleMonkeyGene.MultiContext.Tests/TwoContextHost.cs`:
  - Each context declared with `[ApiContext]` (or an API class) gets its own `Add{Context}OData()`/`Add{Context}GraphQL()`, its own endpoint (`MapOData<StoreContext>("store/odata")`, `MapOData<PurchasingContext>("purchasing/odata", …)`), its own GraphQL schema at its own path, and its own `IApi<TContext>`. Several contexts on one endpoint or schema are not supported, and an operation or a transaction never spans two contexts.
  - Each endpoint has its own values callback, typed on its context; pass each context only the values its caller context classes take (link to [Caller contexts](/guides/hooks#caller-contexts)).
  - Hooks, caller context classes and operations apply to every context they can apply to; [`IForContext<TContext>`](/guides/hooks-across-types-and-projects#limiting-a-class-to-some-contexts) limits one. A required caller context class without it is required by every context.
  - Startup warnings name their context, so the two contexts' logs can be told apart.
  - Two contexts in one CLR namespace publish the same EDM namespace; give each endpoint its own with `ODataOptions.Namespace`.
- [x] **Step 4: "Where to go next"** gains the hooks-across-projects link for `IForContext` if it is not there.
- [x] **Step 5: Check and commit.** `build/check-guides.sh`. Expect no output and exit 0. Commit `docs: getting started shows a data model in its own project and two contexts (#83)`.

### Task 2: Hooks across types and projects: `IForContext<TContext>` and the declaration forms

**Files:**
- Modify: `docs/api/guides/hooks-across-types-and-projects.mdx`.

- [ ] **Step 1: Wording of "a marked context".** At `:118`, `:142` and `:191`, "a context marked `[ApiContext]`" and "a class marked `[ApiContext]`" become "a context declaration (`[ApiContext]` on a context, or `[ApiContext<TContext>]` on an API class)", or a short form of it after the first, so that an API project is a context project.
- [ ] **Step 2: New section "## Limiting a class to some contexts"**, before "## Where to go next". Content, with code from `tests/LittleMonkeyGene.MultiContext.Tests/Model/*.cs` (`BuyerContext`, `PurchasingSupplierAudit`, `SupplierCodeCheck`, `StoreTotal`, `SupplierAverageAuthorizer`):
  - Without the marker, a caller context class applies to every context of the project, a hook to every context that exposes its entity type (or a type derived from its base type or interface), and an operation to the context whose entity types it names, or to every context when it names none.
  - `IForContext<TContext>` limits a caller context class, a hook (an operation's authorizer included) or an operation to the contexts it names; a class may implement it for several, and a base class or an interface that implements it limits what derives from it. With one context it changes nothing.
  - A hook class used by two contexts is registered once and gets one instance per operation scope; its hook context carries the current operation's `DbContext`, so it never sees the other context's database.
  - Query sources: one per (context, entity type); two sources for a shared type are allowed when each names a different context (LMG036). A limited source on a type its contexts do not expose is LMG038.
  - A limited hook that matches nothing in the contexts it names is LMG001 (LMG009 for a step on a derived type of one of their entities).
  - Operations: one that names entity types of two contexts is LMG025, as it always was; `IForContext` does not make it valid. An operation limited to a context whose entity types it does not name is LMG025 too, with a reason that names the context; quote both reasons from G `Analyzers/OperationAnalyzer.cs` (`AnalyzeBinding`), for example `'ProductAnimals' returns 'Animal', which is not an entity of ShopContext, the context it is limited to, so it is not registered`.
  - The marker may only name a context the project declares (**LMG041**), reported at the class that names it. A hook library declares none and may name any; a referencing project that does not declare the named context does not use the class.
- [ ] **Step 3: "### Shared libraries and startup event 6"** (`:161-171`). Add: a listed hook limited by `IForContext` to other contexts counts as matching no entity of this context and is logged with event 6; a listed caller context class limited to other contexts is logged once, at Information level, with event id 8; a listed class that is both is logged with both:
  ```text
  Caller context class {Class} from {Assembly} is for other contexts than {Context}; it is not used.
  ```
- [ ] **Step 4: "### Only a project without a context lists its hooks"** (`:189-195`): "A project with a context declaration, in either form, lists nothing." The heading keeps its text, so its anchor does not change.
- [ ] **Step 5: Check and commit.** `build/check-guides.sh`. Commit `docs: IForContext<TContext> and hooks across contexts (#83)`.

### Task 3: Hooks (caller contexts), operations and query sources

**Files:**
- Modify: `docs/api/guides/hooks.mdx`, `docs/api/guides/operations.mdx`, `docs/api/guides/query-sources.mdx`.

- [ ] **Step 1: Hooks, "## Caller contexts"** (`:379-462`):
  - In "### Passing the value" (`:415`): each endpoint takes its own values callback, typed `Action<HttpContext, CallerValues<TContext>>`, and the generated `Add` and `For` overloads exist only for the value types of the caller context classes of that context. A callback written once and used for two contexts must pass each context only its own values.
  - In "### Required and optional" (`:454-462`): a class is required per context: a class limited with `IForContext` to another context is not required here. Quote the two exceptions from C `InProcess/OperationRunner.cs` in a code block: `Required caller context classes were not applied: {Class} (pass {Value}).` for a missing required value, and `No caller context class is registered for {Type}, so the value passed with With would be ignored.` for a value no class of this context takes, "including a value whose class is limited to another context". Over OData and GraphQL the same faults answer `500` and `INTERNAL`.
- [ ] **Step 2: Operations, "## Authorization"** (`:309-329`): event 3's text at `:329` becomes the new one from C `Diagnostics/Log.cs` (`Operation {Operation}{Binding} of {Context} has no IAuthorize<{Operation}>; …`). Add: an authorizer limited with `IForContext` authorizes the operation only in the contexts it names, so the operation may log event 3 for the others.
- [ ] **Step 3: Operations, which context gets an operation.** A short paragraph before "## Over OData" (or in "## Bound functions" if it reads better there): an operation goes to the context whose entity types it names, to every context when it names none, and to none when its bound and result entity types belong to different contexts (LMG025); `IForContext` limits it (link to [Limiting a class to some contexts](/guides/hooks-across-types-and-projects#limiting-a-class-to-some-contexts)).
- [ ] **Step 4: Operations, "## Analyzer rules"** (`:392-411`):
  - LMG020: "Two operations with the same name and binding in one context. …".
  - LMG021: "… with an entity set of a context that gets the operation for an unbound operation, …".
  - LMG025: "A bound type that is not an entity of the marked context, a bound type and result entity of different contexts, or, for an operation limited with `IForContext`, a bound or result entity type outside the contexts it names."
  - LMG030: "An operation class in a project that declares no context. …".
  - A new row: `| LMG041 | Error | An `IForContext<TContext>` that names a context this project does not declare. |`.
- [ ] **Step 5: Query sources, "## One source per entity, on the entity itself"** (`:91-97`): LMG036 counts sources per context: two sources for one entity type are allowed when each is limited to a different context with `IForContext`; LMG038 also reports a limited source on a type the contexts it names do not expose.
- [ ] **Step 6: Query sources, "### Sources in other projects"** (`:101-105`): a listed source limited to another context is not registered here either, and is logged with event 6, as one that matches no entity is.
- [ ] **Step 7: Check and commit.** `build/check-guides.sh`. Commit `docs: caller contexts, operations and query sources per context (#83)`.

### Task 4: In-process API, OData, GraphQL and OpenAPI guides

**Files:**
- Modify: `docs/api/guides/in-process-api.mdx`, `docs/api/guides/odata.mdx`, `docs/api/guides/graphql.mdx`, `docs/api/guides/openapi.mdx`.

- [ ] **Step 1: In-process API, "## Register it"** (`:10-22`): one paragraph: each context has its own `IApi<TContext>`, registered by its own `Add{Context}Api()`; a host with two contexts injects both. A request to one endpoint that calls the other context's `IApi` in process is fine: each in-process operation opens its own scope.
- [ ] **Step 2: In-process API, "### Check the model at startup"** (`:24-30`): each context is checked on its own and logs its own warnings; events 3 and 7 name the context; add event 8 (link to the hooks-across-projects section). Quote events 3 and 7 with their new texts from C `Diagnostics/Log.cs`.
- [ ] **Step 3: OData, "## Map the endpoint"** (`:10-37`): one bullet: one endpoint per context; map each context at its own prefix; a context may be mapped at several prefixes with different options.
- [ ] **Step 4: OData, "### Options"** (`:39-58`): a row `| \`Namespace\` | the context's CLR namespace | The EDM namespace of \`$metadata\`; see [The EDM namespace](#the-edm-namespace). |`. Add to the "checked when `MapOData` runs" bullet: "a `Namespace` that is not identifiers separated by dots, or that OData reserves, throws".
- [ ] **Step 5: OData, event 105** (`:308-313`): the quoted log line becomes the new text from O `Edm/ODataLog.cs` (`OData of ShopContext: expanded collections limited in the database: False (…)`). If the guide quotes event 100 anywhere (`grep -n "OData model" docs/api/guides/*.mdx`), update it the same way.
- [ ] **Step 6: OData, new "### The EDM namespace"** under "## `$metadata`" (`:485`): what it qualifies (`@odata.type`, type casts, qualified operation calls, OpenAPI schema names, client proxies); the default, unchanged from 0.1.0; that it never follows an API class's namespace; when to set it (two contexts in one CLR namespace; an internal namespace you do not want in the contract), with `app.MapOData<ShopContext>("odata", configure: o => o.Namespace = "Contoso.Shop")`; the rules, with the two exact messages from O `Http/ODataOptions.cs` (not valid; reserved) and the reserved names `Edm`, `odata`, `System`, `Transient` and `Org.OData.*`, compared without regard to case; changing it changes the contract for existing clients.
- [ ] **Step 7: GraphQL, "## Set it up"** (`:14-44`): one bullet: one schema per context, each at its own path with `MapGraphQLApi<TContext>`; type names are unqualified, so two contexts' schemas may both have a `Supplier` type without a clash.
- [ ] **Step 8: GraphQL, events 200 and 205** (`:84`, `:372-375`): the quoted texts become the new ones from Q `Schema/GraphQLLog.cs` (`GraphQL schema of {Context}: …`).
- [ ] **Step 9: OpenAPI:** one sentence where schema names are described: they are qualified by the endpoint's EDM namespace, so `ODataOptions.Namespace` changes them.
- [ ] **Step 10: Check and commit.** `build/check-guides.sh`. Commit `docs: one endpoint per context, the EDM namespace option, and log texts that name the context (#83)`.

### Task 5: Analyzer rules

**Files:**
- Modify: `docs/api/guides/analyzer-rules.mdx`.

- [ ] **Step 1: Front matter and intro.** `:3`: "… LMG001 to LMG039, LMG041 and LMG042, …". `:8`: "The table lists every rule, with the id, severity and title the analyzers report, and the usual fix. Rules added after 0.1.0 say so in their row."
- [ ] **Step 2: Rows changed for both forms and for several contexts** (each keeps its id, severity and title, which are the release's):
  - LMG001: add "A hook limited with `IForContext` gets it when its type matches nothing in the contexts it names."
  - LMG008: "on a marked context or an API class".
  - LMG009: add "For a hook limited with `IForContext`, only the entities of the contexts it names count."
  - LMG011 and LMG019: "Put `[ApiContext]` on a non-generic class, or `[ApiContext<TContext>]` on a non-generic API class …"; "the context or the API class, and every type it is nested in, …".
  - LMG017: "against the required caller context classes of the chain's context".
  - LMG018 and LMG034: "The class is in a project that declares no context …".
  - LMG020: "within one context: two operations that no context gets both of do not collide".
  - LMG021: "with a set of a context that gets the operation".
  - LMG025: "Bind the operation to an entity set of a context this project declares, and keep its bound type and result entity in the same context. An operation limited with `IForContext` must name only entity types of the contexts it names; the marker does not make an operation that spans two contexts valid."
  - LMG030: "Move the operation to the project that declares the context; it is not registered elsewhere."
  - LMG036: "one query source per context and entity type; two for a shared type are allowed when each names its context with `IForContext`".
  - LMG037: "Implement `IConfigureApi<TContext>` for the declared context, on the context or on the API class that declares it, and not on both: when an API class declares the context, a context that still implements it is reported too, because its `ConfigureApi` would no longer be called."
  - LMG038: add "A limited source must name an entity of the contexts it is limited to."
- [ ] **Step 3: New rows**, with the exact titles of G `AnalyzerReleases.Unshipped.md`:
  - `| LMG041 | Error | IForContext names a context this project does not declare | Declare the context in this project, or remove the marker. A hook library may name any context. Added in 0.2.0. See [Limiting a class to some contexts](/guides/hooks-across-types-and-projects#limiting-a-class-to-some-contexts). |`
  - `| LMG042 | Error | Context declared twice, or not public to an API class | Declare each context once, with \`[ApiContext]\` on it or \`[ApiContext<TContext>]\` on one API class, which is a class, not a record or a context; in the API-class form, make the context and its entity types public; rename a type whose name a generated class would take. Added in 0.2.0. See [A data model in its own project](/guides/getting-started#a-data-model-in-its-own-project). |`
- [ ] **Step 4: Notes.** Add LMG041 and LMG042 to the first note's list of whole-project rules (`:56`). Add a note: "**LMG017, LMG020, LMG021 and LMG036** are checked per context: a project with two contexts gets them only for classes that meet in one context." Add a note: "A *marked context* in a rule's message means a context declared in either form, with `[ApiContext]` on it or `[ApiContext<TContext>]` on an API class." Add to the guide list at `:67` the new homes of LMG041 and LMG042.
- [ ] **Step 5: Cross-check the table** against both release files: `grep -h "^LMG" src/LittleMonkeyGene.Generators/AnalyzerReleases.Shipped.md src/LittleMonkeyGene.Generators/AnalyzerReleases.Unshipped.md | cut -d'|' -f1,3,4` and `grep -o "^| LMG[0-9]* | [A-Za-z]* | [^|]*" docs/api/guides/analyzer-rules.mdx`: the same ids, severities and titles, in order. `grep -rn "LMG040" docs/api/guides README.md CHANGELOG.md src --include=*.cs --include=*.md --include=*.mdx` finds nothing.
- [ ] **Step 6: Check and commit.** `build/check-guides.sh`. Commit `docs: LMG041, LMG042 and the per-context rules (#83)`.

### Task 6: Shaping the API, moving from RESTier, README and the in-process findings

**Files:**
- Modify: `docs/api/guides/shaping-the-api.mdx`, `docs/api/guides/moving-from-restier.mdx`, `README.md`, `docs/in-process-api-findings.md`.

- [ ] **Step 1: Shaping the API** (`:15`): after the example, one sentence: in the API-class form, the API class implements `IConfigureApi<TContext>` instead of the context, with a link to [A data model in its own project](/guides/getting-started#a-data-model-in-its-own-project).
- [ ] **Step 2: Shaping the API, event 7** (`:122-128`): the quoted message becomes the new text from C `Diagnostics/Log.cs` (`Hidden property {Entity}.{Property} of {Context} is required …`).
- [ ] **Step 3: Shaping the API, LMG037** (`:183`): "a declared context implements `IConfigureApi` for another type, …; an API class implements it for another context than its attribute names; or a context still implements `IConfigureApi<itself>` while an API class declares it, whose `ConfigureApi` would no longer be called. Implement it once, on the context or on its API class."
- [ ] **Step 4: Moving from RESTier.**
  - Row `:16`: "No API class is needed: put `[ApiContext]` on the `DbContext`. If the context is in a data model project that must not reference the library, keep an API class that declares it with `[ApiContext<TContext>]`, see [A data model in its own project](/guides/getting-started#a-data-model-in-its-own-project)."
  - Step `:56`: name both forms.
  - Step `:59`: "LMG008 reports such methods on the `[ApiContext]` class or the API class"; "Then delete the API class, or keep it as the declaration in a tiered design."
- [ ] **Step 5: README.** `:28`: "install, declare a context (on the context or on an API class), serve it over OData and GraphQL, and send a first request". `:30`: "… hook libraries that several contexts reference, and `IForContext` for a class meant for some contexts only."
- [ ] **Step 6: In-process findings** (`:63`): strike the item through and append "Fixed for 0.2.0 (#83): each context's model is a `ContextModel<TContext>`, and any number of contexts is supported.", in the style of `:67-69`.
- [ ] **Step 7: Check and commit.** `build/check-guides.sh`. Commit `docs: the API class in shaping and RESTier guides; README; close the one-model-per-context finding (#83)`.

### Task 7: Changelog

**Files:**
- Modify: `CHANGELOG.md` (`## Unreleased`).

- [ ] **Step 1: Entries,** appended after the existing Unreleased entries, each ending `(#83)`:
  - Core and generators: more than one context in one application. Each context declared in the application gets its own model, endpoints and `IApi<TContext>`; the startup refusal of a second context is gone. One endpoint or schema serves one context.
  - Core and generators: a context can be declared on an API class with `[ApiContext<TContext>]`, so that a data model assembly need not reference LittleMonkeyGene; the API class may implement `IConfigureApi<TContext>` and may be `static`; generated names are unchanged and go to the API class's namespace; the context and its entity types must be public, and non-public `DbSet` properties are not seen across assemblies unless the data assembly grants `InternalsVisibleTo` to the API assembly. `[ApiContext]` on the context stays fully supported.
  - Core and generators: `IForContext<TContext>` limits a caller context class, a hook (an operation's authorizer included) or an operation to the contexts it names.
  - Generators: LMG041 (`IForContext` naming an undeclared context) and LMG042 (a context declared twice, an API class that is a record or a context, a context an API class declares that is generic or that generated code cannot name, a context or entity type not public to its API class, or a generated name already taken by another generated class or by a type of the project) are errors. LMG025 also reports an operation limited with `IForContext` that names an entity type outside the contexts it names; an operation naming entity types of two contexts stays LMG025, as before. LMG037 also reports an API class that implements `IConfigureApi` for another context and a context that still implements `IConfigureApi<itself>` while an API class declares it. LMG017, LMG020, LMG021 and LMG036 are checked per context; LMG001, LMG009 and LMG038 also cover a limited hook; LMG008, LMG011 and LMG019 also apply to an API class.
  - Generators: the messages of LMG037 (now "'X' declares the API of 'Y' but implements IConfigureApi<Z>; …"), LMG018, LMG030 and LMG034 ("a project that declares no context") are reworded for both declaration forms; their ids, titles and severities are unchanged.
  - Core: a listed caller context class limited to other contexts is logged with the new event 8.
  - **Breaking.** Core, OData and GraphQL: startup log messages name their context: events 3 and 7 ("… of {Context} …"), OData events 100 ("OData model of {Context}: …") and 105 ("OData of {Context}: …"), GraphQL events 200 and 205 ("GraphQL schema of {Context}: …"). Event ids, levels and categories are unchanged; a log filter that matches the old text must be updated.
  - **Breaking.** Core: an `ApiModel` the application registers itself is no longer used; the generated `Add{Context}Api()` registers each context's model. Hand-built models were never a supported API.
  - **Breaking.** GraphQL: the Hot Chocolate schema name now includes the context's namespace, with `__` for each dot (`ShopContext` is now `LittleMonkeyGene__Samples__Shop__ShopContext`), so that same-named contexts in two namespaces get a schema each. A host that extended the schema by name (`services.AddGraphQL("ShopContext")`) or resolved its request executor by name must use the new name; the builder `AddGraphQLApi<TContext>()` returns is the same schema's.
  - OData: `ODataOptions.Namespace` sets the EDM namespace of an endpoint; unset, it is the context's CLR namespace as before. A namespace that is not identifiers separated by dots, or that OData reserves, is refused when `MapOData` runs.
  - GraphQL: two contexts with the same class name in different namespaces get their own schema; they used to be merged into the first.
  - Docs: the API reference has one page per type name, so `ApiContextAttribute` and `ApiContextAttribute<TContext>` share a page that describes both forms. Only if plan 1's Task 10 found no DotNetDocs setting; leave the entry out if it found one.
- [ ] **Step 2: Commit** `docs: changelog for multiple contexts (#83)`.

### Task 8: Checks and the pull request

- [ ] **Step 1: No deprecation.** `grep -rn -i -E "legacy|obsolete|deprecat|old form|prefer" docs/api/guides README.md CHANGELOG.md | grep -i "apicontext"`. Expect no line. Read each place that shows `[ApiContext]` (`grep -rn "\[ApiContext" docs/api/guides README.md`) and confirm the other form is mentioned or linked in the same guide.
- [ ] **Step 2: No stale claim.** Each command's hits are either correct or fixed:
  - `grep -rn -i -E "one context|single context|second context|one application serves" docs/api/guides docs/*.md README.md` (correct only for one endpoint or schema per context).
  - `grep -rn -E "LMG040" docs/api/guides docs/*.md README.md CHANGELOG.md`: no hit (the plans under `docs/superpowers/` mention it and are left out).
  - The old log texts: `grep -rn -E "Operation \{Operation\}\{Binding\} has no|Hidden property \{Entity\}\.\{Property\} is required|OData model: |OData: expanded|GraphQL schema: (nested|Property|Navigation|Operation|Entity)" docs/api/guides docs/*.md README.md`: no hit.
  - `grep -rn -E "project without a marked context|marked \[ApiContext\] but implements" docs/api/guides README.md`: no hit.
- [ ] **Step 3: Anchors.** `build/check-guides.sh` ignores anchors (`:56-63`), so check the new ones by hand. For every link with a `#` that this plan added or that points at a heading it added, the target guide has a heading whose Mintlify slug (lower case, spaces to `-`, backticks and other punctuation dropped) equals the anchor. A helper for links to other guides:
  ```bash
  grep -ohE "\(/guides/[a-z0-9-]+#[a-z0-9-]+" docs/api/guides/*.mdx README.md | tr -d '(' | sort -u |
    while IFS='#' read -r page anchor; do
      grep -E "^#{2,4} " "docs/api${page}.mdx" | sed -E 's/^#+ //; s/[`]//g' | tr 'A-Z' 'a-z' |
        sed -E 's/[^a-z0-9 -]//g; s/ +/-/g' | grep -qx -- "$anchor" || echo "missing: ${page}#${anchor}"
    done
  ```
  Expect no output. Check same-page anchors (`(#the-edm-namespace)`, `(#a-data-model-in-its-own-project)`) by reading the headings of their guide.
- [ ] **Step 4: Guides and reference.** `build/check-guides.sh`. Then build the docs project, `dotnet build docs/api/LittleMonkeyGene.Docs.docsproj -c Release` after building the three libraries in Release, if the local toolchain allows (it generates `docs/api/api-reference`, which must not be committed), and run `build/check-guides.sh` again so that the `/api-reference/` links (`ODataOptions`, `IForContext`, `ApiContextAttribute`) are checked. Read `api-reference/LittleMonkeyGene/ApiContextAttribute.mdx`: it must describe both forms (plan 1, Task 1); if it does not, report it rather than editing the generated page.
- [ ] **Step 5: Pull request** from `docs/multiple-contexts` to `main`, titled `Multiple contexts 3: guides, README and changelog (#83)`, closing #83. The body lists the guides changed and the calls below, and ends with `🤖 Generated with [Claude Code](https://claude.com/claude-code)`.

---

## Calls made in this plan

1. **No new guide page.** Each topic has a home in an existing guide, so the navigation and `check-guides.sh` stay as they are.
2. **The tiered form is a getting-started section, "A data model in its own project",** next to "Two contexts in one application", because it is the first decision a tiered team makes.
3. **The choice between the forms is stated by situation only:** on the context when its project may reference the library, on an API class when it may not.
4. **The OpenAPI, shaping, RESTier, operations, query-sources and hooks guides are updated too,** beyond the design's list: the namespace option changes OpenAPI schema names, the API class is where a RESTier API class's role now lives, and those guides quote rules and log texts that changed.
5. **Rules added after 0.1.0 say so in their row,** since the intro no longer claims the table is 0.1.0's. The front matter names the ids that exist; there is no LMG040, and no row or entry says there ever was one.
6. **Breaking changes are marked with a `**Breaking.**` lead-in,** a format the changelog did not have. Two entries carry it: the startup log texts (a filter on the old text stops matching) and the host-registered `ApiModel` that is no longer read. The reworded analyzer messages are listed but not marked: diagnostics are matched by id, and ids, titles and severities are unchanged.
7. **The guides explain both attribute forms themselves,** because the API reference has one page for both.
8. **"Marked context" in rule messages is explained once,** in the analyzer guide's notes, rather than reworded in every message (plan 1's call).
