# OData Request Parser Implementation Plan (issue #40)

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** `ODataRequestHandler` dispatches, serves OpenAPI, builds the caller and maps exceptions. Path parsing and validation move to an `ODataRequestParser` that can be tested without HTTP. The query-option rules are checked in one place. Top-level and nested `$filter` depth are measured the same way. The small repetitions the issue lists are written once.

**Architecture:**
- `ODataRequestParser` turns the method, the full encoded URL and the query into a `ParsedRequest`. The record holds:
  - the parsed path and its exact shape;
  - the operation and its segment;
  - the root set and key, for writes;
  - the navigation count.

  Handlers read these facts instead of finding the operation segment again or matching path patterns again.
- `QueryOptionRules` holds every option rule in one table, ranked in tiers. It runs once per request, in this order:
  1. the path checks
  2. the navigation limit
  3. the method's `405`
  4. the table
  5. the `$filter` depth check
  6. ODataLib's option parsing
  7. the host values callback
- Small helpers:
  - `ODataResponses.NoContent`
  - `ODataSchema.SetOf`
  - one navigation-count check
  - cached exposed properties
  - a shared `CollectionPage` (count → page → cut)
  - shared writer cores in `ResourceWriter`

  The flat and expanded queries stay separate.

**Tech Stack:** .NET 11, ASP.NET Core, Microsoft.OData.Core 9.1 (ODL), xUnit v3 on Microsoft.Testing.Platform, AwesomeAssertions.

**Spec:** GitHub issue #40 (`gh issue view 40 -R NocoreNL/little-monkey-gene`).
- Line numbers are approximate, at main 7326fb1; the code is the authority.
- "H" means `src/LittleMonkeyGene.OData/Http/ODataRequestHandler.cs`, and "OT" means `tests/LittleMonkeyGene.OData.Tests/`.
- The API reference under `docs/api/api-reference` is generated in CI from XML docs and is not tracked, so XML doc changes are the doc changes.
- An independent review checked this plan against the code before execution. Its corrections are folded in.

## Global Constraints

- **Public API unchanged.** The public types are `ODataOptions`, `ODataBadRequestException`, `MapOData<TContext>` and `AddOData<TContext>`. Everything this plan touches is internal.
- **Every status code, OData error code, error message and `Allow` header stays verbatim.** The exceptions are the deliberate changes named in Task 6 and Task 7. Messages are pinned by tests, by the fragment list in `OpenApiTruthTests`, and by `docs/api/guides/odata.mdx`.
- **SQL and response payloads stay byte-identical.** `ExpandTests.Reads_without_expand_are_unchanged` and Task 1's snapshots pin them.
- **Tasks 1–5 change no behaviour at all.** Every Task 1 row keeps its answer through Task 5. Every "winner" stays the winner, including the requests where the host values callback wins today.
- **Trimming and AOT.** No reflection and no `MakeGenericType`. Generic work goes through the existing visitors (`IEntitySetVisitor`).
- **Build rules.** Warnings are errors; StyleCop applies. XML docs on every new member. One type per file.
- **Tests and commits.**
  - Tests use AwesomeAssertions.
  - Commits end with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
  - CI `--minimum-expected-tests` is the total minus 10, and the comment above it names the total. At plan time the total is 3303 and the floor 3293; both change only in Task 7.

## Review Focus

1. **A request with several problems.** Task 1 pins today's winner of each combination. Tasks 2–5 keep every winner. Task 6 changes only the categories it names, and Task 7 only the depth bands.
2. **The host values callback.** Today the navigation limit, `Check`, `RefuseAll` and the operation `405` all run after it, so a throwing callback beats them. Task 6 moves them before it. That is the largest visible change, so it is pinned in Task 1 and named in the CHANGELOG.
3. **The expanded and flat reads.** Their SQL does not change, and nothing moves between the two queries.
4. **`$metadata`, the service document and `$openapi`.** Their query options are ignored, and they never reach the table or the depth check.
5. **Writes.** Insert, update and delete stop matching the path again, and rely on dispatch by an exactly defined `Shape`. For example, `POST Categories(1)/Products` still answers `405` with "The path 'Products' supports GET only.".

---

### Task 1: Pin today's behaviour (tests only)

**Files:** Create OT `Http/RefusalOrderTests.cs` and OT `Http/PayloadSnapshotTests.cs`.

- [ ] **Step 1: Write `RefusalOrderTests`.**
  - Each test asserts the status, the code, the exact message and, where there is one, the `Allow` header that **today's code** answers. Pin ODataLib's text exactly as it comes back.
  - Use `SalesHost`, `ODataTestHost` (`values:` takes a callback) or `ShopFactory` (functions such as `PriceCount`), as the neighbouring tests do.
  - If a row's expected winner below turns out wrong, pin what the code answers and say so in the report.
  - Tasks 6 and 7 refer to these rows by their letters.

  | Row | Request | Today's winner |
  |---|---|---|
  | A | `GET Products(1)?$top=x` | ODL's `$top` parse message (400) |
  | B | `GET Products/$count?$orderby=Nope` | ODL's bind message (400) |
  | C | `PATCH Products(1)?$filter=Id eq` | ODL's parse message (400) |
  | D | `DELETE Products?$top=x` | ODL's parse message (400) |
  | E | `DELETE Products?$select=Name` | 405, `Allow: GET, POST` |
  | F | `POST` to a function with `?$filter=bad` | ODL's parse message (400) |
  | G | `GET Products?$filter=<33 levels>&$expand=*` | the depth message |
  | H | `GET Products?$expand=*&$orderby=` (malformed) | the `$expand=*` message |
  | I | a throwing values callback, plus `$search=x` | the callback's message |
  | J | a throwing values callback, plus `PATCH Products(1)?$select=Name` | the callback's message |
  | K | a throwing values callback, plus `PUT` on a function | the callback's message |
  | L | a path over `MaxPathNavigations`, plus `$search=x` | the navigation-limit message |
  | M | a path over `MaxPathNavigations`, plus a malformed `$top` | ODL's parse message |
  | N | `GET Products(1)?$filter=<33 levels>` | the depth message |
  | O | `PATCH Products(1)?$filter=<33 levels>` | the depth message |
  | P | `GET Products(1)?$top=1&$expand=*` | the `$expand=*` message |
  | Q | `GET` a function with `?$expand=*` | `$expand cannot be applied to the result of …` |
  | R | `GET Products(1)/$count` | 404, `$count cannot be applied …` (ODL) |
  | S | `PATCH` on a nested-only top-level set | 404 `Resource not found for the segment '…'.` |
  | T | `GET $metadata?$filter=bad` | 200 |
  | U | `GET /odata?$filter=bad` (service document) | 200 |
  | V | `GET Products?$filter=` followed by `not ` ×40 and `(Id eq 1)` | 200 |
  | W | the same with `not ` ×220 | the `MaxFilterNodes` message |
  | X | the same with `not ` ×270 | the depth message |
  | Y | `GET Products?$filter=((((…Id eq 1…))))`, 40 levels deep | the depth message |
  | Z | `GET Products?$filter=<33 levels with an unknown property>` | the depth message |

  For rows V, W and X, find each band's real edge and pin values just inside each band.
- [ ] **Step 2: Write `PayloadSnapshotTests`.** Each test asserts the whole body string and the relevant headers (`ETag`, `OData-Version`, `Location`, `Preference-Applied`) for:
  - a flat feed with `$count=true`, a next link and ETags
  - a flat entity (200)
  - an insert read-back (201)
  - an update with `return=minimal` (204)
  - an expanded feed with a nested next link
  - an expanded entity
  - a function returning an entity list
  - an action without a result (204)

  Add `Expanded_collection_with_count_sql_is_unchanged`. It asserts the exact SQL through `host.Sql`.
- [ ] **Step 3: Run both test classes; expect PASS.**

  Run: `dotnet test --project tests/LittleMonkeyGene.OData.Tests --filter-class "*RefusalOrderTests"` and `--filter-class "*PayloadSnapshotTests"`
- [ ] **Step 4: Commit** with the message `odata: pin which refusal wins and the exact payloads before the request handler is split`.

---

### Task 2: Small helpers (no behaviour change)

**Files:**
- Create: `Http/ODataResponses.cs`.
- Modify: `Edm/ODataSchema.cs`, `Http/PathWalker.cs`, `Http/OperationHandler.cs`, `Http/InsertHandler.cs`, `Http/UpdateHandler.cs`, `Http/DeleteHandler.cs`, `Http/ReadHandler.cs` and `Http/ResourceWriter.cs`.
- Test: OT `EdmModelFactoryTests.cs`.

**Interfaces:**
- `ODataResponses.NoContent(HttpResponse response, ConcurrencyToken? token = null)`:
  - Sets 204 and `OData-Version`, plus `ETag` when a token is given.
  - Used at the six hand-written sites: `OperationHandler` ~225 (with both of its uses), `ReadHandler` ~228, `ResourceWriter` ~192, `InsertHandler` ~81, `UpdateHandler` ~109 and `DeleteHandler` ~54. Insert and update set their extra headers first.
  - `ReadBack`'s fallback answers (`UpdateHandler` ~124) already go through one place and stay as they are.
- `ODataSchema.SetOf(IEdmEntitySet set) → EntitySet` throws the same `InvalidOperationException("The entity set '{name}' has no descriptor.")`.
  - It replaces the six `FindSet(...) ?? throw` sites: `PathWalker` ~48, `OperationHandler` ~186 and ~209, Insert ~36, Update ~43 and Delete ~29.
  - The "has no entity set" throws at `OperationHandler` ~187 and ~217 keep their own messages.
- `ODataPaths.CheckNavigations(ODataPath path, ODataOptions options)` throws today's exact message. It replaces `ReadHandler` ~29 and `OperationHandler` ~92, at their current positions.
- `ExposedProperties` and `ExposedNavigations` are computed once per set. Build them in the constructor through an `IEntitySetVisitor`, as `PropertyList` is built, or lazily per set. They return the same instance on every call with unchanged contents, including the empty list for a set that is not in this schema.

- [ ] **Step 1: Write the tests; expect FAIL.**
  - `Exposed_properties_are_the_same_instance_on_every_call`
  - `Exposed_navigations_are_the_same_instance_on_every_call`
  - `Exposed_properties_of_a_set_outside_the_schema_are_empty`. This one passes today, so it is a pin.
- [ ] **Step 2: Implement, and switch the sites over.**
- [ ] **Step 3: Run the OData test project; expect all to pass**, with Task 1 unchanged.

  Run: `dotnet test --project tests/LittleMonkeyGene.OData.Tests`
- [ ] **Step 4: Commit** with the message `odata: no-content answers, set lookups, the navigation limit and exposed properties are each written once`.

---

### Task 3: Shared paging and writer cores (no behaviour change)

**Files:** Create `Http/CollectionPage.cs`. Modify `Http/ReadHandler.cs`, `Http/ExpandReader.cs` and `Http/ResourceWriter.cs`.

**Interfaces:**
- `CollectionPage` does what both `WriteCollectionAsync` methods do today:
  1. `ODataWindow.From`
  2. the page size
  3. the count when asked for (writes the problem and returns null on failure)
  4. `window.Page`
  5. the rows, listed through a delegate the caller passes
  6. `window.Cut`

  It returns the rows, the next link, the count, the window and the size. The flat caller still serves `$count` alone. The expanded caller still `Fit`s by `MaxEntitiesPerResponse` and plans its pages. Each caller keeps its own query and row type.
- `ResourceWriter` gets two private cores:
  - `WriteSetAsync(… IEdmEntitySetBase set, long? count, Uri? next, Func<ODataWriter, Task> items)` serves the feed pair.
  - `WriteSingleAsync(… set, int status, string? etag, Func<ODataWriter, Task> item)` serves the entity pair.

  The four assembly-visible methods keep their signatures.

- [ ] **Step 1: Implement.**
- [ ] **Step 2: Run the OData test project; expect all to pass.** That includes Task 1's snapshots, `Reads_without_expand_are_unchanged`, `PagingTests`, `ExpandPagingTests` and `ETagReadTests`.
- [ ] **Step 3: Commit** with the message `odata: the flat and expanded reads share their paging and their writers`.

---

### Task 4: `ODataRequestParser` and `ParsedRequest` (no behaviour change)

**Files:**
- Create: `Http/ODataRequestParser.cs`, `Http/ParsedRequest.cs` and `Http/RequestShape.cs`.
- Modify: H and `Http/ODataRequest.cs` (which carries the `ParsedRequest`).
- Test: OT `Http/ODataRequestParserTests.cs`.

**Interfaces:**
- `enum RequestShape { EntitySet, Entity, Other, Metadata }`. Each value is defined exactly by the patterns dispatch uses today:
  - `EntitySet`: the path is exactly `[EntitySetSegment]`.
  - `Entity`: exactly `[EntitySetSegment, KeySegment]`.
  - `Metadata`: the path ends in `$metadata`.
  - `Other`: everything else, including navigations, `$count` and deeper keys.
- `sealed record ParsedRequest` with these fields:
  - `ODataUriParser Parser`
  - `ODataPath Path`
  - `RequestShape Shape`
  - `bool Single`
  - `bool CountOnly`
  - `int Navigations`
  - `ODataPathSegment? OperationSegment` (the operation at the end of the path, or just before a trailing `$count`, as H's `OperationSegment` finds it)
  - `ODataOperation? Operation` (the descriptor, with today's "has no descriptor" throw)
  - `EntitySetSegment? RootSet`, set only when `Shape` is `EntitySet` or `Entity`
  - `KeySegment? RootKey`, set only when `Shape` is `Entity`
- `ODataRequestParser(ODataSchema schema, ODataOptions options)` has `ParsedRequest Parse(string method, Uri serviceRoot, string encodedUrl, IQueryCollection query)`.
  - `encodedUrl` is the **full** `GetEncodedUrl()`, as `RelativeSegments` compares it to `serviceRoot.AbsoluteUri` today. Do not rebuild it from parts.
  - It runs today's steps in **exactly today's order**:
    1. ODL path parse, with today's 404/400 mapping, including the nested-only and followed-operation cases
    2. `RefuseNestedOnlyRoot`
    3. `CheckWritePath`
    4. `CheckSegments`
    5. unless the path ends in `$metadata`: the function-result options (GET plus an operation), the depth pre-check, `RefuseExpandForms` (GET), and `ParseQueryOptions`. `ParseQueryOptions` keeps today's `ODataException` → 400 mapping (Unrecognized excepted), and the ODL settings keep `MaximumExpansionDepth/Count = Max… + 1`.
- H keeps:
  - the URL length check
  - the service document
  - `$openapi`
  - the `$metadata` 405
  - dispatch (now on `Shape` and method)
  - `Caller`
  - exception mapping
  - `LogLimiting`

- [ ] **Step 1: Write `ODataRequestParserTests`; expect FAIL** because the type does not exist.
  - Build the schema without HTTP, as `Query/FilterDepthTests` does.
  - Assert `Shape`, `Single`, `CountOnly`, `Navigations`, `Operation`, `RootSet` and `RootKey` for:
    - a set
    - an entity
    - a navigation
    - `Categories(1)/Products(2)`
    - `$count`
    - a bound function
    - an imported action
    - `$metadata`
  - Assert the exception type and message for:
    - an unknown segment
    - a segment after an operation
    - a nested-only root
    - a write through a navigation
    - `$count` in the middle of the path
- [ ] **Step 2: Implement the parser, and switch H to it.** H dispatches on `Shape` exactly as its patterns do today.
- [ ] **Step 3: Run the OData test project; expect all to pass,** with Task 1 unchanged. Then commit with the message `odata: the request is parsed once, by a parser that needs no HTTP`.

---

### Task 5: Handlers read what the parser found (no behaviour change)

**Files:** Modify `Http/OperationHandler.cs`, `Http/ExpandReader.cs`, `Http/InsertHandler.cs`, `Http/UpdateHandler.cs` and `Http/DeleteHandler.cs`.

- [ ] **Step 1: Replace the duplicated lookups.**
  - `OperationHandler`'s two `FindLastIndex` lookups (~101 and ~267) and `ExpandReader`'s `Any(...)` (~230) read `ParsedRequest`.
  - Insert, update and delete take `RootSet`/`RootKey` and drop their own path matching, including Insert's unreachable 400.
  - Everything else stays where it is, in particular the operation `405` and the navigation limit.
- [ ] **Step 2: Run the OData test project; expect all to pass,** with Task 1 unchanged. Then commit with the message `odata: handlers read the parsed request instead of matching the path again`.

---

### Task 6: The query-option rules in one place, before the caller

**Files:**
- Create: `Query/QueryOptionRules.cs`.
- Modify:
  - `Query/ODataQueryOptions.cs`: `Check` and `RefuseAll` fold into the table.
  - `Http/OperationHandler.cs`: `CheckOptions` folds in, and its method `405` moves out to dispatch.
  - `Http/ODataRequestParser.cs` and H.
  - `Http/ReadHandler.cs`: the navigation limit moves out to dispatch.
- Test: OT `Http/RefusalOrderTests.cs` (rows change as named below) and OT `Query/QueryOptionRulesTests.cs` (new).

**Interfaces:**
- `ODataRequestParser.Parse` splits in two:
  - `ParsePath` runs path steps 1–4 and the navigation limit.
  - `ParseOptions` runs the depth check and then ODL option parsing, with today's exception mapping.
- Dispatch order:
  1. `ParsePath`
  2. the `405` (both the path's and the operation's, with today's messages and `Allow` headers)
  3. `QueryOptionRules.Check`
  4. `ParseOptions`
  5. `Caller`
  6. the handler

  `$metadata`, the service document and `$openapi` never reach steps 3 and 4.
- `QueryOptionRules.Check(ParsedRequest request, string method, IQueryCollection query)` applies one table, keyed by shape, method and operation. It covers everything `Check`, `RefuseAll`, `CheckOptions` and `RefuseExpandForms` do today, with every message verbatim. Precedence comes in tiers, so that today's order inside these checks is kept:
  1. The function-result rule (GET plus a function).
  2. The `$expand` text forms (`*`, `$levels`) on GET, function GETs included, as today.
  3. Per-option shape and method rules, with the first offending option in query-string order winning. The method is reported as `RefuseAll` reports it today, with update's casing as sent.
- `ReadHandler`'s rule "`$count applies to collections only.`" is unreachable, because ODL refuses those paths with a 404 (row R). It is deleted, not moved.
- **Deliberate changes, by category.** Task 1's rows are updated to the new answers, and the CHANGELOG change happens in Task 7.
  1. **Path, method and option refusals now come before the host values callback.** A refused request no longer runs the callback, and the refusal beats a throwing callback. Rows I, J and K change to the `$search` message, "not supported on PATCH", and the `405`.
  2. **A specific option refusal beats ODataLib's parse and bind messages.**
     - Row A: "applies to collections only".
     - Row B: "does not apply to $count".
     - Row C: "not supported on PATCH".
     - `$levels` on a write: "not supported on {method}".
  3. **A `405` beats malformed options.** Row D becomes `405` with `Allow: GET, POST`, and row F becomes `405`.
  4. **The navigation limit beats malformed options.** Row M becomes the navigation-limit message. Row L is unchanged.
  5. **An option refusal beats the `$filter` depth check.** Rows G, N and O change to the `$expand=*` message, "applies to collections only", and "not supported on PATCH".

  Rows E, H, P, Q, R, S, T and U and all the depth bands keep their answers.

- [ ] **Step 1: Update rows A–D, F, G, I–K and M–O to their new answers.**
  - Write `QueryOptionRulesTests` without HTTP: one row per rule, shape and tier, each asserting the exact message.
  - Include the tier cases: a function plus `$expand=*`, and `Products(1)?$top=1&$expand=*`.
  - Run; expect FAIL.
- [ ] **Step 2: Implement the table and the new dispatch order. Delete the old checks.**
- [ ] **Step 3: Run the OData test project; expect all to pass.** These existing exact-message tests stay unchanged:
  - `FunctionTests.Query_option_on_a_value_result_is_400`
  - `ActionTests.Query_option_on_an_action_is_400`
  - `ExpandRefusalTests`
  - `DeleteTests` ~210
  - `OpenApiTruthTests`
- [ ] **Step 4: Commit** with the message `odata: every query-option rule is one table, checked once after the method is answered and before the options are parsed or the caller is built`.

---

### Task 7: Top-level `$filter` depth measured like nested filters; finish

**Files:**
- Modify:
  - `Http/ODataRequestParser.cs`: remove `RecursionStepsPerLevel`, `ParserDefaultFilterLimit`, `ParsesWithoutLimit` and the text pre-check.
  - `Query/FilterDepth.cs` (summary).
  - `Http/ODataOptions.cs` (the `MaxFilterDepth` docs).
  - `docs/api/guides/odata.mdx` ~46.
  - `CHANGELOG.md`.
  - `.github/workflows/ci.yml`.
- Test: OT `Http/SkeletonTests.cs` (depth tests), `Http/RefusalOrderTests.cs` (rows V–Z) and `Query/FilterDepthTests.cs`.

**Interfaces:**
- In `ParseOptions`, ODataLib parses `$filter` first. `FilterDepth.Of(filter.Expression)` is then checked against `MaxFilterDepth` before the other options are parsed. The message stays `The $filter is nested deeper than {n} levels.`. ODataLib's own 800-step limit still bounds parsing.
- **Deliberate changes, all named in the CHANGELOG.**
  1. Redundant parentheses no longer count. Row Y becomes 200. At about 100 levels or more, ODL's own message answers, as today.
  2. A chain of `not` or `-` counts one level per operator.
     - Row V becomes the depth message.
     - Row W becomes the depth message.
     - Row X is unchanged, unless the implementer finds its band differs.
     - Pin the exact new edge: 32 accepted, 33 refused.
  3. A filter that is too deep and does not bind gets ODataLib's bind message. Row Z changes.
  4. `MaxFilterDepth` now means levels of operator nesting, as it already did for nested filters.

- [ ] **Step 1: Rewrite and add the tests; expect FAIL.**
  - Rewrite `SkeletonTests.Filter_over_the_depth_limit_is_400` and `Filter_depth_limit_boundary` to the `Nested(n)` shape that `ExpandRefusalTests` uses (32 → 200, 33 → 400).
  - Update rows V–Z.
  - Add `Filters_as_long_as_the_url_allows_answer_without_crashing`: a `not` chain and an `and` chain that fill `MaxUrlLength`, at the top level and in a nested `$expand` filter. Each must answer 400 or 200, never 500.
- [ ] **Step 2: Implement, and rewrite the docs.**
  - New `MaxFilterDepth` summary: "the deepest `$filter` expression accepted, in levels of operator nesting: each operator, function call, lambda and `not` counts one level; parentheses do not. The same measure applies to filters nested in `$expand`."
  - Remove the remarks about recursion steps and about unary chains costing a third.
  - Keep this one: "ODataLib refuses an expression more than about 99 parentheses deep on its own."
  - Update `FilterDepth`'s summary, and the guide line at `odata.mdx` ~46.
- [ ] **Step 3: Run the whole solution with coverage, as CI does; expect all to pass.**

  Run: `dotnet test -c Release --coverage --coverage-output-format cobertura --results-directory /private/tmp/lmg-cov`
- [ ] **Step 4: Update the CI floor and the CHANGELOG.**
  - Set the floor to the total minus 10, and the comment's total to the total.
  - Add this under Unreleased: "OData: every refusal of a path, a method or a query option now comes before the host's caller values are read, so a refused request no longer runs that callback, and its refusal wins over an error the callback throws. A query option a request does not take is refused in its own words, and a method the path does not answer is `405`, before the options are parsed; such a request with a malformed option was answered with the parser's message. A path with too many navigations is refused before its options are parsed. `$filter` depth is measured on the parsed expression at the top level too, as it already was in `$expand`: redundant parentheses no longer count, each `not` counts one level, a filter that is too deep and does not bind gets the binding error, and a query option that is refused anyway is refused before the depth is measured. The request handler is split into a parser that needs no HTTP and the dispatch ([issue 40](https://github.com/NocoreNL/little-monkey-gene/issues/40))."
- [ ] **Step 5: Commit** with the message `odata: the top-level $filter is measured like nested ones, on the parsed expression`.
