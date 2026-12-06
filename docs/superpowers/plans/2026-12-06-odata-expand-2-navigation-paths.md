# OData Expand, Plan 2: Navigation Paths of Any Length Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The OData adapter reads any navigation path `Set(key)/Nav(key)/…/Nav[(key)]`, optionally ending in `/$count`, with each place's hook filters applied, one existence check deciding `404`, and a limit on the number of navigations, so that plan 3's nested next links (`/Orders(1)/Lines(5)/Allocations?…`) are servable.

**Architecture:** `ReadHandler`'s three fixed shapes (`Set`, `Set(key)`, `Set(key)/Nav`) are replaced by a path walker that starts at the entity set and, segment by segment, extends one `ApiQuery`: a key adds `Where(ByKey)` of the current set, a collection navigation `SelectMany`, a reference navigation `Select`. Each step closes the next entity type through the visitors the descriptors already have (`IODataSetVisitor`, `IODataNavigationVisitor<TParent>`). The walk ends in an `ODataReadTarget<T>`, which one method, `ReadHandler.ReadTargetAsync`, turns into a response; plan 3 adds `$expand` there. Core's multi-hop `ApiQuery` (plan 1) places the filters of every place.

**Tech Stack:** .NET 11, ASP.NET Core minimal endpoints, Microsoft.OData.Core / Edm 9 (`ODataUriParser`, `ODataPath`), EF Core 11; tests on SQLite in memory by default and on SQL Server and PostgreSQL through Testcontainers (`tests/LittleMonkeyGene.Testing`), xUnit v3 on Microsoft.Testing.Platform, AwesomeAssertions.

**Base:** `main` at `decbc74` (merge of PR #17), with plan 1 on top.

**Spec:** the vault note *OData Expand Design* (`~/Library/Mobile Documents/iCloud~md~obsidian/Documents/little-monkey-gene-vault/OData Expand Design.md`, approved 2026-12-06), section "Navigation paths of any length (decided, 3b)", and the next-link rule under "Paging inside an expand". Plan 1 (`docs/superpowers/plans/2026-12-06-odata-expand-1-core.md`) lifts Core's one-hop limit; plan 3 (`…-3-expand.md`) builds `$expand` on this plan's `ODataReadTarget<T>`.

## Global Constraints

- Branch `feature/odata-expand` (branched from `main` at `decbc74` or later when plan 1 starts), after plan 1. Plan 3 continues on the same branch.
- Consumes from plan 1 only: `ApiQuery<T>.Select` and `ApiQuery<T>.SelectMany` may be chained any number of times, with `Where` between hops; each hop's place gets its own filters and `ReadContext.Path`.
- Warnings are errors, StyleCop applies, every member of a `src` project has XML documentation. `dotnet build` ends with 0 warnings after every task.
- No reflection on a request path (no `MakeGenericMethod`, `MakeGenericType`, untyped `Expression.Lambda`). Each hop closes its child type through a descriptor visitor. `build/check-publish-warnings.sh` stays clean on the trimmed and AOT publish of the sample.
- **404 or empty (spec):** one existence check on the deepest addressed single entity before the end of the path, keyed or reached by a reference, whose query carries every filter above it. A hidden entity anywhere on the path and a missing key look the same. A keyed anchor answers with Core's message as today: `"There is no {SetName} with key {key}."` (`KeyText.NotFound`). A reference anchor answers `"The path '{segments}' addresses no visible entity."`, where `{segments}` is the path from the entity set to the reference as the client wrote it, without the service root (for example `Postings(3)/Account`) **(Claude's call: a reference has no key to name)**.
- A key at the end of the path that matches nothing is `404` with `KeyText.NotFound` for the end's set and key. A null or hidden reference at the very end is `204`, as today.
- `$select`, `$filter`, `$orderby`, `$top`, `$skip` and `$count` apply at the end of the path exactly as they do for a one-hop navigation today; `/$count` ends a collection path.
- New option `ODataOptions.MaxPathNavigations`, `int`, default 4, validated positive at startup. A path with more navigation segments is refused with `400`, message `"The path has {n} navigations; at most {max} are allowed (ODataOptions.MaxPathNavigations)."`. The per-request rule "path navigations + expand depth ≤ `MaxPathNavigations`" belongs to plan 3.
- Writes stay as they are: `PATCH`, `PUT` and `DELETE` on any path past `Set(key)` are `400` (`CheckWritePath`), `POST` outside an entity set is `405` with the `Allow` of the path (`GET`).
- The status of every refusal in this work is `400` (spec, "Status of refusals").
- Tests run on SQLite (the default) and must also pass on SQL Server and PostgreSQL:
  - one class: `dotnet test --project tests/LittleMonkeyGene.OData.Tests --filter-class "*<Class>"`, then `LMG_TEST_PROVIDER=sqlserver dotnet test --project tests/LittleMonkeyGene.OData.Tests --filter-class "*<Class>" --max-parallel-test-modules 1`, then the same with `postgres`;
  - all: `build/test-providers.sh all`.
  - One provider run at a time, never two at once. Locally SQL Server is the 2022 image under Rosetta; CI uses 2025. "Run:" lines give the SQLite command; "on all providers" means it three times as above.
- Fixtures go through the shared helper: `LedgerHost` already takes a `TestDatabase` with a shared connection and calls `ResetKeySequencesAsync` after its seed; extra seed rows with explicit keys (task 1's `Wider`) are added before that reset. No test in this plan is skipped on any provider; if one must be, the skip is attribute-level (`Skip = SkipReasons.X`, `SkipUnless`/`SkipWhen`, `SkipType = typeof(TestProviders)`), never `Assert.Skip`, and a library-bug reason links its GitHub issue (`ProviderHostTests.Bug_skip_reasons_link_an_issue`).
- Assertions do not depend on a provider's row order: collection reads are ordered (the OData read orders by key when it pages) or compared after ordering in C#. Messages and status codes are the same on every provider.
- Commit messages: a lower-case area, a colon, a sentence; "(breaking: …)" where a public type or signature changes.
- `docs/api/` is generated; do not edit it.

## Review Focus

1. **A key on a middle hop that exists, but under another parent** (`/Branches(1)/Accounts(4)/Postings`, where account 4 has no branch). It must be `404` naming `Accounts` key 4, never account 4's postings. Pinned in task 1 (`Middle_key_of_another_parent_is_404`).
2. **`/$count` or `$count=true` under a hidden middle entity** (`/Branches(1)/Accounts(3)/Postings/$count`, account 3 hidden). It must be `404` like any read of that path, never `0`, which would confirm the parent exists but is empty. Pinned in task 1 (`Count_under_a_hidden_middle_entity_is_404`).
3. **A path that revisits a type** (`/Postings(1)/Account/Postings(2)/Account`). Each occurrence gets the filters of its own place, and the path counts every navigation against the limit. Pinned in task 2 (`Path_that_revisits_a_type`).
4. **The next link of a paged path read** (`/Branches(1)/Accounts(1)/Postings` with page size 1). It keeps the whole path, keys included, and following it gives the next page. Pinned in task 1 (`Next_link_of_a_path_keeps_the_path`).
5. **A path of exactly `MaxPathNavigations` navigations, and one more.** The first is read, the second refused with the option named. Pinned in task 3 (`Path_at_the_limit_is_read_and_one_more_is_400`).

## File Structure

| File | Change | Responsibility |
|---|---|---|
| `src/LittleMonkeyGene.OData/Http/ODataReadTarget.cs` | Create | `ODataReadTarget<T>`, `ODataReadEnd`, `PathAnchor`: what a walked path addresses |
| `src/LittleMonkeyGene.OData/Http/PathWalker.cs` | Create | Walks the segments into an `ODataReadTarget<T>`, closing each type through the descriptor visitors |
| `src/LittleMonkeyGene.OData/Http/ReadHandler.cs` | Modify | Entry point calls the walker; `ReadTargetAsync` writes a target; `ReadSetAsync`, `ReadKeyAsync`, `ReadNavigationAsync`, `Reader`, `NavigationReader` go |
| `src/LittleMonkeyGene.OData/Http/ODataPaths.cs` | Create | `Navigations(ODataPath)`, `Text(ODataPath, int count)` |
| `src/LittleMonkeyGene.OData/Http/ODataOptions.cs` | Modify | `MaxPathNavigations` and its validation |
| `src/LittleMonkeyGene.OData/ODataEndpointRouteBuilderExtensions.cs` | Modify | XML docs of `MapOData`: the paths it reads |
| `tests/LittleMonkeyGene.OData.Tests/Http/LedgerHost.cs` | Modify | Extension points for extra seed rows, Account and Posting filters, and options |
| `tests/LittleMonkeyGene.OData.Tests/Http/NavigationPathTests.cs` | Create | Tests of every task |
| `tests/LittleMonkeyGene.OData.Tests/Http/SkeletonTests.cs` | Modify | Option validation, multi-hop write refusals |
| `README.md`, `CHANGELOG.md` | Modify | Paths of any length, the new option |
| `.github/workflows/ci.yml`, `docs/real-database-findings.md` | Modify | The new test total (`--minimum-expected-tests`) |

---

### Task 1: Walk keys and collection navigations into one read target

**Files:**
- Create: `src/LittleMonkeyGene.OData/Http/ODataReadTarget.cs`, `src/LittleMonkeyGene.OData/Http/PathWalker.cs`, `src/LittleMonkeyGene.OData/Http/ODataPaths.cs`
- Modify: `src/LittleMonkeyGene.OData/Http/ReadHandler.cs`, `tests/LittleMonkeyGene.OData.Tests/Http/LedgerHost.cs`
- Test: `tests/LittleMonkeyGene.OData.Tests/Http/NavigationPathTests.cs`

**Interfaces:**
- Consumes: plan 1's chained `ApiQuery<T>.SelectMany`.
- Produces (plan 3 relies on these names):

```csharp
internal enum ODataReadEnd { Collection, Key, Reference }

// The deepest single entity addressed before the end; its query carries every filter above it.
internal sealed record PathAnchor(Func<CancellationToken, Task<ApiResult<bool>>> ExistsAsync, Problem NotFound);

internal sealed record ODataReadTarget<T>(
    ODataEntitySet<T> Set,          // descriptor of the entity type at the end
    IEdmEntitySetBase EdmSet,       // the EDM set the end is bound to
    ApiQuery<T> Query,              // every hop, every key (the end's key included), each place's filters; no $filter/$orderby/paging
    ODataReadEnd End,
    KeySegment? Key,                // the end's key when End is Key
    PathAnchor? Anchor,             // null for Set and Set(key)
    int Navigations)                // navigation segments in the request path
    where T : class;

internal static class ODataPaths
{
    internal static int Navigations(ODataPath path);              // count of NavigationPropertySegment
    internal static string Text(ODataPath path, int count);       // the first count segments as written, '/'-joined, keys in parentheses
}

// in ReadHandler: writes any target; plan 3 adds $expand here.
internal static Task ReadTargetAsync<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext, [DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(
    ODataRequest<TContext> request, ODataReadTarget<T> target, bool countOnly)
    where TContext : DbContext where T : class;
```

`ReadHandler.ByKey` stays (`ReadBack` uses it). `ReadHandler.ReadAsync(request)` stays the entry point.

- [ ] **Step 1: Give `LedgerHost` extension points**

`LedgerHost.StartAsync(Action<ApiModelBuilder>? model = null, Action<LedgerContext>? seed = null, Action<EntityBuilder<Account>>? account = null, Action<EntityBuilder<Posting>>? posting = null, Action<IServiceCollection>? services = null, Action<ODataOptions>? configure = null)`. `seed` runs after `LedgerSeed.Add` and before `SaveChangesAsync` and `db.ResetKeySequencesAsync(context)`, so rows it adds with explicit keys leave the key sequences past them on SQL Server and PostgreSQL; `account` and `posting` run inside the existing `Entity<Account>` / `Entity<Posting>` configurations (after the hooks they have); `services` after the existing registrations; `configure` is passed to `app.MapOData<LedgerContext>("odata", configure: configure)` (options are given to `MapOData`, as `ODataTestHost` does; `AddOData` takes only the descriptor table). Existing callers compile unchanged.

- [ ] **Step 2: Write the failing tests**

In `NavigationPathTests` (Ledger fixture, through `LedgerHost`, so on the test provider). A shared seed helper `Wider(LedgerContext c)` adds, with explicit keys: account 3 `"Hidden"` with `BranchId = 1` and posting 3 (`AccountId = 3`, `Amount = 9`); account 4 `"Other"` with no branch and posting 4 (`AccountId = 4`, `Amount = 11`). Give the new accounts a `Version` and the new postings a `Stamp` as `LedgerSeed` does. Every test in this class runs on all providers.

```csharp
[Fact] Two_hop_collection_path_lists_the_children()
    // GET /odata/Branches(1)/Accounts(1)/Postings → 200, value ids [1, 2]
[Fact] Key_at_the_end_of_a_path_reads_one_entity()
    // GET /odata/Branches(1)/Accounts(1)/Postings(2) → 200, Id 2, Amount 7, ETag header present
[Fact] Key_at_the_end_under_another_parent_is_404()
    // GET /odata/Branches(1)/Accounts(1)/Postings(4) → 404, message "There is no Postings with key 4."
[Fact] Missing_middle_key_is_404_naming_it()
    // GET /odata/Branches(1)/Accounts(99)/Postings → 404, "There is no Accounts with key 99."
[Fact] Hidden_middle_entity_is_404_like_a_missing_one()
    // GET /odata/Branches(1)/Accounts(3)/Postings → 404, "There is no Accounts with key 3."; same error code as the 99 case
[Fact] Middle_key_of_another_parent_is_404()
    // GET /odata/Branches(1)/Accounts(4)/Postings → 404, "There is no Accounts with key 4."; body has no posting 4
[Fact] Count_under_a_hidden_middle_entity_is_404()
    // GET /odata/Branches(1)/Accounts(3)/Postings/$count → 404; GET …/Accounts(3)/Postings?$count=true → 404
[Fact] Query_options_apply_at_the_end_of_the_path()
    // GET /odata/Branches(1)/Accounts(1)/Postings?$filter=Amount gt 5&$orderby=Amount desc&$select=Amount&$count=true
    // → amounts [7], @odata.count 1, members of value[0] are exactly @odata.etag, Id, Amount
[Fact] Count_segment_at_the_end_of_a_path()
    // GET /odata/Branches(1)/Accounts(1)/Postings/$count → 200, text/plain, "2"
[Fact] Next_link_of_a_path_keeps_the_path()
    // configure: o => o.PageSize = 1. GET /odata/Branches(1)/Accounts(1)/Postings → ids [1],
    // @odata.nextLink path "/odata/Branches(1)/Accounts(1)/Postings", query "$skip=1"; following it → ids [2], no next link
```

The existing `ReadTests` (`Collection_navigation`, `Collection_navigation_applies_filter_orderby_and_select`, `Reference_navigation`, `Reference_navigation_to_a_hidden_target_is_204`, `Read_authorizer_denies_navigation_target`) are the regression guard for one hop.

- [ ] **Step 3: Run the new tests to see them fail**

Run: `dotnet test --project tests/LittleMonkeyGene.OData.Tests --filter-class "*NavigationPathTests"`
Expected: FAIL; two-hop paths answer `400` "The path '…' is not supported".

- [ ] **Step 4: Implement the walker and `ReadTargetAsync`**

- `ReadHandler.ReadAsync` keeps its `/$count` split and `ODataQueryOptions.Check(request.Http.Request, single, countOnly)`, where `single` now means: the last segment is a `KeySegment`, or a `NavigationPropertySegment` whose type is not a collection. Any segment other than entity set, key and navigation is refused as today by `ODataRequestHandler.CheckSegments`; the fixed-shape `switch` and its "not supported" message go.
- `PathWalker<TContext>` is an `IODataSetVisitor` for the root and an `IODataNavigationVisitor<TParent>` per hop (one private generic class per role, as `Reader` and `NavigationReader` are today). It carries the current `ApiQuery<T>`, the current `ODataEntitySet<T>` (`ChildSet<TChild>` after a hop), the current `IEdmEntitySetBase` (`NavigationPropertySegment.NavigationSource`), the index of the next segment and the current `PathAnchor?`.
  - At a `KeySegment` not at the end: `query.Where(ByKey(schema, set, key))`, and the anchor becomes `new PathAnchor(query.AnyAsync, KeyText.NotFound(set.Name, schema.KeyOf(set, key)))`.
  - At a `KeySegment` at the end: `Where(ByKey)`, `End = Key`; the anchor stays the one before.
  - At a collection `NavigationPropertySegment`: `query.SelectMany(collection.Template)`.
  - When the segments run out: build the `ODataReadTarget<T>` and call `ReadTargetAsync`.
- `ReadTargetAsync`: when `target.Anchor` is set, its check runs first (a `Problem` → write it; `false` → write `Anchor.NotFound`), then:
  - `Collection`: `$filter` and `$orderby` over `target.Query`, then today's `WriteCollectionAsync` (count, paging, next link).
  - `Key`: today's single read (`ODataRows.FirstOrDefaultAsync`, `ResourceWriter.WriteEntityAsync`), `404` with `KeyText.NotFound` for `target.Set` and `target.Key` when nothing comes back.
  - `Reference`: task 2.
- `ODataPaths.Navigations` counts `NavigationPropertySegment`s; `ODataPaths.Text` is used by task 2.

- [ ] **Step 5: Run the tests**

Run: `dotnet test --project tests/LittleMonkeyGene.OData.Tests --filter-class "*NavigationPathTests"` on all providers, then `dotnet test --project tests/LittleMonkeyGene.OData.Tests` on all providers.
Expected: PASS everywhere, the existing read, paging, ETag (the database-generated token tests run on the servers only, as before) and skeleton tests included.

- [ ] **Step 6: Commit**

```bash
git add src/LittleMonkeyGene.OData/Http tests/LittleMonkeyGene.OData.Tests/Http
git commit -m "odata: navigation paths of any length through keys and collections, each place filtered, one existence check deciding 404"
```

---

### Task 2: Reference hops in the middle and at the end

**Files:**
- Modify: `src/LittleMonkeyGene.OData/Http/PathWalker.cs`, `src/LittleMonkeyGene.OData/Http/ReadHandler.cs`
- Test: `tests/LittleMonkeyGene.OData.Tests/Http/NavigationPathTests.cs`

**Interfaces:**
- Consumes: task 1's `ODataReadTarget<T>`, `PathAnchor`, `ODataPaths.Text`.
- Produces: `ODataReadEnd.Reference` handled by `ReadTargetAsync`.

- [ ] **Step 1: Write the failing tests**

Test filters, in the test file, registered through task 1's `LedgerHost` extension points. Together with task 1's hidden-middle tests they are this plan's filter coverage (a filtered-out row never appears through a navigation path, at any depth); they run on all providers like every other test here:

```csharp
// Hides account 1 only where it is reached through Posting.Account.
public sealed class AccountHiddenViaPostingFilter : IFilter<Account>, IScoped<Account>
{ Scope: scope.Via<Posting>(p => p.Account); Filter: a => a.Id != 1 }

// Hides account 1 only at the root: visible through its branch and through its postings.
public sealed class AccountHiddenAtRootFilter : IFilter<Account>, IScoped<Account>
{ Scope: scope.AtRoot(); Filter: a => a.Id != 1 }

// Hides posting 2 only where it is reached through Account.Postings.
public sealed class PostingHiddenViaAccountFilter : IFilter<Posting>, IScoped<Posting>
{ Scope: scope.Via<Account>(a => a.Postings); Filter: p => p.Id != 2 }
```

```csharp
[Fact] Reference_at_the_end_of_a_path()
    // GET /odata/Branches(1)/Accounts(1)/Postings(1)/Account → 200, Id 1, Name "First", ETag header
[Fact] Reference_in_the_middle_of_a_path()
    // GET /odata/Branches(1)/Accounts(1)/Postings(1)/Account/Postings → 200, ids [1, 2]
[Fact] Hidden_reference_at_the_end_is_204()
    // AccountHiddenViaPostingFilter. GET /odata/Branches(1)/Accounts(1)/Postings(1)/Account → 204, no body
[Fact] Hidden_reference_in_the_middle_is_404_naming_the_path()
    // AccountHiddenViaPostingFilter. GET /odata/Branches(1)/Accounts(1)/Postings(1)/Account/Postings → 404,
    // message "The path 'Branches(1)/Accounts(1)/Postings(1)/Account' addresses no visible entity."
[Fact] Missing_key_before_a_reference_at_the_end_is_404()
    // GET /odata/Postings(99)/Account → 404, "There is no Postings with key 99." (unchanged one-hop behaviour)
[Fact] Type_hidden_at_the_root_is_reachable_through_its_parent()
    // AccountHiddenAtRootFilter. GET /odata/Accounts(1) → 404;
    // GET /odata/Branches(1)/Accounts(1)/Postings → ids [1, 2]; GET /odata/Postings(1)/Account → 200, Id 1
[Fact] Filter_of_the_last_hop_applies_at_every_depth()
    // PostingHiddenViaAccountFilter. GET /odata/Branches(1)/Accounts(1)/Postings → ids [1];
    // …/Postings(2) → 404 "There is no Postings with key 2."; …/Postings/$count → "1"; GET /odata/Postings(2) → 200
[Fact] Path_that_revisits_a_type()
    // PostingHiddenViaAccountFilter. GET /odata/Postings(1)/Account/Postings(2)/Account → 404 "There is no Postings with key 2."
    // GET /odata/Postings(2)/Account/Postings(1)/Account → 200, Id 1
```

- [ ] **Step 2: Run them to see them fail**

Run: `dotnet test --project tests/LittleMonkeyGene.OData.Tests --filter-class "*NavigationPathTests"`
Expected: the new tests FAIL (a reference hop is not walked yet).

- [ ] **Step 3: Implement reference hops**

- At a reference `NavigationPropertySegment` not at the end: `query.Select(reference.Template)`; the anchor becomes `new PathAnchor(next.AnyAsync, <reference problem>)`, where the problem is `ProblemKind.NotFound` with the message from Global Constraints, `{segments}` = `ODataPaths.Text(request.Path, index + 1)`.
- At a reference at the end: `End = Reference`; the anchor stays the one before (the reference's parent).
- `ReadTargetAsync` for `Reference`: after the anchor check, today's reference read (`FirstOrDefaultAsync`; `null` → `204` with the OData version header).

- [ ] **Step 4: Run the tests**

Run: `dotnet test --project tests/LittleMonkeyGene.OData.Tests --filter-class "*NavigationPathTests"` on all providers, then `dotnet test --project tests/LittleMonkeyGene.OData.Tests`.
Expected: PASS on every provider.

- [ ] **Step 5: Commit**

```bash
git add src/LittleMonkeyGene.OData/Http tests/LittleMonkeyGene.OData.Tests/Http/NavigationPathTests.cs
git commit -m "odata: reference hops anywhere in a navigation path; a hidden reference before the end is 404 naming the path"
```

---

### Task 3: `MaxPathNavigations`, write refusals on long paths, docs

**Files:**
- Modify: `src/LittleMonkeyGene.OData/Http/ODataOptions.cs`, `src/LittleMonkeyGene.OData/Http/ReadHandler.cs`, `src/LittleMonkeyGene.OData/ODataEndpointRouteBuilderExtensions.cs`, `README.md`, `CHANGELOG.md`
- Modify: `.github/workflows/ci.yml` (`--minimum-expected-tests` of the `test-provider` job and its comment), `docs/real-database-findings.md`
- Test: `tests/LittleMonkeyGene.OData.Tests/Http/NavigationPathTests.cs`, `tests/LittleMonkeyGene.OData.Tests/Http/SkeletonTests.cs`

**Interfaces:**
- Produces: `public int ODataOptions.MaxPathNavigations { get; set; } = 4;` (plan 3 checks path navigations + expand depth against it, using `ODataReadTarget<T>.Navigations`).

- [ ] **Step 1: Write the failing tests**

```csharp
// NavigationPathTests
[Fact] Path_at_the_limit_is_read_and_one_more_is_400()
    // default options. GET /odata/Branches(1)/Accounts(1)/Postings(1)/Account/Postings (4 navigations) → 200;
    // GET /odata/Branches(1)/Accounts(1)/Postings(1)/Account/Postings(1)/Account (5) → 400,
    // message "The path has 5 navigations; at most 4 are allowed (ODataOptions.MaxPathNavigations)."
[Fact] Lower_limit_refuses_two_hops()
    // configure: o => o.MaxPathNavigations = 1. GET /odata/Accounts(1)/Postings → 200;
    // GET /odata/Branches(1)/Accounts(1)/Postings → 400 naming the option

// SkeletonTests
[Theory] Writes_through_a_multi_hop_path_are_400  // PATCH, PUT, DELETE on /odata/Categories(1)/Products(1)/Category → 400;
                                                   // host started with the same model: as Post_outside_an_entity_set_is_405_…
                                                   // (Collection<Category, Product>("Products") and Reference<Product, Category>("Category")),
                                                   // or ODataLib does not know the navigations and answers 404
[Theory] Post_outside_an_entity_set_is_405_…      // add InlineData("/odata/Products(1)/Category/Products", "GET")
[Theory] Invalid_path_navigation_limit_is_refused_when_mapping
                                                   // beside Invalid_page_size_is_refused_when_mapping and Invalid_body_size_limit_is_refused_when_mapping:
                                                   // ODataTestHost.StartAsync(configure: o => o.MaxPathNavigations = n) for n = 0 and -1
                                                   // → ArgumentOutOfRangeException
```

- [ ] **Step 2: Run them to see them fail**

Run: `dotnet test --project tests/LittleMonkeyGene.OData.Tests --filter-class "*NavigationPathTests"` and `--filter-class "*SkeletonTests"`
Expected: the limit and validation tests FAIL; the write and `POST` cases may already pass (they pin today's behaviour for longer paths).

- [ ] **Step 3: Implement**

- `ODataOptions.MaxPathNavigations` with XML docs: what counts (every navigation segment, reference or collection), the default, that nested next links of `$expand` need paths as long as path + expand depth, and that each navigation is a join in SQL. `Validate` adds `ThrowIfNegativeOrZero`.
- `ReadHandler.ReadAsync` refuses before walking when `ODataPaths.Navigations(request.Path)` exceeds the option, with the message from Global Constraints.
- XML docs of `MapOData`: reads of navigation paths of any length.
- `README.md`: in the OData part, a short paragraph: navigation paths of any length are read, filters apply at every place, a hidden entity anywhere on the path is `404`, the limit and its option; writes stay on `Set(key)`.
- `CHANGELOG.md` under "Unreleased": "OData: reads of navigation paths of any length (`/Branches(1)/Accounts(1)/Postings(2)`, `…/Account/Postings`, `…/$count`), each place filtered by its hooks; a missing or hidden entity anywhere on the path is `404`; at most `ODataOptions.MaxPathNavigations` (default 4) navigations."

- [ ] **Step 4: Run the whole suite and the publish check**

Run: `dotnet test --project tests/LittleMonkeyGene.OData.Tests --filter-class "*NavigationPathTests"` and `--filter-class "*SkeletonTests"` on all providers; then `build/test-providers.sh all` and `build/check-publish-warnings.sh`.
Expected: all PASS on SQLite, SQL Server and PostgreSQL; no new trim or AOT warning. Note the total tests from the run summaries (the sum over every test module, skipped included; the same on every provider).

- [ ] **Step 5: Commit**

```bash
git add src/LittleMonkeyGene.OData tests/LittleMonkeyGene.OData.Tests/Http README.md CHANGELOG.md
git commit -m "odata: ODataOptions.MaxPathNavigations limits navigation paths; docs for paths of any length"
```

- [ ] **Step 6: The CI test minimum and the findings**

- `ci.yml`, job `test-provider`: `--minimum-expected-tests` becomes the new total minus 10 (after plan 1 it is that plan's total minus 10), and the total in the comment above it the new one.
- `docs/real-database-findings.md`: the total and CI minimum in the closing paragraph of "Whole suite: CI and local durations" are updated, with one sentence that this plan added the navigation-path tests (no new skips on any provider). If a provider needed a per-provider expectation or a skip, add it to the OData section's tables.

```bash
git add .github/workflows/ci.yml docs/real-database-findings.md
git commit -m "ci: the minimum expected tests follows the total with the navigation-path tests"
```
