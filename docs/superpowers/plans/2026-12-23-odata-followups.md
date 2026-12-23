# OData Follow-ups Implementation Plan (issue #55)

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Two things:
- A system query option sent without its `$` (`top=1`, `filter=…`) is no longer answered as if it weren't there.
- The test and documentation gaps that #40's reviews deferred are closed.

**Architecture:**
- `QueryOptionRules` already decides, in one table, which options a request takes. It gains one rule that runs before the others for every method: a name that is a system query option without its `$` is refused. The resolver states that no-dollar mode is off.
- The rest is tests, one cache-order fix in `ODataSchema`, and doc comments.

**Tech Stack:** .NET 11, Microsoft.OData.Core 9.1.0, ASP.NET Core, xUnit v3 on Microsoft.Testing.Platform, AwesomeAssertions.

**Spec:** GitHub issue #55 (`gh issue view 55 -R NocoreNL/little-monkey-gene`). "O" means `src/LittleMonkeyGene.OData/` and "OT" means `tests/LittleMonkeyGene.OData.Tests/`. Exploration on 2026-12-23 probed the behaviour over HTTP and against `ODataUriParser` directly:
- **No refusal is bypassed, but the answer is silently wrong.**
  - In ODataLib 9.1 the no-dollar flag lives on the resolver (`ODataUriResolver.EnableNoDollarQueryOptions`, default false). `OperationUriResolver` (O `Http/OperationUriResolver.cs`) never sets it.
  - So `top=1`, `filter=…`, `select=…` and so on are filed under `CustomQueryOptions` and ignored:
    - `GET Products?top=1` → 200 with every row.
    - `GET Products(1)?top=1` → 200 with the entity, while `?$top=1` → 400 "The query option '$top' applies to collections only."
    - `GET Products/$count?filter=Name eq 'Saw'` → 200 with the unfiltered count.
    - `PATCH`/`DELETE Products(1)?select=Name` → the write runs.
    - `top=1&$top=2` → `$top=2` applies.
  - OData 4.01 makes the `$` optional. We announce `OData-Version: 4.0` (O `Http/ODataHeaders.cs:23`), so a 4.01 client that drops the `$` gets the full, unfiltered answer.
- **Setting the parser's flag and then assigning `Resolver` discards it.** The flag must be set on the resolver.
- **Existing rows pin today's acceptance:**
  - OT `Query/QueryOptionRulesTests.cs:46` `"Products?filter=bad&custom=1"` in `A_read_takes_the_options_of_its_path`.
  - `:65` `("POST", "Touch?filter=1")` in `A_write_or_an_action_takes_other_options`.
- **The deferred gaps:**
  - **Rows T and U** (OT `Http/RefusalOrderTests.cs:248-269`). T asserts only 200 and `application/xml`. U asserts 200 and a `value` of length 2.
  - **`Filters_as_long_as_the_url_allows_answer_without_crashing`** (OT `Http/SkeletonTests.cs:106-133`) accepts any 400 that is not the URL-length one. What its rows actually answer:
    - The two `"not "` rows chain `not` with no parentheses, so ODataLib's *bind* error answers: "A unary operator with an incompatible type was detected. Found operand type 'Edm.Int32' for operator kind 'Not'."
    - The two `and` rows answer "$filter: the expression has more than 200 nodes."
    - No row reaches our depth message or ODataLib's recursion message.
  - **`ODataRequestParserTests.A_malformed_option_is_400_with_the_parser_message`** (OT `Http/ODataRequestParserTests.cs:201-209`) matches `"*'x'*"`. The exact text is "Invalid value 'x' for $top query option found. The $top query option requires a non-negative integer value."
  - **`ODataSchema.ExposedProperties` / `ExposedNavigations`** (O `Edm/ODataSchema.cs:274-313`) run `Entity(set)`, which is two dictionary lookups, before the cache check, on every call. The comment says "Computed once per set".
  - **Count-only:** `ReadHandler.cs:280` does `read.Count!.Value`. `CollectionPage.ReadAsync` (O `Http/CollectionPage.cs:21-59`) always sets `Count` when `countOnly` or `window.Count` is set and the page is non-null. Neither its `<returns>` nor `CollectionRows.Count`'s doc (O `Http/CollectionRows.cs:7-12`) says so.

### Owner decision (approved 2026-12-23)

- **D1. A system query option without its `$` is refused with 400, on every method and path that reaches `QueryOptionRules`.**
  - **Which names:** the 15 names ODataLib treats as system options, compared case-insensitively without the `$`: `filter`, `apply`, `orderby`, `select`, `expand`, `skip`, `skiptoken`, `deltatoken`, `id`, `top`, `index`, `count`, `format`, `search`, `compute`.
  - **Message:** `The query option 'top' needs a '$': system query options are written '$top'.` It uses the name as the client typed it, then the `$` form in lower case.
  - **Order:** this rule is a separate first pass in `Check`, over every key, for every method. It runs before the function-result tier (which runs only for a `GET` of a function), the `$expand`-form tier and the shape rule. So `Products(1)?$search=x&select=Name` and `POST Products?$select=Name&select=Name` both get the no-dollar message.
  - **Unaffected:** `$metadata`, `$openapi` and the service document answer before `QueryOptionRules` runs, so they still ignore it. Rows T and U already cover that order for a bad `$filter`.
  - **Effect:** a 4.01-style client gets a clear 400 instead of a silently wrong 200. A custom option is still taken if its name is not one of these 15.
  - **This is a breaking change for some hosts.** The library itself reads no custom options. A host can, though: the `values` callback gets the `HttpContext` (O `ODataEndpointRouteBuilderExtensions.cs:42`), and middleware sees the query. A host that uses `?id=`, `?format=`, `?search=`, `?count=` or `?index=` as its own parameter now gets 400. The CHANGELOG and the guide say so.
  - **Alternatives:**
    - **(b) Turn on 4.01 no-dollar mode** (`EnableNoDollarQueryOptions = true` on the resolver).
      - `QueryOptionRules`, `ODataWindow.NextLink` and `RefuseExpandForms` would have to normalise names.
      - So would `ExpandText`, which recognises nested `$levels`, `$expand` and `*` only in their `$` form (O `Query/ExpandText.cs:68-84`). Without that, `$expand=Category(levels=2)` would get past our refusals: the very bypass the issue feared.
      - `top=1&$top=2` would become ODataLib's "Query option '$top/top' was specified more than once…".
      - This is the largest change, and we still announce OData 4.0.
    - **(c) Keep ignoring them.** Pin the flag off with a test and document that a name without `$` is a custom option and is ignored. This is OData 4.0-correct, but it leaves the silent wrong answer.

## Global Constraints

- Warnings are errors; StyleCop applies; new src members get XML docs.
- Tests use AwesomeAssertions. Run one test class with `dotnet test --project OT --filter-class "*Name"`.
- The CI floor at `.github/workflows/ci.yml` ~190-199 is `--minimum-expected-tests` = total − 10, and the comment above it names the total. The work starts from `main` after PR #59 (#53) merges. There the total is 3539 and the floor 3529 (ci.yml:200). Only OData.Tests changes, and its count (1096) is deterministic; the new total is 3539 plus the net OData.Tests delta.
- Messages are pinned with their exact text. Each test row names the request and the full message.
- Commits end with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. Never stage `.DS_Store`.

## Review Focus

1. A client that sends a name in another case (`TOP=1`, `Filter=…`) gets the same refusal as `top=1`, and the message echoes the client's own spelling.
2. A non-system name that only looks similar (`custom=1`, `topper=1`, `levels=2`, `@p=1`, `$`-prefixed names) is not caught by the new rule. `levels` is not one of the 15 names.
3. An unknown `$` name still gets its existing message ("…is not supported."), not the no-dollar message.
4. Writes (`PATCH`, `PUT`, `DELETE`, `POST`) and actions refuse `select=…` with the no-dollar message before any body is read or hook runs.
5. A composable function's result (`Products(1)/Similar()?top=1`), a non-composable one (`Total()?filter=true`) and a function returning a list of entities (`Shelves()?top=1`) refuse it as well, rather than ignoring it.

---

### Task 1: Refuse system options without `$` (D1)

**Files:**
- Modify:
  - O `Query/QueryOptionRules.cs`: the class doc, `Check`, and a new private rule.
  - O `Http/OperationUriResolver.cs`: the ctor sets `EnableNoDollarQueryOptions = false` explicitly, and the class doc gets one sentence saying why: names without `$` are refused by `QueryOptionRules`, not mapped.
  - `docs/api/guides/odata.mdx` ~96 (one sentence) and the "Refused query options" section ~135-147 (one table row).
  - `CHANGELOG.md` `## Unreleased`.
- Tests:
  - OT `Query/QueryOptionRulesTests.cs`
  - OT `Http/RefusalOrderTests.cs`

**Interfaces:**
- Produces: `private static string? NoDollar(string name)` in `QueryOptionRules`. It returns the D1 message for one of the 15 names (case-insensitive), and null otherwise.
- `Check` applies `NoDollar` to every key, in query-string order, before the function-result tier.

- [ ] **Step 1: Failing rule tests** (QueryOptionRulesTests).
  - New theory `A_system_option_without_its_dollar_is_refused(string method, string relative, string message)` with these rows:
    - `("GET", "Products?top=1", "The query option 'top' needs a '$': system query options are written '$top'.")`
    - `("GET", "Products(1)?TOP=1", "The query option 'TOP' needs a '$': system query options are written '$top'.")`
    - `("GET", "Products/$count?Filter=Id eq 1", "The query option 'Filter' needs a '$': system query options are written '$filter'.")`
    - `("GET", "Products(1)?select=Name&$search=x", …'select'…'$select'.)`: the no-dollar rule wins over the later `$search`.
    - `("GET", "Products(1)?$search=x&select=Name", …'select'…)`: it also wins over an earlier `$`-refusal, because it is a tier before.
    - `("PATCH", "Products(1)?select=Name", …)`
    - `("DELETE", "Products(1)?expand=Category", …)`
    - `("POST", "Touch?filter=1", …)`
    - `("GET", "Total()?filter=true", …)`: a non-composable function.
    - `("GET", "Products(1)/Similar()?top=1", …)`: a composable function.
    - `("GET", "Shelves()?top=1", …)`: a function returning a list of entities.
    - `("POST", "Products?$select=Name&select=Name", …'select'…)`: the first pass beats the write rule.
    - `("GET", "Products?skiptoken=a", …)`, `("GET", "Products?deltatoken=a", …)`, `("GET", "Products?id=1", …)`, `("GET", "Products?index=1", …)`, `("GET", "Products?compute=x", …)`, `("GET", "Products?apply=x", …)`, `("GET", "Products?format=json", …)`, `("GET", "Products?search=x", …)`, `("GET", "Products?orderby=Name", …)`, `("GET", "Products?skip=1", …)`, `("GET", "Products?count=true", …)`. Together these cover all 15 names.
  - Replace the existing acceptance rows:
    - `:46` becomes `"Products?custom=1&topper=1&levels=2"`.
    - `:65` becomes `("POST", "Touch?custom=1")`.
  - Add `"Products?$top=1&@p=1"` to `A_read_takes_the_options_of_its_path`.
  - Run: `dotnet test --project tests/LittleMonkeyGene.OData.Tests --filter-class "*QueryOptionRulesTests"`. Expect FAIL: the new rows return null.
- [ ] **Step 2: Failing HTTP rows** (RefusalOrderTests, next free row letters; extend the class doc's row list). Each asserts status 400 and the exact message via the class's existing error helper:
  - `GET /odata/Products?top=1`
  - `GET /odata/Products(1)?top=1`
  - `PATCH /odata/Products(1)?select=Name` with body `{}` on `ThrowingHostAsync`, as Row J does: 400, not the 404 it answers today, and no callback runs.
  - `GET /odata/$metadata?top=1` → 200 (no refusal), and `GET /odata?top=1` → 200.
  - `GET /odata/Products?$expand=Category(top=1)` → 400 with ODataLib's "Term '(top=1)' is not valid in a $select or $expand expression." This pins that a nested no-dollar option is not taken either.
- [ ] **Step 3: Implement** `NoDollar` and the first pass in `Check`. Use a static `FrozenSet<string>` field (`StringComparer.OrdinalIgnoreCase`) of the 15 names, declared above the methods (StyleCop SA1201); the `$` form in the message is `"$" + name.ToLowerInvariant()`. In the resolver ctor, set `EnableNoDollarQueryOptions = false`, and pin it with a one-line test (`new OperationUriResolver().EnableNoDollarQueryOptions.Should().BeFalse()`) in the resolver's existing test class, or in a new `OperationUriResolverTests` if there is none. Update the `QueryOptionRules` class doc and `Check`'s `<summary>` tier list, which becomes four tiers with this one first.
- [ ] **Step 4: Run** both classes, then the whole OData.Tests project. Expect PASS. Any other existing test that sent a no-dollar name and expected it to be ignored is a D1 change: update its expectation and list it in the report.
- [ ] **Step 5: Docs.**
  - odata.mdx ~96: after "Option names match without regard to case, …", add "A system option without its `$` (`top=1`), which OData 4.01 allows, is refused with `400`; write it `$top`."
  - Add a row to the "Refused query options" table with the request `GET /odata/Products?top=1` and the D1 message.
  - Add one sentence: a host that reads its own query parameter named like a system option (`id`, `format`, `search`, `count`, `index`, …) must rename it.
  - CHANGELOG (OData), marked as a breaking change the way other breaking entries are, and linked like the other entries: "A system query option sent without its `$` (`top=1`, `filter=…`), which was ignored, is now refused with 400 instead of answering as if it weren't there. A host that reads its own query parameter with one of those names must rename it ([issue 55](https://github.com/NocoreNL/little-monkey-gene/issues/55))."
- [ ] **Step 6: Commit** `odata: refuse a system query option without its $ (#55)`.

### Task 2: Pin the deferred test gaps

**Files:**
- Tests:
  - OT `Http/RefusalOrderTests.cs` (rows T, U)
  - OT `Http/SkeletonTests.cs` (~106-133)
  - OT `Http/ODataRequestParserTests.cs` (~201-209)

- [ ] **Step 1: Row T.** Fetch `GET /odata/$metadata` without the option as well, and assert the two bodies are byte-identical (`ReadAsByteArrayAsync`).
- [ ] **Step 2: Row U.** Assert the whole JSON body equals `{"@odata.context":"http://localhost/odata/$metadata","value":[{"name":"Categories","kind":"EntitySet","url":"Categories"},{"name":"Products","kind":"EntitySet","url":"Products"}]}`. Compare as parsed JSON (`JsonNode.DeepEquals`) or as the exact string, whichever the class already does for bodies.
- [ ] **Step 3: `Filters_as_long_as_the_url_allows_answer_without_crashing`.**
  - Give the theory a `tail` and an `expected` message parameter per row, and assert status 400 with that exact message.
  - The `not` rows get a parenthesised tail (`(Id gt 0)`, nested `(Quantity gt 0)`), so they exercise depth and not the bind error; the `and` rows keep their tails. Measured: `not` top level 676 / 4095 chars, nested 672 / 4095, both well under ODataLib's 785 recursion point.
  - Expected messages:
    - the `not` rows: `"The $filter is nested deeper than 32 levels."`;
    - the `and` rows: `"$filter: the expression has more than 200 nodes."`.
  - Keep the "fits in the URL" construction and its existing length assertion (SkeletonTests.cs:121). Rewrite the comment at :106-107 to say what each row answers.
  - If the nested `not` row answers anything other than the depth message, pin what it answers and say why in the report. Do not change src.
  - Rename the test to `Filters_as_long_as_the_url_allows_answer_in_our_words`.
- [ ] **Step 4: Exact parser message.** `.WithMessage("Invalid value 'x' for $top query option found. The $top query option requires a non-negative integer value.")`.
- [ ] **Step 5: Run** the three classes. Expect PASS. Then commit `tests: pin the metadata, service document, long-filter and parser messages (#55)`.

### Task 3: The schema cache, the count contract, the CI total

**Files:**
- Modify:
  - O `Edm/ODataSchema.cs` ~274-313
  - O `Http/CollectionPage.cs` (XML doc)
  - O `Http/CollectionRows.cs` (XML doc of `Count`)
  - `.github/workflows/ci.yml` ~190-199
- Test: OT `EdmModelFactoryTests.cs` (run only; no new test).

- [ ] **Step 1: Cache first.** In `ExposedProperties<T>` and `ExposedNavigations<T>`, check the cache before calling `Entity(set)`; call `Entity(set)` only on a miss. This is safe because only sets for which `Entity` returned non-null are ever added, and the key is the set's reference. Keep the comment true: computed once per set, with racing requests building the same list and one of them kept.
- [ ] **Step 2: No new test.** `BeSameAs` and the unexposed-set case are already pinned (OT `EdmModelFactoryTests.cs:152-180`); the reorder is invisible to tests. Run that class to confirm.
- [ ] **Step 3: The count contract in docs.**
  - `CollectionPage.ReadAsync`'s `<returns>`: "The page, or null when a problem has been written. When `countOnly` is set or the window asks for `$count`, a page's `Count` is set."
  - `CollectionRows.Count`'s doc says the same from its side.
  - At `ReadHandler.cs:280`, add a comment pointing to that contract in place of the bare `!`.
- [ ] **Step 4: CI total.** The new total is 3539 plus the net OData.Tests delta. Cross-check it with one `dotnet test -c Release` from the repo root. Set the comment's total and the floor (total − 10).
- [ ] **Step 5: Commit** `odata: the exposed-property cache is checked first; the count contract is written down; CI total (#55)`.
