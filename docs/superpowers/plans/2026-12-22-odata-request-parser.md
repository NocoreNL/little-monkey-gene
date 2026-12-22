# OData Request Parser Implementation Plan (issue #40)

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** `ODataRequestHandler` dispatches, serves OpenAPI, builds the caller and maps exceptions. Path parsing and validation move to an `ODataRequestParser` that can be tested without HTTP. The query-option rules are checked in one place. Top-level and nested `$filter` depth are measured the same way. The small repetitions the issue lists are written once.

**Architecture:**
- `ODataRequestParser` turns the method, the encoded URL and the query into a `ParsedRequest`. That record holds the parsed path, its shape (set, entity, navigation, `$count`, operation, `$metadata`), the operation and its segment, the root set and key for writes, and the navigation count.
- Handlers read these facts instead of finding the operation segment again or matching path patterns again.
- `QueryOptionRules` holds every option rule in one table, keyed by the request's shape, method and operation. It runs once, after the method's `405` and before ODataLib parses the options.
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
- Line numbers below are approximate, taken at main 7326fb1; the code is the authority.
- "H" means `src/LittleMonkeyGene.OData/Http/ODataRequestHandler.cs`, and "OT" means `tests/LittleMonkeyGene.OData.Tests/`.

## Global Constraints

- **The public API does not change.** The public types are `ODataOptions`, `ODataBadRequestException`, `MapOData<TContext>` and `AddOData<TContext>`. Everything this plan touches is internal.
- **Every status code, OData error code, error message and `Allow` header stays verbatim.** The exceptions are the deliberate changes named in Task 5 and Task 6. Messages are pinned by tests, by the fragment list in `OpenApiTruthTests`, and by `docs/api/guides/odata.mdx`.
- **The SQL and the response payloads stay byte-identical.**
  - `ExpandTests.Reads_without_expand_are_unchanged` pins the flat read's SQL.
  - The snapshots added in Task 1 pin the payloads.
- **The host values callback, and so `Caller(http)`, still runs after every refusal it runs after today.** No refusal moves behind it.
- **Trimming and AOT:** no reflection and no `MakeGenericType`. Generic work goes through the existing visitors, such as `IEntitySetVisitor`.
- **Build rules:** warnings are errors, StyleCop applies, XML docs on every new member, one type per file.
- **Tests and commits:**
  - Tests use AwesomeAssertions.
  - Commits end with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
  - CI `--minimum-expected-tests` is the total minus 10, and the comment above it names the total. At plan time the total is 3303 and the floor 3293; the floor changes only in Task 6.

## Review Focus

1. **A request with several problems.** Today's winner of each combination is pinned in Task 1. Tasks 2–4 must keep every winner. Task 5 changes only the winners it names, and Task 6 only the depth ones.
2. **The expanded read and the flat read.** Their SQL must not change, and nothing may move between the two queries. `Reads_without_expand_are_unchanged` and the Task 1 SQL snapshot guard this.
3. **`$metadata`, the service document and `$openapi`.** Their query options are ignored today, so they never reach the option rules, the parser's option parsing or the depth check. Task 1 pins this, and Tasks 4–6 keep it.
4. **A top-level `$filter` at or past the depth limit.**
   - Redundant parentheses, `not` chains, and a filter that is both too deep and binds badly change behaviour in Task 6, as named.
   - A `not` chain and an `and` chain as long as `MaxUrlLength` allows must answer `400` or `200` without crashing, at the top level and nested.
5. **Writes.** Insert, update and delete stop matching the path a second time. They then rely on the dispatcher's match, so they must still reject the paths they reject today, with the same answers.

---

### Task 1: Pin today's behaviour (tests only)

**Files:**
- Create: OT `Http/RefusalOrderTests.cs` and OT `Http/PayloadSnapshotTests.cs`

- [ ] **Step 1: Write `RefusalOrderTests`.** Each test asserts status, code and exact message (or the `Allow` header), as today's code answers. Use `SalesHost` or `ODataTestHost`, as the neighbouring tests do. One test per row:

  | Request | Today's winner |
  |---|---|
  | `GET Products(1)?$top=x` | ODL's parse message for `$top` (400) |
  | `GET Products/$count?$orderby=Nope` | ODL's bind message (400) |
  | `PATCH Products(1)?$filter=Id eq` | ODL's parse message (400) |
  | `DELETE Products?$top=x` | ODL's parse message (400) |
  | `DELETE Products?$select=Name` | 405 with `Allow: GET, POST` |
  | `POST` to a function with `?$filter=bad` | ODL's parse message (400) |
  | `GET Products?$filter=<33 levels>&$expand=*` | the depth message |
  | `GET Products?$expand=*&$orderby=` (malformed) | the `$expand=*` message |
  | a values callback that throws `ODataBadRequestException`, plus `$search=x` | the callback's message |
  | `PATCH` on a nested-only top-level set | 404 `Resource not found for the segment '…'.` |
  | `GET $metadata?$filter=bad` | 200 |
  | `GET /odata?$filter=bad` (service document) | 200 |

  These rows describe today's code. If a row does not hold, pin what the code actually answers and say so in the report. Task 5 refers to these rows by name.
- [ ] **Step 2: Write `PayloadSnapshotTests`.** Each test asserts the whole response body string and the relevant headers (`ETag`, `OData-Version`, `Location`, `Preference-Applied`):
  - a flat feed with `$count=true`, a next link and ETags;
  - a flat entity (200);
  - an insert read-back (201);
  - an expanded feed with a nested next link;
  - an expanded entity;
  - a function returning an entity list;
  - an action without a result (204).

  Also add `Expanded_collection_with_count_sql_is_unchanged`, which asserts the exact SQL of an expanded collection read with `$count=true` through `host.Sql`.
- [ ] **Step 3: Run them; expect PASS.**

  Run: `dotnet test --project tests/LittleMonkeyGene.OData.Tests --filter-class "*RefusalOrderTests"` and `--filter-class "*PayloadSnapshotTests"`
- [ ] **Step 4: Commit.** Message: `odata: pin which refusal wins and the exact payloads before the request handler is split`

---

### Task 2: Small helpers (no behaviour change)

**Files:**
- Create: `Http/ODataResponses.cs`
- Modify:
  - `Edm/ODataSchema.cs`
  - `Http/PathWalker.cs`, `Http/OperationHandler.cs`, `Http/InsertHandler.cs`, `Http/UpdateHandler.cs`, `Http/DeleteHandler.cs`, `Http/ReadHandler.cs`
  - `Http/ResourceWriter.cs`, `Http/ReadBack.cs`
- Test: OT `EdmModelFactoryTests.cs` or `ODataSchemaKeyTests.cs`

**Interfaces:**
- `ODataResponses.NoContent(HttpResponse response, ConcurrencyToken? token = null)` sets 204 and `OData-Version`, plus the `ETag` when a token is given.
  - Use it at the six hand-written sites: `OperationHandler.NoContentAsync` and its two uses, `ReadHandler` ~228, `ResourceWriter` ~189, `InsertHandler` ~78, `UpdateHandler` ~100 and `DeleteHandler` ~53.
  - Insert and update set their own extra headers, then call it.
- `ODataSchema.SetOf(IEdmEntitySet set) → EntitySet` throws the same `InvalidOperationException("The entity set '{name}' has no descriptor.")`. It replaces the six `FindSet(...) ?? throw` sites.
- `ODataPaths.CheckNavigations(ODataPath path, ODataOptions options)` throws today's exact `MaxPathNavigations` message. It replaces the two copies (`ReadHandler` ~29 and `OperationHandler` ~92), and each caller calls it at its current position.
- `ExposedProperties` and `ExposedNavigations` are computed once per set. They are built in the constructor through an `IEntitySetVisitor`, as `PropertyList` is, or lazily into a `ConcurrentDictionary<EntitySet, object>`. The same instance is returned on every call, and the contents are unchanged.

- [ ] **Step 1: Write `Exposed_properties_are_the_same_instance_on_every_call` and `Exposed_navigations_are_the_same_instance_on_every_call`.** Run them; expect FAIL.
- [ ] **Step 2: Implement the four helpers and switch every site to them.**
- [ ] **Step 3: Run the OData test project.** Expect everything to pass, with Task 1 unchanged.

  Run: `dotnet test --project tests/LittleMonkeyGene.OData.Tests`
- [ ] **Step 4: Commit.** Message: `odata: no-content answers, set lookups, the navigation limit and exposed properties are each written once`

---

### Task 3: Shared paging and writer cores (no behaviour change)

**Files:**
- Create: `Http/CollectionPage.cs`
- Modify: `Http/ReadHandler.cs`, `Http/ExpandReader.cs`, `Http/ResourceWriter.cs`

**Interfaces:**
- `CollectionPage` does what both `WriteCollectionAsync` methods do today:
  1. `ODataWindow.From`
  2. the page size
  3. the count, when asked for, writing the problem and returning null on failure
  4. `window.Page`
  5. listing the rows through a delegate the caller passes
  6. `window.Cut`

  Its result carries the rows, the next link, the count, the window and the page size. The flat caller still serves `$count` alone. The expanded caller still `Fit`s by `MaxEntitiesPerResponse` and plans its pages. Each keeps its own query and its own row type.
- In `ResourceWriter`:
  - Private `WriteSetAsync(… IEdmEntitySetBase set, long? count, Uri? next, Func<ODataWriter, Task> items)` serves the feed pair.
  - Private `WriteSingleAsync(… set, int status, string? etag, Func<ODataWriter, Task> item)` serves the entity pair.
  - The four public-in-assembly methods keep their signatures.

- [ ] **Step 1: Implement.**
- [ ] **Step 2: Run the OData test project.** Expect everything to pass, including Task 1's snapshots, `Reads_without_expand_are_unchanged`, `PagingTests`, `ExpandPagingTests` and `ETagReadTests`.
- [ ] **Step 3: Commit.** Message: `odata: the flat and expanded reads share their paging and their writers`

---

### Task 4: `ODataRequestParser` and `ParsedRequest` (no behaviour change)

**Files:**
- Create: `Http/ODataRequestParser.cs`, `Http/ParsedRequest.cs` and `Http/RequestShape.cs`
- Modify: H, `Http/OperationHandler.cs`, `Http/ExpandReader.cs`, `Http/InsertHandler.cs`, `Http/UpdateHandler.cs`, `Http/DeleteHandler.cs`, `Http/ReadHandler.cs`, and `Http/ODataRequest.cs` (it carries the `ParsedRequest`)
- Test: OT `Http/ODataRequestParserTests.cs`

**Interfaces:**
- `enum RequestShape { Set, Entity, Navigation, Count, Operation, Metadata }`. The service document and `$openapi` are answered before parsing, as today.
- `sealed record ParsedRequest`:
  - `ODataUriParser Parser`
  - `ODataPath Path`
  - `RequestShape Shape`
  - `bool Single`
  - `bool CountOnly`
  - `int Navigations`
  - `ODataPathSegment? OperationSegment`
  - `int OperationIndex`
  - `ODataOperation? Operation`: the descriptor, resolved through `schema.FindOperation` with today's "has no descriptor" throw
  - `EntitySetSegment? RootSet`
  - `KeySegment? RootKey`
- `ODataRequestParser(ODataSchema schema, ODataOptions options)`. Its method `ParsedRequest Parse(string method, Uri serviceRoot, string encodedPathAndQuery, IQueryCollection query)` takes over H's parsing and validation:
  - `ParsePath`, `NestedOnlyStart`, `FollowedOperation`, `RelativeSegments` and `UnknownSegment`
  - `RefuseNestedOnlyRoot`, `CheckWritePath` and `CheckSegments`
  - the option steps of `Parse`: the function-result options, the depth pre-check, `RefuseExpandForms` and `ParseQueryOptions`

  It throws the same exceptions, with the same messages, in **exactly today's order**:
  1. ODL path parse, with today's 404/400 mapping, including the nested-only and followed-operation cases
  2. `RefuseNestedOnlyRoot`
  3. `CheckWritePath`
  4. `CheckSegments`
  5. Unless the path ends in `$metadata`:
     - the function-result options (GET plus an operation)
     - the depth pre-check
     - `RefuseExpandForms` (GET)
     - `ParseQueryOptions`

  The depth pre-check stays the text pre-parse here; Task 6 changes it.
- H keeps the URL length check, the service document, `$openapi`, the `$metadata` 405, dispatch by `ParsedRequest.Shape` and method, `Caller`, exception mapping and `LogLimiting`.
- The operation segment is found once, in the parser. `OperationHandler`'s two `FindLastIndex` lookups and `ExpandReader`'s `Any(...)` read `ParsedRequest`.
- The dispatcher passes the matched root set and key. Insert, update and delete drop their own path matching, including Insert's unreachable 400.

- [ ] **Step 1: Write `ODataRequestParserTests`; expect FAIL** because the type does not exist. Build the schema without HTTP, as `Query/FilterDepthTests` does. Assert the `Shape`, `Single`, `CountOnly`, `Navigations` and `Operation` of:
  - a set
  - an entity
  - a navigation
  - `$count`
  - a bound function
  - an imported action
  - `$metadata`

  Assert the exception type and message of:
  - an unknown segment
  - a segment after an operation
  - a nested-only root
  - a write through a navigation
  - `$count` in the middle of the path
- [ ] **Step 2: Implement the parser, and switch H and the handlers to it.**
- [ ] **Step 3: Run the OData test project.** Expect all to pass, with Task 1 unchanged.
- [ ] **Step 4: Commit.** Message: `odata: the request is parsed once, by a parser that needs no HTTP, and handlers read what it found`

---

### Task 5: The query-option rules in one place

**Files:**
- Create: `Query/QueryOptionRules.cs`
- Modify:
  - `Query/ODataQueryOptions.cs`: `Check` and `RefuseAll` fold into the new class.
  - `Http/OperationHandler.cs`: `CheckOptions` folds in.
  - `Http/ODataRequestParser.cs`, H, the four handlers, and `Http/ReadHandler.cs` (the `$count` collections-only rule).
- Test: OT `Http/RefusalOrderTests.cs` (the named rows change), plus a new OT `Query/QueryOptionRulesTests.cs`

**Interfaces:**
- `QueryOptionRules.Check(ParsedRequest request, string method, IQueryCollection query)` applies one table, keyed by shape, method and operation. The table covers everything `Check`, `RefuseAll`, `CheckOptions`, `RefuseExpandForms` and the `$count`-on-a-single-entity rule do today, with each message verbatim.
  - The first offending option in query-string order wins, as today.
  - The method is reported as `RefuseAll` reports it today, so update's casing as sent is kept.
- **Where it runs:** once per request, after the parser's path checks **and after dispatch has answered any `405`**, before ODataLib parses the options, and before `Caller`.
  - `$metadata`, the service document and `$openapi` never reach it.
  - `ODataRequestParser.Parse` is therefore split into `ParsePath` (path checks; returns a `ParsedRequest` without options) and `ParseOptions` (ODL option parsing).
  - Dispatch runs `ParsePath`, then the `405`, then `QueryOptionRules.Check`, then the depth check, then `ParseOptions`.
- **Deliberate changes** (Task 1 rows updated, CHANGELOG in Task 6):
  1. `GET Products(1)?$top=x` → `The query option '$top' applies to collections only.`: the specific refusal now beats ODL's parse message.
  2. `PATCH Products(1)?$filter=Id eq` → `The query option '$filter' is not supported on PATCH.` The same applies to POST and DELETE with a malformed option.
  3. `DELETE Products?$top=x` → `405` with `Allow: GET, POST`: a method the path does not answer is refused before its options are looked at.
  4. `POST` to a function with `?$filter=bad` → `405`, for the same reason.
  5. `$expand=*` and `$levels` on a write → `not supported on {method}` instead of ODL's or the translator's answer.

  The callback rows and the `$metadata` and service-document rows stay unchanged.

- [ ] **Step 1: Update the Task 1 rows for changes 1–5 to their new answers. Write `QueryOptionRulesTests`**, one row per rule and shape, asserting the exact message without HTTP. Run them; expect FAIL.
- [ ] **Step 2: Implement the rules, split `Parse`, and delete the old checks.**
- [ ] **Step 3: Run the OData test project; expect all to pass.** The existing exact-message tests stay unchanged: `FunctionTests.Query_option_on_a_value_result_is_400`, `ActionTests.Query_option_on_an_action_is_400`, `ExpandRefusalTests`, `DeleteTests` ~210, and `OpenApiTruthTests`.
- [ ] **Step 4: Commit.** Message: `odata: every query-option rule is one table, checked once after the method is answered and before the options are parsed`

---

### Task 6: Top-level `$filter` depth measured like nested filters; finish

**Files:**
- Modify:
  - H or `Http/ODataRequestParser.cs`: remove `RecursionStepsPerLevel`, `ParserDefaultFilterLimit`, `ParsesWithoutLimit` and `CheckFilterDepth`.
  - `Query/FilterDepth.cs` (summary)
  - `Http/ODataOptions.cs` (the `MaxFilterDepth` docs)
  - `docs/api/api-reference/LittleMonkeyGene/ODataOptions.mdx`: regenerate the API docs as the repo does. Otherwise edit by hand, fixing the stale `MaxFilterNodeCount` there too.
  - `docs/api/guides/odata.mdx` ~46
  - `CHANGELOG.md` and `.github/workflows/ci.yml`
- Test: OT `Http/SkeletonTests.cs` (the depth tests), `Http/RefusalOrderTests.cs` (the depth row) and `Query/FilterDepthTests.cs`

**Interfaces:**
- The top-level `$filter` is parsed by ODataLib, then measured with `FilterDepth.Of(filter.Expression)` against `MaxFilterDepth`. The message is unchanged: `The $filter is nested deeper than {n} levels.`
  - This happens in `ParseOptions`, right after ODL parses `$filter` and before the other options.
  - ODataLib's own 800-step limit still bounds parsing.
- **Deliberate changes**, all named in the CHANGELOG:
  1. Redundant parentheses no longer count, so `((((Id eq 1))))` 33–99 levels deep is accepted. Today it is refused. At 100 levels or more it is ODL's message, as today.
  2. A chain of 33 or more `not` or `-` is refused with the depth message. Today it is accepted.
  3. A filter that is too deep **and** fails to bind gets ODataLib's bind message instead of the depth message.
  4. `MaxFilterDepth` now means levels of operator nesting, as it already does for nested filters.

- [ ] **Step 1: Rewrite and add the tests; expect FAIL.**
  - Rewrite `SkeletonTests.Filter_over_the_depth_limit_is_400` and `Filter_depth_limit_boundary` to the `Nested(n)` shape `ExpandRefusalTests` uses (32 → 200, 33 → 400).
  - Add `Redundant_parentheses_do_not_count_toward_the_depth` (40 levels → 200).
  - Add `A_not_chain_past_the_depth_is_400` (33 `not`).
  - Add `Filters_as_long_as_the_url_allows_answer_without_crashing`: a `not` chain and an `and` chain filling `MaxUrlLength`, at the top level and in a nested `$expand` filter. Assert 400 or 200, not 500.
- [ ] **Step 2: Implement, and rewrite the docs.**
  - `MaxFilterDepth` summary: "the deepest `$filter` expression accepted, in levels of operator nesting: each operator, function call, lambda and `not` counts one level; parentheses do not. The same measure applies to filters nested in `$expand`." Remove the remarks about recursion steps and about unary chains costing a third.
  - Keep the 800-step cap, reworded: "ODataLib refuses an expression more than about 99 parentheses deep on its own."
- [ ] **Step 3: Run the whole solution with coverage, as CI does.** Expect everything to pass.

  Run: `dotnet test -c Release --coverage --coverage-output-format cobertura --results-directory /private/tmp/lmg-cov`
- [ ] **Step 4: Update the CI floor and the CHANGELOG.**
  - Set the floor to the total minus 10, and set the comment's total.
  - Add under Unreleased: "OData: a query option a request does not take is refused in its own words before the options are parsed, and a method the path does not answer is `405` before its options are looked at; a malformed option on such a request was answered with the parser's message. `$filter` depth is measured on the parsed expression at the top level too, as it already was in `$expand`: redundant parentheses no longer count, a chain of `not` counts one level per `not`, and a filter that is too deep and does not bind gets the binding error. The request handler is split into a parser that needs no HTTP and the dispatch ([issue 40](https://github.com/NocoreNL/little-monkey-gene/issues/40))."
- [ ] **Step 5: Commit.** Message: `odata: the top-level $filter is measured like nested ones, on the parsed expression`
