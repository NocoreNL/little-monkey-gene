# OData Expand, Plan 3: `$expand` Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The OData adapter answers `$expand` with nested `$select`, `$expand`, `$filter`, `$orderby`, `$top`, `$skip` and `$count` on every GET it serves. Every expanded collection is paged, with a nested `@odata.nextLink` that addresses it by its full path. Hook filters and read authorization reach every level through Core's guarded projection.

**Architecture:** A new `ExpandTranslator` turns ODataLib's `SelectExpandClause` into two trees:
- Core's `EntitySelection`, with the per-level options of plan 1. Core runs it through `ApiQuery<T>.Project`.
- An `ExpandLevel` tree that tells the writer what to write and how to build links.

Reads with `$expand` go through the projection; reads without it keep today's path (spec 2a). `ResourceWriter` writes nested resource infos, counts and links. Limits are checked twice:
- before the query: parser limits, path plus depth, and the worst-case row product;
- after it: the per-response entity cap, which cuts the top-level page short.

On providers without APPLY (SQLite), collections Core cannot limit in SQL are windowed in memory while writing. On SQL Server and PostgreSQL every expanded collection is limited in SQL (a `ROW_NUMBER() OVER(PARTITION BY …)` window, or `APPLY` / `LATERAL` with a row limit), and the tests run that path there. The fallback (task 4) lands before paging (task 5) gives every expanded collection a `Take`, so each task ends green on SQLite too.

**Tech Stack:** .NET 11, ASP.NET Core, Microsoft.OData.Core / Edm 9 (`ODataUriParser`, `SelectExpandClause`, `ODataNestedResourceInfo`, `ODataUriExtensions.BuildUri`), EF Core 11; tests on SQLite in memory by default and on SQL Server and PostgreSQL through Testcontainers (`tests/LittleMonkeyGene.Testing`), xUnit v3 on Microsoft.Testing.Platform, AwesomeAssertions.

**Base:** `main` at `decbc74` (merge of PR #17), with plans 1 and 2 on top.

**Spec:** the vault note *OData Expand Design* (`~/Library/Mobile Documents/iCloud~md~obsidian/Documents/little-monkey-gene-vault/OData Expand Design.md`, approved 2026-12-06): sections "OData: translating the request", "Paging inside an expand", "Writing the response", "Providers without APPLY", "Hooks and the Hook Pipeline row" and "Testing".
- Plan 1 (`docs/superpowers/plans/2026-12-06-odata-expand-1-core.md`) ships the Core surface consumed here.
- Plan 2 (`docs/superpowers/plans/2026-12-06-odata-expand-2-navigation-paths.md`) ships navigation paths of any length.

## Global Constraints

- Branch `feature/odata-expand`, after plans 1 and 2 are on it.
- Warnings are errors, StyleCop applies, and every member of a `src` project has XML documentation. `dotnet build` ends with 0 warnings after every task.
- No reflection on a request path: no `MakeGenericMethod`, `MakeGenericType`, or untyped `Expression.Lambda`. Generic recursion over entity types goes through visitors, as `ODataDescriptorBuilder` and `ReadHandler` do. `build/check-publish-warnings.sh` stays clean on the trimmed and AOT publish of the sample.
- **Every refusal in this plan is `400`** through `ODataRequestException.BadRequest`, as every unsupported option is refused today (spec, "Status of refusals"). Messages start with `$expand:` and name the option, type, property or path.
- Reads **without** `$expand` keep today's code path, SQL and results. The existing OData tests must pass unchanged after every task.
- A row a hook filter hides never appears anywhere: in an expand, in a nested count, behind a nested next link, or in the order of children.
- Defaults (new public properties of `ODataOptions`, validated in `Validate()`):
  - `MaxExpandDepth = 3`
  - `MaxExpandCount = 8`
  - `ExpandPageSize = 20`, used as `min(ExpandPageSize, PageSize)`
  - `MaxExpandRows = 50_000`, which fits 101 × 21 × 21 = 44 541
  - `MaxEntitiesPerResponse = 10_000`, which must be at least `PageSize`
  - `LimitNestedCollectionsInDatabase = null`, meaning off on `Microsoft.EntityFrameworkCore.Sqlite` and on elsewhere
- Consumed from plan 2: `ODataOptions.MaxPathNavigations` (default 4).
- Tests run on SQLite (the default) and must also pass on SQL Server and PostgreSQL:
  - one class: `dotnet test --project tests/LittleMonkeyGene.OData.Tests --filter-class "*<Class>"`, then `LMG_TEST_PROVIDER=sqlserver dotnet test --project tests/LittleMonkeyGene.OData.Tests --filter-class "*<Class>" --max-parallel-test-modules 1`, then the same with `postgres`;
  - all: `build/test-providers.sh all`.
  - One provider run at a time, never two at once. Locally SQL Server is the 2022 image under Rosetta; CI uses 2025. "Run:" lines give the SQLite command; "on all providers" means it three times as above.
- Which path runs where: with `LimitNestedCollectionsInDatabase` at its default, SQLite takes the in-memory fallback for collections `NeedsLateralJoin` reports, and SQL Server and PostgreSQL limit every collection in the database. A test that asserts one path says so in its name and is skipped elsewhere; a test that asserts results only runs on all providers and must give the same body on each.
- Fixtures: `SalesHost` gets its database from `TestDatabase.CreateAsync()` with a shared connection (`db.Use(o, sharedConnection: true)`, as `LedgerHost`), seeds explicit keys and then calls `ResetKeySequencesAsync`. Seeded `DateTimeOffset` values are UTC (Npgsql writes only offset 0).
- Skips: attribute-level only (`[Fact(Skip = SkipReasons.X, SkipUnless = nameof(TestProviders.IsSqlite), SkipType = typeof(TestProviders))]`, or `SkipWhen`), never `Assert.Skip`, with an existing `SkipReasons` constant where one fits (`SqliteNestedLimitBehaviour`, `SqliteLacksApply`, `ServerApplyBehaviour`, `NonUtcOffsetLiteralBug`). A skip for a library bug uses a constant ending in `Bug` that links its GitHub issue (`ProviderHostTests.Bug_skip_reasons_link_an_issue`).
- SQL-text assertions build identifiers with `SqlPatterns.IdentifierPattern`. A limited leaf collection inside a projection is a `ROW_NUMBER() OVER(PARTITION BY …)` window on every provider; a collection with a navigation below it is translated on the servers with `APPLY` / `LATERAL`, where the limit may be `TOP` / `FETCH NEXT` / `LIMIT`. "Limited in SQL" is asserted with `SqlLimits.IsLimitedInSql` from `tests/LittleMonkeyGene.Testing` (plan 1, task 3): a `ROW_NUMBER` window, or `APPLY`/`LATERAL` with `SqlPatterns.LimitClause`.
- Every task ends with the whole suite green on SQLite, SQL Server and PostgreSQL.
- Nested `$filter` literals take the same literal path as top-level ones (`ODataLiterals`), so they share [issue 16](https://github.com/NocoreNL/little-monkey-gene/issues/16): a non-UTC `DateTimeOffset` literal reaches the provider unchanged (PostgreSQL refuses it, SQLite compares text). This plan does not fix it; its test is skipped with `SkipReasons.NonUtcOffsetLiteralBug`.
- Nested ordering uses Core's guarded terms (rank, null rank where the EF model allows null, value; plan 1), so null sorts first ascending and last descending on every provider. Values that are NULL in SQL but not nullable in the model ([issue 18](https://github.com/NocoreNL/little-monkey-gene/issues/18)) cannot be reached by nested `$orderby`, which accepts only a property or a property of a single-valued navigation.
- Commit messages: a lower-case area, a colon, a sentence; "(breaking: …)" where a public type or signature changes.
- `docs/api/` is generated; do not edit it.
- Out of scope: `$levels` and `$expand=*` (refused), `$expand` on write responses (refused), Core changes (plan 1), and fixing issues 16 and 18.

## Review Focus

1. **A next link followed by a client that changes nothing.** Every nested `@odata.nextLink`, followed as given, must return the next page with the same nested options, and the same filters at the same places. The final page must have no link. Pinned in task 5 (`Every_nested_next_link_leads_to_the_next_page_until_the_end`).
2. **A type that is hidden at the root but visible through its parent** (`OrderLine` with `LinesOnlyThroughOrdersFilter`). An expand of `Lines` must show the lines, and their nested next links must work rather than give 404. Pinned in task 5 (`Nested_link_works_for_a_type_hidden_at_the_root`).
3. **Children ordered by a property of a hidden reference** (`Lines($orderby=Item/Name)` where one item is hidden). The order must not depend on the hidden name, and the hidden item is not written. Pinned in task 3 (`Ordering_by_a_hidden_reference_does_not_reveal_it`).
4. **`$select` and `$expand` together** (`$select=Number&$expand=Lines`), which is refused today. It must write only `Id`, `Number` and the expanded `Lines`, with `@odata.etag` still present. Pinned in task 1 (`Select_and_expand_together_write_only_the_selection_and_the_expansion`).
5. **A large result on page 1** (25 orders × 23 allocations against a lowered cap). The response is a short top-level page with a working `@odata.nextLink`, never a 400 and never a truncated nested collection without a link. Pinned in task 6 (`Over_the_entity_cap_the_top_level_page_is_cut_short`).

## File Structure

| File | Change | Responsibility |
|---|---|---|
| `src/LittleMonkeyGene.OData/Http/ODataOptions.cs` | Modify | The six new options and their validation |
| `src/LittleMonkeyGene.OData/Edm/ODataSchema.cs`, `Http/ODataService.cs` | Modify | `ProviderName`, recorded when the schema is built |
| `src/LittleMonkeyGene.OData/Descriptors/ODataEntitySet{T}.cs`, `ODataEntitySet.cs` | Modify | Constructor takes `Expression<Func<T>>? create` (compiled for `Create`); `CreateExpression`; sync `Accept<TResult>` visitor |
| `src/LittleMonkeyGene.OData/Descriptors/ODataDescriptorBuilder.cs` | Modify | Passes `entry.Create` (the expression) instead of `entry.CreateInstance` |
| `src/LittleMonkeyGene.OData/Descriptors/IODataSetVisitor{TResult}.cs`, `IODataNavigationVisitor{TParent,TResult}.cs` | Create | The synchronous generic visitors |
| `src/LittleMonkeyGene.OData/Descriptors/ODataProperty{T}.cs`, `ODataProperty{T,TValue}.cs` | Modify | `Template`, `CanProject`, `GetBoxed`, `OrderingKey<TRoot>` |
| `src/LittleMonkeyGene.OData/Descriptors/ODataNavigation.cs`, `ODataCollection.cs`, `ODataReference.cs` | Modify | Sync `Accept<TResult>` visitor for the child type |
| `src/LittleMonkeyGene.OData/Query/ExpandTree.cs` | Create | `ExpandTree`, `ExpandLevel`, `ExpandBranch`, `WritableProperty` |
| `src/LittleMonkeyGene.OData/Query/ExpandTranslator.cs` | Create | `SelectExpandClause` → `ExpandTree`; refusals |
| `src/LittleMonkeyGene.OData/Query/ExpandCost.cs` | Create | Worst-case row product |
| `src/LittleMonkeyGene.OData/Query/FilterBudget.cs` | Create | Request-wide filter navigation budget |
| `src/LittleMonkeyGene.OData/Query/FilterTranslator.cs`, `OrderByTranslator.cs` | Modify | Nested forms (own range variable, ordering keys) |
| `src/LittleMonkeyGene.OData/Query/ODataQueryOptions.cs` | Modify | `Check` accepts `$expand`; `Selection` rewritten |
| `src/LittleMonkeyGene.OData/Http/ODataRequestHandler.cs` | Modify | Parser settings, nested filter depth |
| `src/LittleMonkeyGene.OData/Http/ReadHandler.cs` | Modify | The `$expand` branch of set, key and end-of-path reads |
| `src/LittleMonkeyGene.OData/Http/ExpandReader.cs` | Create | Projects, caps the page, hands the result to the writer |
| `src/LittleMonkeyGene.OData/Http/ResourceWriter.cs` | Modify | Nested resource infos, counts, links, in-memory windows |
| `src/LittleMonkeyGene.OData/Http/ExpandLinks.cs` | Create | Full-path nested next links |
| `src/LittleMonkeyGene.OData/Http/ODataWindow.cs` | Modify | The root next link keeps `$expand` |
| `src/LittleMonkeyGene.OData/Edm/ODataLog.cs` | Modify | Event 105: whether nested collections are limited in the database |
| `tests/LittleMonkeyGene.OData.Tests/Models/Sales.cs` | Create | Fixture with depth, siblings, hidden types, odd shapes |
| `tests/LittleMonkeyGene.OData.Tests/Http/SalesHost.cs` | Create | Hosts the fixture |
| `tests/LittleMonkeyGene.OData.Tests/Http/Expand*Tests.cs` | Create | Tests per task |
| `tests/LittleMonkeyGene.OData.Tests/Smoke/SmokeScenarios.cs` | Modify | Expand scenarios on the sample |
| `tests/LittleMonkeyGene.OData.Tests/Http/SkeletonTests.cs` | Modify | Validation of the new options, beside the existing option-validation theories |
| `tests/LittleMonkeyGene.OData.Tests/Http/LedgerHost.cs` | Use | Shadow-token ETags under `$expand` (plan 2 gave it `configure`) |
| `tests/LittleMonkeyGene.GraphQL.Tests/Parity/ParityTests.cs` | Modify | `$expand` and nested-selection parity |
| `README.md`, `CHANGELOG.md` | Modify | Docs |
| `.github/workflows/ci.yml`, `docs/real-database-findings.md` | Modify | The new test total (`--minimum-expected-tests`), the new skips and per-provider notes |

---

### Task 1: Expanding navigations, writing them, and `$select` with `$expand`

**Files:**
- Create: `tests/LittleMonkeyGene.OData.Tests/Models/Sales.cs`, `tests/LittleMonkeyGene.OData.Tests/Http/SalesHost.cs`, `tests/LittleMonkeyGene.OData.Tests/Http/ExpandTests.cs`
- Create: `src/LittleMonkeyGene.OData/Query/ExpandTree.cs`, `Query/ExpandTranslator.cs`, `Http/ExpandReader.cs`
- Modify: `Query/ODataQueryOptions.cs`, `Http/ReadHandler.cs`, `Http/ResourceWriter.cs`, `Http/ODataOptions.cs`, the descriptor files listed above

**Interfaces:**
- Consumes (plan 1):
  - `NavigationSelection(string Name, EntitySelection Child)` with its init properties;
  - `ApiQuery<T>.Project(EntitySelection, int? collectionLimit = null)`;
  - `TokenTable.Find(object)`.
- Consumes (plan 2): `ODataReadTarget<T>` (its `Query`, `End`, `Set`, `EdmSet`, `Anchor` and `Navigations`) and `ReadHandler.ReadTargetAsync<TContext, T>(request, target, countOnly)`, the single place a walked path becomes a response. The `$expand` branch goes inside `ReadTargetAsync`, after the existence check of `target.Anchor`, and projects `target.Query` (with `$filter`, `$orderby` and paging applied as today).
- Produces, the fixture (namespace `LittleMonkeyGene.OData.Tests.Models.Sales`; `LittleMonkeyGene.OData.Tests.Models` already has an `Address` in `Suppliers.cs`):
  - **Entities:**
    - `Customer { int Id; string Name; List<Order> Orders; List<Address> Addresses; List<Gizmo> Gizmos; List<Ticket> Tickets }`
    - `Address { int Id; int CustomerId; string City; Customer Customer }`
    - `Order { int Id; int CustomerId; string Number; DateTimeOffset Placed; Guid Version /* IsConcurrencyToken */; Customer Customer; List<OrderLine> Lines }`
    - `OrderLine { int Id; int OrderId; int Quantity; int? ItemId; Order Order; Item? Item; List<Allocation> Allocations }`
    - `Item { int Id; string Name; bool Hidden }`
    - `Allocation { int Id; int OrderLineId; string Warehouse; int Quantity; OrderLine Line }`
    - `Gizmo(string name) { int Id; int CustomerId; string Name }`, with no parameterless constructor
    - `Ticket { int Id; int CustomerId; string Subject; int Revision { get; } }`, where `Revision` is mapped through its backing field
  - **Context:** `SalesContext` with sets for each.
  - **Hooks:**
    - `HiddenItemFilter : IFilter<Item>` (`i => !i.Hidden`)
    - `BerlinAddressFilter : IFilter<Address>` (`a => a.City != "Berlin"`)
    - `EmptyAllocationFilter : IFilter<Allocation>` (`a => a.Quantity > 0`)
    - `LinesOnlyThroughOrdersFilter : IFilter<OrderLine>, IScoped<OrderLine>`, scoped `AtRoot()`, filter `l => false`
  - **Seed (`SalesSeed.Add`):**
    - Customer 1 "Ada" with orders 1–25, numbered `A-01`…`A-25`, `Version` `00000000-0000-0000-0000-0000000000NN`, `Placed` 2026-01-NN 12:00 UTC (offset zero).
    - Order 1 has lines 1 (quantity 3, item 1 "Bolt"), 2 (quantity 5, item 2 "Secret", hidden) and 3 (quantity 7, no item).
    - Line 1 has allocations 1–22 with quantity 1–22, in warehouses `W01`…`W22`, plus allocation 23 with quantity 0.
    - Addresses: 1 Amsterdam, 2 Berlin, 3 Utrecht.
    - Gizmo 1 "g". Ticket 1 "help", revision 2.
    - Customer 2 "Bob" with order 26 (`B-01`, `Placed` 2026-02-01 12:00 UTC), no lines and no addresses.
    - Every key is explicit; `SalesHost` resets the key sequences after the seed.
  - **Descriptors:** `SalesOData.Sets`, written by hand as in `LedgerOData`, with every property and navigation exposed.
- Produces, `SalesHost` (namespace `LittleMonkeyGene.OData.Tests.Http`):
  - `static Task<SalesHost> StartAsync(Action<ODataOptions>? options = null, Action<ApiModelBuilder>? model = null)`;
  - `HttpClient Client`, `IAsyncDisposable`;
  - `IReadOnlyList<CapturedCommand> Commands` with `sealed record CapturedCommand(string Text, IReadOnlyList<(string Name, object? Value)> Parameters)`, snapshots taken by a `DbCommandInterceptor` when each command executes (the command object itself is reused or disposed), and `IReadOnlyList<string> Sql` (their texts);
  - `LogCollector Logs`, the provider `ODataTestHost` already uses (`tests/LittleMonkeyGene.OData.Tests/Http/ODataTestHost.cs`), added to the host's logging;
  - `TestDatabase Database` (for tests that run SQL of their own on its `Connection`) and `string ProviderName` (EF's name of the test provider);
  - built like `LedgerHost`: `TestDatabase.CreateAsync()`, `db.Use(o, sharedConnection: true)`, `EnsureCreatedAsync`, `SalesSeed.Add`, `SaveChangesAsync`, `ResetKeySequencesAsync`, with the four filters registered and every navigation above registered.
- Produces, descriptors:
  - the `ODataEntitySet<T>` constructor takes `Expression<Func<T>>? create` instead of `Func<T>? create`: `Create` (the `Func<T>?` inserts use) is compiled from it, `CreateExpression` keeps its body. `ODataDescriptorBuilder` passes `entry.Create` instead of `entry.CreateInstance`. The hand-written tables (`LedgerOData`, `ShopOData` in `DescriptorTables.cs`, the tables in `FilterTranslatorTests`, `SkeletonTests`, `StartupValidationTests`, and the new `SalesOData`) pass lambdas such as `() => new Account()` and compile unchanged;
  - `ODataEntitySet<T>.CreateExpression : NewExpression?`, the body of `create` when it is a parameterless `new T()`;
  - `ODataProperty<T>.Template : LambdaExpression`;
  - `ODataProperty<T>.CanProject : bool`, true when the template reads a property with a setter on its parameter, as `GraphQLProperty<T,TValue>` decides;
  - `ODataProperty<T>.GetBoxed(object item) : object?`;
  - `ODataEntitySet.Accept<TResult>(IODataSetVisitor<TResult>)` and `ODataNavigation<TParent>.Accept<TResult>(IODataNavigationVisitor<TParent, TResult>)`, synchronous generic visitors, new interfaces beside the existing `IODataSetVisitor` / `IODataNavigationVisitor<TParent>` (whose `AcceptAsync` stays).
- Produces, `ExpandTree.cs` (internal):
  - `sealed record WritableProperty(string Name, Func<object, object?> Get)`
  - `sealed record ExpandLevel(ODataEntitySet Set, IEdmEntitySetBase EdmSet, IReadOnlyList<WritableProperty> Properties, IReadOnlyList<ExpandBranch> Branches, bool Versioned)`
  - `sealed record ExpandBranch(string Name, bool IsCollection, ExpandLevel Child, NavigationSelection Selection, ExpandedNavigationSelectItem Item, int PageSize)`
  - `sealed record ExpandTree(EntitySelection Selection, ExpandLevel Root)`
- Produces, `ExpandTranslator.Translate<T>(ODataSchema schema, ODataOptions options, ODataEntitySet<T> set, IEdmEntitySetBase edmSet, SelectExpandClause clause, bool limitInDatabase, FilterBudget budget) : ExpandTree`. Task 1 fills in members, tokens and navigations without options. Tasks 2–5 extend it.
- Produces, `ExpandReader`:
  - `Task WriteCollectionAsync<TContext, T>(ODataRequest<TContext> request, ExpandTree tree, ApiQuery<T> filtered, ApiQuery<T> ordered)`
  - `Task WriteSingleAsync<TContext, T>(ODataRequest<TContext> request, ExpandTree tree, ApiQuery<T> query, Func<Task> notFound)`
- Produces, `ResourceWriter`:
  - `WriteExpandedFeedAsync(HttpContext http, ODataSchema schema, ODataUri uri, ExpandLevel root, IReadOnlyList<object> items, long? count, Uri? nextLink, ExpandLinks? links)`
  - `WriteExpandedEntityAsync(HttpContext http, ODataSchema schema, ODataUri uri, ExpandLevel root, object item, ExpandLinks? links)`
  - `links` is null until task 5.

- [ ] **Step 1: Write the failing tests** in `ExpandTests` against `SalesHost`:
  - `Expand_writes_a_collection_inline`: `GET /odata/Customers(1)?$expand=Addresses`. `Addresses` holds cities `Amsterdam` and `Utrecht` in key order. Berlin is hidden.
  - `Expand_writes_a_reference_and_null_for_a_hidden_one`: `GET /odata/Orders(1)/Lines?$expand=Item` (plan 2 path). Line 1 has `Item.Name == "Bolt"`; lines 2 and 3 have `"Item": null`.
  - `Expand_two_levels`: `GET /odata/Orders(1)?$expand=Lines($expand=Allocations)`. Line 1 has allocations with quantities 1–22 in key order (nothing is paged yet; task 5 changes this to 1–20 and a link); allocation 23 (quantity 0) is never present.
  - `Select_and_expand_together_write_only_the_selection_and_the_expansion`: `GET /odata/Orders(1)?$select=Number&$expand=Lines`. The properties are exactly `@odata.context`, `@odata.etag`, `Id`, `Number` and `Lines`, and `ETag` equals the plain read's.
  - `Expanded_entities_carry_etags`: `GET /odata/Customers(1)?$expand=Orders`. Every element of `Orders` has `@odata.etag`, and order 1's equals the `ETag` header of `GET /odata/Orders(1)` (a CLR token).
  - `Expanded_entities_carry_etags_from_shadow_tokens`: against `LedgerHost` (plan 2), `GET /odata/Accounts(1)?$expand=Postings`. Each posting has `@odata.etag` equal to the `ETag` header of `GET /odata/Postings({id})` (Posting's shadow `Stamp` token).
  - `Context_url_reflects_the_expansion`: `@odata.context` of `GET /odata/Customers?$expand=Addresses` ends with `$metadata#Customers(Addresses())`.
  - `Navigation_named_in_select_without_expand_writes_nothing`: `GET /odata/Orders(1)?$select=Number,Lines` gives `200` with no `Lines` property.
  - `Reads_without_expand_are_unchanged`: `GET /odata/Orders?$select=Number` runs the same SQL as before. `Sql` holds no `ROW_NUMBER` and the column list contains `SqlPatterns.IdentifierPattern("Version")` and `SqlPatterns.IdentifierPattern("Placed")`, the whole entity.
  - Every test in this class runs on all providers.
- [ ] **Step 2: Run them.** `dotnet test --project tests/LittleMonkeyGene.OData.Tests --filter-class "*ExpandTests"`. Expected: compile errors until the fixture exists, then `400 The query option '$expand' is not supported.`
- [ ] **Step 3: Implement.**
  - `ODataQueryOptions.Check` accepts `$expand` wherever `$select` is accepted, and refuses it on `$count` paths with `"The query option '$expand' does not apply to $count."`.
  - `Selection` skips `ExpandedNavigationSelectItem`, and a `PathSelectItem` whose segment is a `NavigationPropertySegment`.
  - `ReadHandler.ReadTargetAsync` (plan 2; it serves sets, keys and every path) branches to `ExpandReader` when `request.Parser.ParseSelectAndExpand()` has any `ExpandedNavigationSelectItem`.
  - `ExpandReader` projects with `Project(tree.Selection)` and reads `page.Take(size + 1)` exactly as `WriteCollectionAsync` does.
  - The writer emits `ODataNestedResourceInfo { Name, IsCollection }`, then a resource set or a resource, or `null` for a reference. ETags come from `TokenTable.Find`, as `ODataRows` versioned reads do.
- [ ] **Step 4: Run the tests.** The class above on all providers, then `dotnet test --project tests/LittleMonkeyGene.OData.Tests` on all providers. Expected: PASS everywhere, and existing tests unchanged.
- [ ] **Step 5: Commit.** `odata: $expand of navigations through Core's guarded projection, with $select at every level and ETags on expanded entities`.

### Task 2: Refusals and request limits

**Files:**
- Create: `tests/LittleMonkeyGene.OData.Tests/Http/ExpandRefusalTests.cs`, `src/LittleMonkeyGene.OData/Query/FilterBudget.cs`
- Modify: `Query/ExpandTranslator.cs`, `Http/ODataRequestHandler.cs`, `Http/ODataOptions.cs`, `Query/FilterTranslator.cs`, `Http/ReadHandler.cs`, `tests/LittleMonkeyGene.OData.Tests/Http/SkeletonTests.cs`. (`InsertHandler`, `UpdateHandler` and `DeleteHandler` already call `ODataQueryOptions.RefuseAll`; this task only pins that for `$expand`.)

**Interfaces:**
- Produces:
  - `ODataOptions.MaxExpandDepth` (3) and `ODataOptions.MaxExpandCount` (8);
  - `sealed class FilterBudget(int maxNavigations)` with `void Spend(int navigations)`, which throws `400 "$filter: the request uses more than {max} navigations across all its filters."` when the total exceeds the limit;
  - `FilterTranslator.Translate<T>(FilterClause filter, ODataEntitySet<T> set, ODataSchema schema, int maxNodeCount, FilterBudget budget, bool nested)`; the existing overloads forward with a new budget and `nested: false`;
  - `ODataRequest<TContext>.Filters : FilterBudget`, one per request, from `MaxFilterNavigationCount`.

- [ ] **Step 0: Spike `$it` in a nested filter.** In a scratch test, parse `Orders(1)?$expand=Lines($filter=$it/Number eq 'A-01')` and `…($filter=$this/Quantity gt 1)` with the request handler's parser settings and record how ODataLib 9 binds each (which `RangeVariable`, or a parse error). Fix the expected message of `Outer_it_in_nested_filter_is_refused` from that: if ODataLib itself refuses `$it/Number` (`Number` is not a property of `OrderLine` if `$it` binds to the line), the test pins ODataLib's `400` for it, and uses `$it/Id eq 1` (a property both types have) for the case our own check must refuse with `"$it"`. Delete the scratch test.
- [ ] **Step 1: Write the failing tests** in `ExpandRefusalTests`. Each expects `400` and a message containing the quoted text:
  - `Levels_is_refused`: `?$expand=Lines($levels=2)` → `"$levels"`.
  - `Star_is_refused`: `?$expand=*` → `"$expand=*"`.
  - `Ref_is_refused`: `?$expand=Lines/$ref` → `"$ref"`.
  - `Count_segment_in_expand_is_refused`: `?$expand=Lines/$count` → `"/$count"`.
  - `Type_cast_in_expand_path_is_refused`: `Orders(1)?$expand=Lines/LittleMonkeyGene.OData.Tests.Models.Sales.OrderLine` (a cast to the navigation's own type, which ODataLib parses) → `"type cast"`. If the step 0 spike shows ODataLib refuses it itself, pin that `400` instead.
  - `Nested_search_compute_and_apply_are_refused`: one case each → the option name.
  - `Outer_it_in_nested_filter_is_refused`: `Orders(1)?$expand=Lines($filter=$it/Number eq 'A-01')` → `"$it"`. The same filter written with `$this/Quantity gt 1` is `200`.
  - `Type_without_constructor_is_refused`: `Customers(1)?$expand=Gizmos` → `"Gizmo"`. `GET /odata/Customers(1)/Gizmos` without `$expand` is still `200`.
  - `Property_without_setter_is_refused`: `Customers(1)?$expand=Tickets` → `"Ticket.Revision"`. `Customers(1)?$expand=Tickets($select=Subject)` is `200`.
  - `Too_deep_is_refused`: `Customers?$expand=Orders($expand=Lines($expand=Allocations($expand=Line)))` → the message names the path `"Orders/Lines/Allocations/Line"` and `"3"`. Our own check (`EntitySelection.PathDeeperThan`) gives it, not the parser, whose limit is one above.
  - `Too_many_expansions_are_refused`: with `MaxExpandCount = 2`, `Customers?$expand=Orders($expand=Lines),Addresses` (three expansions, all projectable, so the projectability check cannot fire first) → `"MaxExpandCount"` and `"2"`, from our own count over the tree.
  - `Path_plus_depth_over_the_limit_is_refused`: `Customers(1)/Orders(1)/Lines?$expand=Allocations($expand=Line($expand=Item))`, which is 2 + 3 > 4 → `"MaxPathNavigations"`.
  - `Nested_filter_depth_is_limited`: a nested `$filter` 33 levels deep → `"deeper than 32"`.
  - `Filter_navigations_are_counted_across_the_request`: with `MaxFilterNavigationCount = 2`, a root `$filter` with one navigation plus two nested filters with one each → `"across all its filters"`.
  - `Expand_on_a_write_response_is_refused`: `POST /odata/Addresses?$expand=Customer` → `"not supported on POST"` (the existing `RefuseAll` message).
  - `Expand_on_count_path_is_refused`: `GET /odata/Orders/$count?$expand=Lines`.
  - In `SkeletonTests`, beside `Invalid_page_size_is_refused_when_mapping` and `Invalid_body_size_limit_is_refused_when_mapping`: `Invalid_expand_options_are_refused_when_mapping`, a theory with `ODataTestHost.StartAsync(configure: …)`. Zero `MaxExpandDepth`, zero `MaxExpandCount`, zero `ExpandPageSize`, zero `MaxExpandRows`, and a `MaxEntitiesPerResponse` below `PageSize` each throw `ArgumentOutOfRangeException`.
  - All of these run on all providers; refusals happen before any SQL.
- [ ] **Step 2: Run them.** `--filter-class "*ExpandRefusalTests"`. Expected: several succeed with `200`, or fail with the wrong message.
- [ ] **Step 3: Implement.**
  - `ODataRequestHandler` creates the parser with `Settings.MaximumExpansionDepth = MaxExpandDepth + 1` and `MaximumExpansionCount = MaxExpandCount + 1`: a backstop that stops absurd requests early, while our own checks (depth with `EntitySelection.PathDeeperThan`, count over the translated tree) fire first for anything one over the limit and name the path or option, as the spec asks.
  - Nested filter depth: a nested `FilterOption` is already bound (there is no text to re-parse), so measure the depth on its `FilterClause.Expression` tree (a `QueryNode` walk counting nesting levels as the top-level check counts them) and refuse with the same message as the top-level check, `"The $filter is nested deeper than {MaxFilterDepth} levels."`.
  - The nested translator refuses any range-variable reference that is not the clause's own `RangeVariable` or a lambda variable.
  - The path-plus-depth rule: `target.Navigations` (plan 2) + `EntitySelection.Depth` ≤ `MaxPathNavigations`.
  - Projectability is checked per level from `CreateExpression` and `CanProject`.
- [ ] **Step 4: Run the tests.** The class and `*SkeletonTests` on all providers, then the whole OData test project. Expected: PASS.
- [ ] **Step 5: Commit.** `odata: $expand refusals and limits — depth, count, path plus depth, nested filter depth, a request-wide filter navigation budget`.

### Task 3: Nested `$filter`, `$orderby`, `$top`, `$skip` and `$count`

**Files:**
- Create: `tests/LittleMonkeyGene.OData.Tests/Http/ExpandOptionsTests.cs`
- Modify: `Query/ExpandTranslator.cs`, `Query/OrderByTranslator.cs`, `Http/ResourceWriter.cs`

**Interfaces:**
- Consumes (plan 1):
  - `NavigationSelection.Filter`, `.Ordering`, `.Skip`, `.Take` and `.Count`;
  - `NavigationOrdering(LambdaExpression Key, bool Descending)`;
  - `CountTable.Find(object entity, string navigation) : int?`.
- Produces:
  - `OrderByTranslator.Keys<T>(ODataSchema schema, ODataEntitySet<T> set, OrderByClause clause) : IReadOnlyList<NavigationOrdering>`. It accepts the same two shapes as `Apply` (a property, or a property of a single-valued navigation), with the same messages.
  - Each key comes from a new typed member beside `ODataProperty<T>.Order<TRoot>`: `internal abstract NavigationOrdering OrderingKey<TRoot>(LambdaExpression path, bool descending)` on `ODataProperty<T>`, implemented in `ODataProperty<T, TValue>` as `Expression.Lambda<Func<TRoot, TValue>>(Access(path.Body), path.Parameters)`, with the same path check as `Order<TRoot>`. `path` is `x => x` for a property of the child, or the reference's `ReferencePath` for a property of a single-valued navigation. No untyped `Expression.Lambda`.
  - The nested `Take` that task 3 sets is `Top` alone; task 5 replaces it with the page.

- [ ] **Step 1: Write the failing tests** in `ExpandOptionsTests`:
  - `Nested_filter_combines_with_hook_filters`: `Customers(1)?$expand=Addresses($filter=City ne 'Utrecht')` gives only `Amsterdam`; Berlin stays hidden.
  - `Nested_filter_with_any_is_guarded`: `Orders(1)?$expand=Lines($filter=Allocations/any(a: a/Quantity eq 0))` gives no lines, because allocation 23 is hidden inside the predicate too.
  - `Nested_orderby_and_top`: `Customers(1)?$expand=Orders($orderby=Number desc;$top=3)` gives `A-25`, `A-24`, `A-23`.
  - `Nested_skip`: `Customers(1)?$expand=Orders($orderby=Number;$skip=22)` gives `A-23`, `A-24`, `A-25`.
  - `Ordering_by_a_hidden_reference_does_not_reveal_it`: `Orders(1)?$expand=Lines($orderby=Item/Name desc;$expand=Item)` gives line ids `[1, 3, 2]`: line 2, whose item ("Secret") is hidden, ranks last in both directions (the rank is always ascending), and line 2's `Item` is null. Unguarded, "Secret" would put line 2 first. Line 3 has no item, which is missing, not hidden: it stays in the first rank and its null sorts by the null rank, last descending. With `asc` the order is `[3, 1, 2]` (null first ascending). Both orders are the same on every provider, PostgreSQL included.
  - `Nested_filter_on_a_utc_date_time_offset`: `Customers(1)?$expand=Orders($filter=Placed eq 2026-01-03T12:00:00Z)` gives only `A-03`. Runs on all providers.
  - `Nested_filter_accepts_a_non_utc_offset`: `[Fact(Skip = SkipReasons.NonUtcOffsetLiteralBug, SkipUnless = nameof(TestProviders.IsSqlServer), SkipType = typeof(TestProviders))]`, as GraphQL's `ScalarTests.Where_on_when_accepts_a_non_utc_offset`. `Customers(1)?$expand=Orders($filter=Placed eq 2026-01-03T13:00:00%2B01:00)` (the same instant) gives only `A-03`. It runs on SQL Server only until issue 16 is decided; add this test's name to issue 16 as a second failing test (OData nested `$filter`), and no new skip reason.
  - `Nested_count_ignores_paging_but_not_filters`: `Customers(1)?$expand=Addresses($count=true;$top=1)` gives `Addresses@odata.count == 2` and one element.
  - `Nested_count_on_an_empty_collection_is_zero`: `Customers(2)?$expand=Addresses($count=true)` gives `0` and `[]`.
  - All but the non-UTC test run on all providers.
- [ ] **Step 2: Run them.** `--filter-class "*ExpandOptionsTests"`. Expected: options ignored or refused.
- [ ] **Step 3: Implement.** Use `FilterTranslator.Translate(…, request.Filters, nested: true)` with the child set, and `OrderByTranslator.Keys`. `$top` and `$skip` map to `Take` and `Skip`, and `$count` to `Count`. The writer sets `ODataResourceSet.Count` from `CountTable.Find(parent, branch.Name)`. `$filter`, `$orderby`, `$top`, `$skip` and `$count` on a reference navigation are refused with `"$expand: '{name}' is a single entity; nested $filter, $orderby, $top, $skip and $count apply to collections."`.
- [ ] **Step 4: Run the tests.** The class on all providers (the non-UTC test reported skipped on SQLite and PostgreSQL, passing on SQL Server), then the whole OData test project. Expected: PASS.
- [ ] **Step 5: Commit.** `odata: nested $filter, $orderby, $top, $skip and $count inside $expand, guarded like their top-level forms`.

### Task 4: Providers without APPLY

Lands before paging: from task 5 on every expanded collection has a `Take`, and on SQLite a limited collection with a navigation below it does not translate. With the fallback in place first, every task ends green on SQLite.

**Files:**
- Create: `tests/LittleMonkeyGene.OData.Tests/Http/ExpandProviderTests.cs`
- Modify: `Http/ODataOptions.cs`, `Edm/ODataSchema.cs`, `Http/ODataService.cs`, `Edm/ODataLog.cs`, `Query/ExpandTranslator.cs`, `Http/ResourceWriter.cs`

**Interfaces:**
- Consumes (plan 1):
  - `ProjectionBuilder.NeedsLateralJoin(NavigationSelection) : bool` (true only for a navigation with its own `Skip`/`Take`);
  - `NavigationSelection.LimitInDatabase`. When this is false, Core applies the filter and ordering in SQL (and orders by key when `Skip` or `Take` is set), but not `Skip`/`Take`.
- Produces:
  - `ODataOptions.LimitNestedCollectionsInDatabase : bool?`;
  - `ODataSchema.ProviderName : string?`, set by `ODataService` from `context.Database.ProviderName` when it builds the schema;
  - `ODataLog.NestedCollectionsLimited(ILogger, bool limited, string provider, string option)`, event 105, Information: `"OData: expanded collections limited in the database: {Limited} (provider {Provider}, LimitNestedCollectionsInDatabase {Option})"`, logged once per `MapOData` when its schema is first used.
  - In `ExpandTranslator`, `LimitInDatabase = limitInDatabase || !NeedsLateralJoin(navigation)`, where `limitInDatabase = options.LimitNestedCollectionsInDatabase ?? ProviderName != "Microsoft.EntityFrameworkCore.Sqlite"`. When it is false, `Take` and `Skip` are still set (Core ignores them), and the writer windows the list in memory: skip, then take `Take`. (Task 5 makes `Take` the page plus one; the window follows.)

- [ ] **Step 1: Write the failing tests** in `ExpandProviderTests`. Each says which path it checks. "Deep shape" is `Customers(1)?$expand=Orders($top=20;$expand=Lines($top=20;$expand=Allocations($top=20)))`, in which `Orders` and `Lines` are limited and have a navigation below them.
  - `Limited_collections_with_a_navigation_below_work_on_every_provider` (no skip): the deep shape gives `200`, 20 orders, and line 1 with allocations of quantities 1–20. On SQLite this is the in-memory fallback, on the servers the in-database path.
  - `On_sqlite_collections_with_a_navigation_below_are_windowed_in_memory`: `[Fact(Skip = SkipReasons.SqliteNestedLimitBehaviour, SkipUnless = nameof(TestProviders.IsSqlite), SkipType = typeof(TestProviders))]`. For the deep shape at the default option, the one projection command has a `ROW_NUMBER() OVER(PARTITION BY` window only for `Allocations` (the leaf), none over `SqlPatterns.IdentifierPattern("Orders")` or `"OrderLines"`.
  - `Forced_on_sqlite_a_navigation_below_an_expanded_collection_fails`: SQLite only, `SkipReasons.SqliteLacksApply`. With `LimitNestedCollectionsInDatabase = true` the deep shape answers `500` (EF's `APPLY` error), pinned so a provider change shows up, as GraphQL's `NestingTests.Forced_on_SQLite_a_navigation_below_a_nested_list_answers_INTERNAL`.
  - `On_servers_expanded_collections_are_limited_in_the_database_by_default`: `[Fact(Skip = SkipReasons.ServerApplyBehaviour, SkipUnless = nameof(TestProviders.IsServer), SkipType = typeof(TestProviders))]`. For the deep shape at the default option, the projection command is limited in SQL for each of `Orders`, `OrderLines` and `Allocations` (a `ROW_NUMBER` window, or `APPLY`/`LATERAL` with the provider's limit clause; see Global Constraints), and the body equals the body with `LimitNestedCollectionsInDatabase = false` (the in-memory window held to the SQL one on the same provider).
  - `On_servers_the_in_memory_window_matches_the_sql_window`: `[Fact(Skip = SkipReasons.ServerApplyBehaviour, SkipUnless = nameof(TestProviders.IsServer), SkipType = typeof(TestProviders))]` (the constant is on `main`). `Customers(1)?$expand=Orders($orderby=Number desc;$skip=2;$top=5;$expand=Lines)`, a limited collection with a navigation below it, so `NeedsLateralJoin` is true and the option decides the path: the body with `LimitNestedCollectionsInDatabase = false` (in memory) equals the body with `true` (in SQL). A leaf collection would not do: it is always limited in SQL, whatever the option. On SQLite only the in-memory path exists for this shape, so the test is server-only.
  - `Leaf_collections_are_limited_in_sql_on_every_provider` (no skip): for `Customers(1)?$expand=Orders($top=5)`, `Sql` contains `ROW_NUMBER() OVER(PARTITION BY`, SQLite included.
  - `Limiting_is_logged_once` (no skip): `host.Logs` holds one event 105, with `Limited = False` and provider `Microsoft.EntityFrameworkCore.Sqlite` on SQLite, and `Limited = True` with the host's `ProviderName` on the servers.
- [ ] **Step 2: Run them.** `--filter-class "*ExpandProviderTests"` on all providers. Expected: on SQLite the deep-shape test fails with EF's `APPLY` translation error (500); on the servers the option and event tests fail (no option, no event) and the rest may already pass.
- [ ] **Step 3: Implement** as in Interfaces.
- [ ] **Step 4: Run the tests.** The class on all providers, then the whole OData test project on all providers. Expected: PASS everywhere; the SQLite-only tests reported skipped on the servers and the server test skipped on SQLite.
- [ ] **Step 5: Commit.** `odata: limit expanded collections in memory where the provider cannot limit them in SQL (LimitNestedCollectionsInDatabase)`.

### Task 5: Paging expanded collections, with full-path next links

**Files:**
- Create: `tests/LittleMonkeyGene.OData.Tests/Http/ExpandPagingTests.cs`, `src/LittleMonkeyGene.OData/Http/ExpandLinks.cs`
- Modify: `Query/ExpandTranslator.cs`, `Http/ResourceWriter.cs`, `Http/ODataWindow.cs`, `Http/ExpandReader.cs`, `Http/ODataOptions.cs`, `tests/LittleMonkeyGene.OData.Tests/Http/ExpandTests.cs` (`Expand_two_levels`)

**Interfaces:**
- Consumes: task 4's fallback, so a paged collection with a navigation below it works on SQLite.
- Produces:
  - `ODataOptions.ExpandPageSize` (20).
  - `ExpandBranch.PageSize = min(min(ExpandPageSize, PageSize), $top ?? ∞)`. The nested `Take` becomes `PageSize + 1` on every expanded collection; the writer writes `PageSize` items, and emits a link when it read more and `$top` does not stop there, the rule `WriteCollectionAsync` uses.
  - `sealed class ExpandLinks(HttpRequest request, Uri serviceRoot, string requestPath, bool requestIsCollection)`. `requestPath` is the request's resource path as the client wrote it (`Customers(1)/Orders`, `Orders(1)`, `Orders`).
  - `string KeySegment(IEdmEntityType type, object entity)`: the parenthesised key of `entity` as a path segment suffix (`(1)`, `(OrderNo=1,LineNo=2)`), written as described below. The writer uses it for every key it puts in `segments`.
  - `Uri Next(IReadOnlyList<string> segments, ExpandBranch branch, int skip, int written)`. The writer keeps `segments` while it recurses: for the top-level entity, `({key})` appended to the request path only when `requestIsCollection` (a key read or reference read already addresses the entity); then, per hop from that entity to the parent, the navigation name, followed by `({key})` only for a collection hop (a reference hop has no key). The link is `{root}{requestPath}{segments…}/{branch.Name}?{options}`.
  - Keys are written as OData literals by ODataLib: either `ODataUriUtils.ConvertToUriLiteral(value, ODataVersion.V4)` per key property, with a composite key written `Name1=value1,Name2=value2`; or the whole link built through `ODataUri.Path` with `KeySegment`s and `BuildUri(ODataUrlKeyDelimiter.Parentheses)`. Not `KeyText`, which formats for messages.
  - The options are the branch's nested `$filter`, `$orderby`, `$select`, `$expand` and `$count` written back as top-level options, plus `$skip = skip + written` and `$top = top - written` when `$top` was given. They are written back with ODataLib (`new ODataUri { SelectAndExpand = item.SelectAndExpand, Filter = item.FilterOption, OrderBy = item.OrderByOption, … }.BuildUri(ODataUrlKeyDelimiter.Parentheses)`) and its query string taken. If a nested clause does not round-trip (the follow-every-link test below fails), fall back to slicing the original `$expand` text at the parser's option boundaries, kept inside `ExpandLinks`.
  - A link longer than `MaxUrlLength`, measured as requests are (`GetEncodedPathAndQuery()` length: path plus query), → `400 "$expand: a next link for '{path}' would be longer than {MaxUrlLength} characters; narrow the $expand."`.
  - `ODataWindow.NextLink` carries `$expand` verbatim, after `$select`.

- [ ] **Step 1: Write the failing tests** in `ExpandPagingTests`:
  - `Expanded_collection_is_paged`: `Customers(1)?$expand=Orders` (a key read: no key added) gives 20 orders, and `Orders@odata.nextLink` ends with `/odata/Customers(1)/Orders?$skip=20`.
  - `Nested_link_carries_the_nested_options`: `Customers(1)?$expand=Orders($filter=startswith(Number,'A');$orderby=Number desc;$select=Number;$expand=Lines;$count=true)`. Following the link gives 5 orders, `A-05` down to `A-01`, each with `Lines` expanded, `@odata.count == 25`, and no further link.
  - `Every_nested_next_link_leads_to_the_next_page_until_the_end`: starting from `Orders(1)?$expand=Lines($expand=Allocations)`, follow every nested link found in any response, transitively. The union of allocations read is exactly quantities 1–22 with none twice, and the last page has no link.
  - `Nested_link_uses_the_full_path`: from `Orders?$expand=Lines($expand=Allocations)` (a collection request: the order's key is added), line 1's allocations link starts with `/odata/Orders(1)/Lines(1)/Allocations?`.
  - `Nested_link_under_a_navigation_path`: with `ExpandPageSize = 2`, `GET /odata/Customers(1)/Orders?$expand=Lines`: order 1's `Lines@odata.nextLink` starts with `/odata/Customers(1)/Orders(1)/Lines?` and ends with `$skip=2`; following it gives line 3.
  - `Nested_link_after_a_reference_has_no_key_for_it`: with `ExpandPageSize = 2`, `GET /odata/Orders(1)/Lines?$expand=Order($expand=Lines)`: in line 1's `Order`, `Lines@odata.nextLink` starts with `/odata/Orders(1)/Lines(1)/Order/Lines?` (no key after `Order`); following it gives line 3.
  - `Composite_keys_are_written_as_name_value_pairs`: no fixture expands a composite-key entity past a page (the sample's `StockLevel` has one, but the sample's options cannot be changed), so this calls `ExpandLinks.KeySegment` directly: for the OData Ledger's `LineItem` (key `OrderNo`, `LineNo`) with `OrderNo = 1, LineNo = 2` it returns `(OrderNo=1,LineNo=2)`, and for a single string key it returns the value quoted as ODataLib quotes it (`('O''Brien')`).
  - `Nested_link_works_for_a_type_hidden_at_the_root`: `GET /odata/OrderLines` is empty, while following line 1's allocations link from `Orders(1)?$expand=Lines($expand=Allocations)` gives `200` with allocations 21 and 22.
  - `Nested_top_stops_the_link`: `Customers(1)?$expand=Orders($top=20)` has no `Orders@odata.nextLink`. `$top=21` has one ending `$skip=20&$top=1`.
  - `Expand_page_size_is_capped_by_page_size`: with `PageSize = 10`, `Customers(1)?$expand=Orders` gives 10 orders.
  - `Root_next_link_keeps_expand`: `GET /odata/Orders?$expand=Lines` with `PageSize = 10` has an `@odata.nextLink` containing `$expand=Lines`, and following it returns orders 11–20 with `Lines` present.
  - `Too_long_a_next_link_is_refused`: a shape whose link is longer than its request, `Customers?$expand=Orders($filter=Number ne 'xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx';$orderby=Number;$select=Number)` (the link adds `(1)/Orders` and `$skip`). The test first reads it with the default limit and takes the link; it computes the request's length and the link's length as path plus query, asserts the link is longer, then sets `MaxUrlLength` between the two and expects `400` mentioning `"longer than {limit}"`. If the link is not longer for this shape, use two levels (`Orders?$expand=Lines($expand=Allocations($filter=…))`), whose link adds two keys.
  - In `ExpandTests`, `Expand_two_levels` now expects allocations 1–20 and an `Allocations@odata.nextLink` on line 1.
  - All run on all providers, without skips: on SQLite the collections with an expansion below them are windowed in memory (task 4), on the servers limited in SQL, and the links and bodies are the same.
- [ ] **Step 2: Run them.** `--filter-class "*ExpandPagingTests"`. Expected: no links, and collections not paged.
- [ ] **Step 3: Implement** as in Interfaces.
- [ ] **Step 4: Run the tests.** The class and `*ExpandTests` on all providers, then the whole suite on all providers (`build/test-providers.sh all`). Expected: PASS everywhere.
- [ ] **Step 5: Commit.** `odata: page expanded collections with full-path nested next links, and keep $expand in the top-level next link`.

### Task 6: The worst-case check and the entity cap

**Files:**
- Create: `tests/LittleMonkeyGene.OData.Tests/Http/ExpandCapTests.cs`, `src/LittleMonkeyGene.OData/Query/ExpandCost.cs`
- Modify: `Http/ODataOptions.cs`, `Http/ExpandReader.cs`

**Interfaces:**
- Produces:
  - `ODataOptions.MaxExpandRows` (50 000) and `ODataOptions.MaxEntitiesPerResponse` (10 000).
  - `ExpandCost.WorstCase(ExpandTree tree, int rootTake) : long`. `rootTake` is the top-level page size + 1 for a collection read, and 1 for a key read or a reference read (one entity). For a level, the result is the product over its collection branches of `(Take + 1) × WorstCase(child)`, where `Take` is `PageSize`. References count as 1, and the root multiplies by `rootTake`. Use checked arithmetic, saturating at `long.MaxValue`.
  - `ExpandReader` refuses before the query when `WorstCase > MaxExpandRows`: `400 "$expand: this request could read up to {n} rows, more than MaxExpandRows ({max}); use a smaller $top or a narrower $expand."`.
  - After the query, `ExpandReader` counts the entities written per top-level item (itself + its written subtree). It writes items while the running total stays ≤ `MaxEntitiesPerResponse`, and sets the top-level next link at the first item that does not fit (with `$skip` advanced by the items written). When the first item alone does not fit: `400 "$expand: one {Set} with its expansions is more than MaxEntitiesPerResponse ({max}) entities; use a smaller nested $top or a narrower $expand."`. The extra row read to detect more pages is never counted.

- [ ] **Step 1: Write the failing tests** in `ExpandCapTests`:
  - `Worst_case_multiplies_sibling_collections`: `ExpandCost.WorstCase` of `Customers?$expand=Orders,Addresses` at the defaults is `101 × 21 × 21 = 44 541`.
  - `Worst_case_of_a_key_read_starts_at_one`: task 4's deep shape on `Customers(1)` is `1 × 21 × 21 × 21 = 9 261`, under the default `MaxExpandRows`, so tasks 4 and 5's tests stay green.
  - `Two_sibling_collections_return_the_product_of_rows`: run `Customers(1)?$expand=Orders,Addresses`, take the projection's command from `Sql` (the interceptor keeps its parameter names and values too), and execute it again on `host.Database.Connection` with a command created there and the captured parameters copied by name, so it works with each provider's parameter syntax. The rows returned equal 21 × 2 = 42 (orders read, page + 1, × visible addresses), which documents the multiplication the check guards against. Both collections are leaves, so they are limited in SQL on every provider and the count is the same everywhere.
  - `Shape_over_the_worst_case_is_refused`: with `MaxExpandRows = 1_000`, `Customers?$expand=Orders,Addresses` gives `400` naming `MaxExpandRows`.
  - `Over_the_entity_cap_the_top_level_page_is_cut_short`: with `PageSize = 25` and `MaxEntitiesPerResponse = 25` (the cap must be at least `PageSize`), `Customers?$expand=Orders($expand=Lines)` gives one customer (Ada: 1 + 20 orders + 3 lines = 24; Bob would make 26) and an `@odata.nextLink` with `$skip=1`. Following it gives Bob.
  - `One_entity_over_the_cap_is_refused`: with `MaxEntitiesPerResponse = 10` (and `PageSize = 10`), the same request gives `400` naming `MaxEntitiesPerResponse`.
  - All run on all providers, without skips: on SQLite `Orders($expand=Lines)` is windowed in memory (task 4), on the servers limited in SQL, and the cut and the refusal must be the same.
- [ ] **Step 2: Run them.** `--filter-class "*ExpandCapTests"`. Expected: no refusal, no cut.
- [ ] **Step 3: Implement** as in Interfaces.
- [ ] **Step 4: Run the tests.** The class on all providers, then the whole OData test project. Expected: PASS.
- [ ] **Step 5: Commit.** `odata: refuse $expand shapes over MaxExpandRows before the query, and cut the top-level page at MaxEntitiesPerResponse`.

### Task 7: Filter coverage, parity, smoke and docs

**Files:**
- Create: `tests/LittleMonkeyGene.OData.Tests/Http/ExpandCoverageTests.cs`
- Modify: `tests/LittleMonkeyGene.OData.Tests/Smoke/SmokeScenarios.cs`, `README.md`, `CHANGELOG.md`, and the vault notes *Hook Pipeline Design* and *OData Adapter Design*
- Modify: `.github/workflows/ci.yml` (`--minimum-expected-tests` of the `test-provider` job and its comment), `docs/real-database-findings.md`
- Modify: `tests/LittleMonkeyGene.GraphQL.Tests/Parity/ParityTests.cs` (it already asks the sample's `Program` the same questions through OData, GraphQL and the in-process API)

**Interfaces:** none new.

- [ ] **Step 1: Write the tests.**
  - In `ExpandCoverageTests`, against `ShopFactory` (sample: `TenantFilter`, `RetiredHiddenFilter`, `ArchivedCategoryFilter`; the factory already replaces the sample's SQLite registration with a `TestDatabase` on the test provider), for every navigation of the sample (`Category.Products`, `Product.Category`, `Product.StockLevels`, `StockLevel.Product`, and `Product.ReplacedBy`, whose seeded target is hidden for tenant 1: the saw's replacement is tenant 2's drill). These are the filter-coverage tests and run on all providers, without skips:
    - `Hidden_rows_never_appear_through_expand`: as tenant 1, the ids reached through `$expand` (one level and two levels: `Products?$expand=Category($expand=Products)`, `StockLevels?$expand=Product($expand=Category)`, `Products?$expand=ReplacedBy`, where the saw's `ReplacedBy` is `null`) are a subset of the ids `GET /odata/{Set}` returns at the root for that tenant, after removing the root-scoped exceptions. No retired product, archived category or tenant-2 row appears.
    - `Hidden_rows_never_count`: `Categories?$expand=Products($count=true)` counts equal the number of products written when nothing is paged.
    - `Hidden_rows_never_appear_behind_a_next_link`: the sample's options cannot be changed (its `Program` maps OData with the defaults), so this runs against `SalesHost` with `ExpandPageSize = 1`: following every nested link from `Customers(1)?$expand=Addresses` and from `Orders(1)?$expand=Lines($expand=Allocations)` never yields Berlin or allocation 23, and the lines are reached although `OrderLine` is hidden at the root.
  - In `ParityTests`, `Expand_and_nested_selection_return_the_same_rows`: `GET /odata/Categories?$expand=Products($select=Name)` and `{ categories { nodes { id products { name } } } }` give the same category ids and product names per category, for tenant 1 (compared after ordering in C#; GraphQL limits nested lists in SQL on the servers and loads them in full on SQLite). Runs on all providers.
  - In `SmokeScenarios`: an `$expand` scenario (`Categories?$expand=Products($top=2;$count=true)`) that runs in the in-process and published smoke tests (skipped on every provider without a published sample, as the existing scenarios are; it still counts towards the total).
- [ ] **Step 2: Run them.** The new classes on all providers, then `build/test-providers.sh all`. Expected: PASS on SQLite, SQL Server and PostgreSQL. (They pin behaviour built in tasks 1–6; any failure is a bug in those, or a provider difference to record in step 5.)
- [ ] **Step 3: Docs.**
  - README OData section: `$expand` with the nested options; the options and their defaults; the worst-case rule with the 101 × 21 × 21 example; rows returned versus scanned, and the foreign-key index advice; the SQLite caveat for `LimitNestedCollectionsInDatabase` (unbounded reads), next to the existing "Nested lists on SQLite are loaded in full" known issue; that the in-database path is tested on SQL Server and PostgreSQL (CI, `test-provider`) and the in-memory fallback on SQLite; what is refused; the non-UTC `DateTimeOffset` literal limit of issue 16 applies to nested `$filter` too.
  - CHANGELOG `Unreleased` gets one OData bullet. Under "Heads-up": the new 400s; `$select` with `$expand` is now accepted; the cut-short pages.
  - XML docs of every new option state its default and its interplay with the others.
- [ ] **Step 4: Vault.**
  - *Hook Pipeline Design*: mark the "Filters inside `$expand`" row built, with a link to [[OData Expand Design]]. Change the operations table row to "1, plus one for an existence check of a parent on the path and one for `$count`".
  - *OData Adapter Design*: the `$expand` non-goal line gets "built 2026-12-…, see [[OData Expand Design]]".
  - *OData Expand Design*: status `built`.
  - Commit only these notes in the vault repository.
- [ ] **Step 5: The CI test minimum and the findings.**
  - Run `build/test-providers.sh all` and note the total from the run summaries (the sum over every test module; skipped tests count, so it is the same on every provider).
  - `ci.yml`, job `test-provider`: `--minimum-expected-tests` becomes that total minus 10, and the total in the comment above it the new one.
  - `docs/real-database-findings.md`: the total and CI minimum in the closing paragraph of "Whole suite: CI and local durations"; in the OData section's "Skips" table and in "Skips per provider", the new skips (`On_sqlite_…` and `Forced_on_sqlite_…` on the servers, `On_servers_…` on SQLite, `Nested_filter_accepts_a_non_utc_offset` on SQLite and PostgreSQL under issue 16, the new smoke case on every provider); in "Per-provider expectations", that expanded collections with a navigation below are windowed in memory on SQLite and limited in SQL on the servers; the bug-skip paragraph names the second issue-16 test.
- [ ] **Step 6: Run** `dotnet build` (0 warnings), `build/test-providers.sh all`, and `build/check-publish-warnings.sh`. Expected: all clean.
- [ ] **Step 7: Commit.** `odata: filter coverage and protocol parity tests for $expand, smoke scenario, README and CHANGELOG`, then `ci: the minimum expected tests follows the total with the $expand tests` for `ci.yml` and the findings.
