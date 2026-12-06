# OData Expand, Plan 1: Core Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Core gives the guarded projection options for each nested collection (a client filter, guarded ordering, skip, take, a count), keeps nested counts beside the projected entities, says which collections a provider without APPLY cannot limit in SQL, and lets `ApiQuery` hop over more than one navigation.

**Architecture:** `NavigationSelection` gains init-only options. `ProjectionBuilder.Analyse` registers a nested client filter and every nested ordering key with the `GuardSession` at the navigation's path, exactly as root `Where` and `OrderBy` do, so their navigations are authorized and filtered. `ProjectionBuilder.Build` hands a `CollectionShape` (combined filter, guarded ordering terms, skip, take) to `NavigationBinding<TParent, TChild>`, which closes every operator from compiler-closed templates. Nested counts are attached beside the projected parent through a `CountTable`, the way tokens are attached through `TokenTable`. The one-hop limit of `ApiQuery` is lifted; `QuerySource.Hop` already builds its parent recursively. Plan 2 (OData navigation paths of any length) and plan 3 (OData `$expand`) build on the interfaces this plan ships.

**Tech Stack:** .NET 11 (SDK from `global.json`), EF Core 11; tests on SQLite in memory by default and on SQL Server and PostgreSQL through Testcontainers (`tests/LittleMonkeyGene.Testing`), xUnit v3 on Microsoft.Testing.Platform, AwesomeAssertions.

**Base:** `main` at `decbc74` (merge of PR #17, "tests: run the suite on SQL Server and PostgreSQL with Testcontainers").

**Spec:** the vault note *OData Expand Design* (`~/Library/Mobile Documents/iCloud~md~obsidian/Documents/little-monkey-gene-vault/OData Expand Design.md`, approved 2026-12-06), sections "Core: the selection gains options for each level", "Providers without APPLY" and "Navigation paths of any length". Background: *Hook Pipeline Design*, *In-Process API Design*, *GraphQL Adapter Design*.

## Global Constraints

- Branch `feature/odata-expand` from `main` (`decbc74` or later; it includes the real-database test work of PR #17). Plans 2 and 3 continue on the same branch.
- Warnings are errors, StyleCop applies, every member of a `src` project has XML documentation. `dotnet build` ends with 0 warnings after every task.
- No reflection on a request path: no `MakeGenericMethod`, `MakeGenericType` or `Expression.Lambda(body, params)` without a closed delegate type. Every new `Enumerable` operator is closed from a C# expression template in `NavigationBinding<TParent, TChild>`, as the existing `OrderByMethod` and `TakeMethod` are. `build/check-publish-warnings.sh` stays clean on the trimmed and AOT publish of the sample.
- Core stays free of OData, Hot Chocolate and ASP.NET Core types.
- A client filter is always combined with the hook filters at the same place as `hook && client`; it never replaces them.
- Every nested ordering key is guarded like a root ordering key: registered with `GuardSession.AddKey` at the navigation's path during analysis, then ordered by the same terms as `QueryStep.Ordering` (`src/LittleMonkeyGene.Core/InProcess/QueryStep.cs`): `GuardedKey.Rank` first when not null (always ascending; hidden last), then `GuardedKey.NullRank` when not null (in the key's direction: null first ascending, last descending, on every provider), then `GuardedKey.KeyBody(…)` (in the key's direction). `NullRank` is null unless `GuardedKey.MayBeNull`, which `GuardRewriter` decides from the EF model (a property the model allows to be null, or a value read through a reference that can be missing), so ordering by a required column adds no term. Put the term list in one `GuardedKey` method and move `QueryStep.Ordering` onto it, so root and nested ordering cannot drift apart. The child's key names always end the ordering.
- Known limit, not fixed here: [issue 18](https://github.com/NocoreNL/little-monkey-gene/issues/18). A value that can be NULL in SQL but not in the model (a value-type property of a derived type read through a cast, an optional owned value, an aggregate over a collection that can be empty) gets no null rank, so on PostgreSQL it sorts differently. A nested ordering key can hit it only through Core (`NavigationOrdering` accepts any lambda, for example `a => ((SavingsAccount)a).Rate` on the Ledger's `Branch.Accounts`); OData's nested `$orderby` (plan 3) accepts only a property or a property of a single-valued navigation and cannot. No test in this plan orders by such a value; the XML docs of `NavigationSelection.Ordering` link the issue.
- GraphQL's behaviour and tests do not change: its `collectionLimit` becomes the default `Take` of a navigation without one.
- Tests: xUnit v3 with AwesomeAssertions. Every test runs on SQLite (the default) and must also pass on SQL Server and PostgreSQL:
  - one class: `dotnet test --project tests/<Project> --filter-class "*<Class>"`, then `LMG_TEST_PROVIDER=sqlserver dotnet test --project tests/<Project> --filter-class "*<Class>" --max-parallel-test-modules 1`, then the same with `postgres`;
  - the whole suite: `build/test-providers.sh all` (or `dotnet test`, then each server with `LMG_TEST_PROVIDER=… dotnet test --max-parallel-test-modules 1`).
  - One provider run at a time, never two at once (each test process starts its own server container). Locally SQL Server is the 2022 image under Rosetta; CI uses 2025. "Run:" lines below give the SQLite command; "on all providers" means that command three times as above.
- Fixtures: new database fixtures get their database from `TestDatabase` (`TestDatabase.Create()` / `CreateAsync()`, configured with `Use(builder, sharedConnection: …)` in the connection mode the fixture needs) and call `ResetKeySequences(Async)` after a seed with explicit keys. Rows a test adds to an existing fixture with explicit keys are followed by the same reset when anything inserts afterwards. `SalesDb.CreateSeeded()` already does both.
- Skips: attribute-level only (`[Fact(Skip = SkipReasons.X, SkipUnless = nameof(TestProviders.IsSqlite), SkipType = typeof(TestProviders))]`, or `SkipWhen`), never `Assert.Skip`; the reason is a `SkipReasons` constant. A skip for a library bug names a constant ending in `Bug` that links its GitHub issue (enforced by `ProviderHostTests.Bug_skip_reasons_link_an_issue`).
- SQL-text assertions build identifiers with `SqlPatterns.IdentifierPattern` (SQL Server brackets, SQLite and PostgreSQL double quotes, Npgsql leaves lower-case aliases bare). A limited leaf collection inside a projection is a `ROW_NUMBER() OVER(PARTITION BY …)` window cut at a parameter on every provider. A shape SQLite rejects is translated on the servers with `APPLY` / `LATERAL`, where the limit may be `TOP` / `FETCH NEXT` / `LIMIT` instead. So "limited in SQL" is asserted with `SqlLimits.IsLimitedInSql` in `tests/LittleMonkeyGene.Testing` (created in task 3, shared with plan 3): the command matches its own `ROW_NUMBER\(\) OVER\(PARTITION BY` regex, or it contains `APPLY` or `LATERAL` and matches `SqlPatterns.LimitClause`. It does not depend on `ProjectionTests`' private `RowLimit`.
- Commit messages: a lower-case area, a colon, a sentence; "(breaking: …)" where a public type or signature changes.
- `docs/api/` is generated; do not edit it.

## Review Focus

1. **A nested client filter that navigates** (`l => l.Order.Customer.Name == "Ann"`, or `o => o.Lines.Any(…)`). The navigations inside it must get their hook filters and their types must be authorized, as in a root `Where`. Pinned in tasks 2 and 4 (`Nested_filter_reaching_a_denied_type_denies_the_operation`, `Nested_filter_navigations_are_guarded`, `Nested_any_filter_is_guarded`).
2. **Ordering children by a property of a reference that a filter hides there.** The ordering must not depend on the hidden value. Pinned in task 4 (`Nested_ordering_by_a_hidden_reference_uses_the_guarded_key`).
3. **Skip or take without an ordering from the client.** Rows must still come in key order so pages are stable, also when the caller pages in memory. Pinned in task 4 (`Skip_and_take_without_ordering_order_by_key`).
4. **A count on a collection that also has skip and take.** The count ignores skip and take but respects both filters. Pinned in task 5 (`Nested_count_ignores_skip_and_take_but_not_filters`).
5. **A second hop whose middle entity a filter hides.** Nothing beyond it may appear. Pinned in task 1 (`Hidden_middle_entity_hides_everything_beyond_it`).
6. **Null in a nested ordering key on PostgreSQL**, which sorts null last ascending by itself. Null must come first ascending and last descending, as at the root. Pinned in task 4 (`Nested_ordering_puts_null_first_ascending_and_last_descending`, run on all providers).

## File Structure

| File | Change | Responsibility |
|---|---|---|
| `src/LittleMonkeyGene.Core/InProcess/ApiQuery.cs` | Modify | Allow `Select` / `SelectMany` after a hop |
| `src/LittleMonkeyGene.Core/InProcess/QuerySource.cs` | Modify | XML docs: a hop's parent may be a hop |
| `src/LittleMonkeyGene.Core/Projection/NavigationSelection.cs` | Modify | The nested options |
| `src/LittleMonkeyGene.Core/Projection/NavigationOrdering.cs` | Create | One client ordering key and its direction |
| `src/LittleMonkeyGene.Core/Projection/CollectionShape.cs` | Create | What `ProjectionBuilder` hands a binding for one collection: filter, ordering terms, whether to order, skip, take |
| `src/LittleMonkeyGene.Core/Projection/ProjectionBuilder.cs` | Modify | Analyse and build the options; attach counts; `NeedsLateralJoin` |
| `src/LittleMonkeyGene.Core/Projection/CountTable.cs` | Create | Nested counts beside a projected entity |
| `src/LittleMonkeyGene.Core/Model/NavigationBinding.cs` | Modify | New abstract members |
| `src/LittleMonkeyGene.Core/Model/NavigationBinding{TParent,TChild}.cs` | Modify | Closed operators for filter, ordering, skip, take, count, guarded client filter |
| `src/LittleMonkeyGene.Core/Guards/GuardedKey.cs` | Modify | `Terms`: the ordered (body, descending) terms of one key, shared by root and nested ordering |
| `src/LittleMonkeyGene.Core/InProcess/QueryStep.cs` | Modify | `Ordering<TKey>` built from `GuardedKey.Terms` |
| `tests/LittleMonkeyGene.Core.Tests/Sales/Model.cs`, `Sales/SalesModel.cs` | Modify | `OrderLine.Comment` (`string?`) and the optional reference `OrderLine.ShipTo` (`Address`), for nested null and hidden-reference ordering; the seed leaves them null |
| `tests/LittleMonkeyGene.Core.Tests/NestedLimitProbeTests.cs` | Create | EF-level probes of what SQLite limits |
| `tests/LittleMonkeyGene.Testing/SqlLimits.cs` | Create | The provider-neutral "limited in SQL" check, with its own regexes; used by plans 1 and 3 |
| `tests/LittleMonkeyGene.Core.Tests/InProcessHopTests.cs` | Modify | Multi-hop tests |
| `tests/LittleMonkeyGene.Core.Tests/NestedOptionTests.cs` | Create | Filter, ordering, skip, take, count in a projection |
| `tests/LittleMonkeyGene.Core.Tests/ProjectionTests.cs` | Modify | The probed shapes through `Project`: SQLite's outcome on SQLite, limited on SQL Server and PostgreSQL |
| `CHANGELOG.md`, `README.md` | Modify | Multi-hop queries |
| `.github/workflows/ci.yml`, `docs/real-database-findings.md` | Modify | The new test total (`--minimum-expected-tests`), the new skips |
| Vault: `In-Process API Design.md` | Modify | The "one hop" lines |

---

### Task 1: More than one navigation hop in `ApiQuery`

**Files:**
- Modify: `src/LittleMonkeyGene.Core/InProcess/ApiQuery.cs` (`Hop<TChild>`, the `_source.Path.Count > 0` check; XML docs of `Select` and `SelectMany`)
- Modify: `src/LittleMonkeyGene.Core/InProcess/QuerySource.cs` (XML doc of `Hop<TParent>`'s `parent`: "may itself be a hop")
- Test: `tests/LittleMonkeyGene.Core.Tests/InProcessHopTests.cs`
- Modify: `README.md` (in-process section, if it states one hop), `CHANGELOG.md`, vault `In-Process API Design.md` (table row "One hop with `Select` and `SelectMany`" and the two rows of the operator table: "One hop" → "A hop", plus a line that hops can be chained, dated 2026-12-06)

**Interfaces:**
- Produces: `ApiQuery<T>.Select<TChild>(…)` and `SelectMany<TChild>(…)` may be called after an earlier hop, with `Where` in between; each hop's target is filtered at its own path (`[…earlier hops, (Parent, Navigation)]`) and authorized. `Select` / `SelectMany` after ordering, `Skip`, `Take` or `Project` still throw `InvalidOperationException`.

- [ ] **Step 1: Replace `Second_hop_throws` with failing tests**

In `InProcessHopTests`, delete `Second_hop_throws` and add:

```csharp
[Fact]
public async Task Second_hop_places_filters_at_each_place()
// Arrange: AddAsync a tenant-1 line 5 "Nail" on Bob's order 2, as Where_after_hop_is_guarded_at_the_hop_path does, so the
// middle place matters: the line itself is visible, only Bob (tenant 2) hides it.
// Query<Customer>().SelectMany(c => c.Orders).SelectMany(o => o.Lines) under tenant 1:
// ProductName values equal ["Hammer", "Saw"] (ordered); "Nail" (behind hidden Bob), "Secret" (tenant 2) and "Drill" never appear.

[Fact]
public async Task Keyed_middle_hop()
// Query<Customer>().Where(c => c.Id == 3).SelectMany(c => c.Orders).Where(o => o.Id == 3).SelectMany(o => o.Lines)
// under tenant 1 gives exactly ["Saw"].

[Fact]
public async Task Hidden_middle_entity_hides_everything_beyond_it()
// Under tenant 2: Query<Order>().Select(o => o.Customer).Select(c => c.Address) gives only address 2 (Bob's, Berlin).
// Address 3 (Cid's, tenant 2, so visible itself) would leak if the middle place (Cid, tenant 1) were not filtered;
// address 1 is tenant 1.

[Fact]
public async Task Every_hop_type_is_authorized()
// With DenyCustomers registered: Query<OrderLine>().Select(l => l.Order).Select(o => o.Customer).ToListAsync
// fails with ProblemKind.Forbidden.

[Fact]
public async Task Filters_see_the_full_path_at_depth_two()
// With RecordingCustomerFilter (Api(customer: c => c.Filter<RecordingCustomerFilter>())):
// Query<OrderLine>().Select(l => l.Order).Select(o => o.Customer) gives Recorder.Events equal to ["filter Order/Customer"]
// (the filter records the path's navigation names joined by "/").
```

Use the class's existing `Api()`, `User` and `Tenant` helpers (on `SalesDb.CreateSeeded()`, which already runs on the test provider). The ordered assertion in the first test orders in C# after the read (or orders by key in the query), so it does not depend on a provider's row order.

- [ ] **Step 2: Run to verify they fail**

Run: `dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*InProcessHopTests"`
Expected: the five new tests FAIL with `NotSupportedException` "one navigation hop is supported per query".

- [ ] **Step 3: Remove the one-hop check in `ApiQuery<T>.Hop<TChild>`**

Delete the `_source.Path.Count > 0` check; keep the ordering/paging/projection check. Update the XML docs of `Select`, `SelectMany` and `QuerySource.Hop<TParent>` accordingly.

- [ ] **Step 4: Run to verify they pass, then the whole Core suite**

Run: `dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*InProcessHopTests"` on all providers, then `dotnet test --project tests/LittleMonkeyGene.Core.Tests`.
Expected: PASS, 0 failures, on SQLite, SQL Server and PostgreSQL.

- [ ] **Step 5: Docs**

CHANGELOG under "Unreleased": "Core and the in-process API: `Select` and `SelectMany` can be chained (`Query<Customer>().SelectMany(c => c.Orders).SelectMany(o => o.Lines)`); every hop is filtered at its own place and authorized." README and the vault note as listed under Files.

- [ ] **Step 6: Commit**

```bash
git add src/LittleMonkeyGene.Core/InProcess tests/LittleMonkeyGene.Core.Tests/InProcessHopTests.cs README.md CHANGELOG.md
git commit -m "core: Select and SelectMany can be chained over more than one navigation hop, each hop filtered at its own place"
```

(Commit the vault note separately in the vault repo, only that file.)

---

### Task 2: Nested options on `NavigationSelection`, analysed

**Files:**
- Modify: `src/LittleMonkeyGene.Core/Projection/NavigationSelection.cs`
- Create: `src/LittleMonkeyGene.Core/Projection/NavigationOrdering.cs`
- Modify: `src/LittleMonkeyGene.Core/Projection/ProjectionBuilder.cs` (`Analyse`)
- Test: `tests/LittleMonkeyGene.Core.Tests/NestedOptionTests.cs` (new class, same fixture style as `ProjectionTests`: `SalesDb.CreateSeeded()` (a `TestDatabase` on the test provider, key sequences already reset), SQL captured into a queue through `SalesDb.NewContext(log)`, a `Caller()` helper; move the `Customers`/`Orders`/`Lines`/`M` helpers into a shared `internal static class SalesSelections` in the test project and use it from both classes; share `ProjectionTests.RowLimit` the same way if `NestedOptionTests` needs it)

**Interfaces:**
- Produces:
  ```csharp
  internal sealed record NavigationSelection(string Name, EntitySelection Child)
  {
      internal LambdaExpression? Filter { get; init; }                       // Expression<Func<TChild, bool>>
      internal IReadOnlyList<NavigationOrdering> Ordering { get; init; } = [];
      internal int? Skip { get; init; }
      internal int? Take { get; init; }
      internal bool Count { get; init; }
      internal bool LimitInDatabase { get; init; } = true;                  // false: Skip and Take are left to the caller
      internal bool HasOptions { get; }                                      // any of Filter, Ordering, Skip, Take, Count
  }
  internal readonly record struct NavigationOrdering(LambdaExpression Key, bool Descending); // Key: Func<TChild, TValue>
  ```
- `ProjectionBuilder.Analyse` registers `Filter` with `session.Add(filter, path)` and each ordering key with `session.AddKey(key, path)`, where `path` is the navigation's own path.

- [ ] **Step 1: Write failing tests**

```csharp
[Fact]
public async Task Options_on_a_reference_are_refused()
// Orders with NavigationSelection("Customer", …) { Take = 1 } → ToListAsync throws NotSupportedException
// with message "*Order.Customer*options*".

[Fact]
public void Malformed_options_are_refused()
// Skip = -1 or Take = -1 → ArgumentOutOfRangeException when the record is created;
// a Filter over the wrong parameter type (Func<Order, bool> on "Lines") → ArgumentException at analysis
// naming "Customer.Orders/Lines" or the child type; a Filter returning int → ArgumentException.

[Fact]
public async Task Nested_filter_reaching_a_denied_type_denies_the_operation()
// DenyCustomers registered; Orders → Lines with Filter l => l.Order.Customer!.Name == "Ann"
// → result.Problem.Kind == ProblemKind.Forbidden.

[Fact]
public async Task Nested_ordering_key_reaching_a_denied_type_denies_the_operation()
// DenyCustomers registered; Orders → Lines with Ordering [new(l => l.Order.Customer!.Name, false)]
// → ProblemKind.Forbidden.
```

- [ ] **Step 2: Run to verify they fail**

Run: `dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*NestedOptionTests"`
Expected: FAIL (the members do not exist; compile error).

- [ ] **Step 3: Add the members and analysis**

Validate `Skip` and `Take` non-negative in their `init` accessors. In `Analyse`, for each navigation: a reference with `HasOptions` throws `NotSupportedException($"The navigation {Parent}.{Name} is a reference; it takes no options.")`; a filter must be a one-parameter lambda over the child type returning `bool`, an ordering key a one-parameter lambda over the child type; then register them as above. Keep `NavigationSelection`'s positional constructor so GraphQL compiles unchanged.

- [ ] **Step 4: Run to verify they pass, then the whole Core suite**

Run: `dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*NestedOptionTests"` on all providers (and `*ProjectionTests`, which now uses `SalesSelections`), then `dotnet test --project tests/LittleMonkeyGene.Core.Tests`.
Expected: PASS on every provider.

- [ ] **Step 5: Commit**

```bash
git add src/LittleMonkeyGene.Core/Projection tests/LittleMonkeyGene.Core.Tests
git commit -m "core: a nested navigation of a projection carries a filter, ordering, skip, take and count, analysed like a root query"
```

---

### Task 3: What SQLite can limit, probed on EF Core directly, and what the servers do

Run before the nested options are built, so that task 4's tests are written against what the providers do (the design note: "probed first, not assumed").

**Files:**
- Modify: `tests/LittleMonkeyGene.Core.Tests/Sales/Model.cs` (`OrderLine.Comment` (`string?`) and `OrderLine.ShipToId` (`int?`) with `OrderLine.ShipTo` (`Address?`), an optional reference to a tenant-filtered type; the seed leaves all three null) and `Sales/SalesModel.cs` (`.Reference<OrderLine, Address>("ShipTo", l => l.ShipTo!)`)
- Create: `tests/LittleMonkeyGene.Core.Tests/NestedLimitProbeTests.cs`
- Create: `tests/LittleMonkeyGene.Testing/SqlLimits.cs` (`public static class SqlLimits` with `public static bool IsLimitedInSql(string commandText)`, owning its regexes, with XML docs; see Global Constraints)

**Interfaces:**
- Produces: the probe results, recorded as a comment table at the top of `NestedLimitProbeTests` (shape → SQLite translates yes/no), which task 4's tests and task 6's `NeedsLateralJoin` follow.

- [ ] **Step 1: Write the probe tests** in plain EF Core LINQ on a `SalesDb.CreateSeeded()` context (no Core options yet), each a projection `Select(parent => new { parent.Id, Children = parent.<Collection>.….Take(1).Select(…) })` with the expression shapes Core will build:
  - a limited collection with a counted collection below it (Customers → Orders.Take(1) → `o.Lines.Count(l => l.TenantId == 1)`);
  - a limited collection with a filter using `Any` (Customers → `Orders.Where(o => o.Lines.Any(l => l.TenantId == 1 && l.Quantity > 1)).OrderBy(o => o.Id).Take(1)`);
  - a limited collection ordered by a reference's property with the guard's rank (Orders → `Lines.OrderBy(l => l.ShipTo == null || l.ShipTo.TenantId == 1 ? 0 : 1).ThenBy(l => l.ShipTo!.City).ThenBy(l => l.Id).Take(1)`);
  - a limited leaf collection with a filter and ordering (Orders → `Lines.Where(l => l.TenantId == 1).OrderBy(l => l.ProductName).ThenBy(l => l.Id).Take(1)`), expected to translate everywhere;
  - the known shape, a limited collection that selects a navigation (as `NavigationBelowCollection`).

For each shape SQLite does **not** translate, two tests:
- `On_sqlite_<shape>_does_not_translate`: `[Fact(Skip = SkipReasons.SqliteLacksApply, SkipUnless = nameof(TestProviders.IsSqlite), SkipType = typeof(TestProviders))]`; the limited query throws `InvalidOperationException` with "*APPLY*", the same query without `Take` succeeds.
- `On_servers_<shape>_is_limited_in_sql`: `[Fact(Skip = SkipReasons.ServerApplyBehaviour, SkipUnless = nameof(TestProviders.IsServer), SkipType = typeof(TestProviders))]`; with `Take` above the largest collection it gives the same rows as without (ordered in C#); with `Take(1)` at most one child per parent, and `SqlLimits.IsLimitedInSql` holds for the command.

For each shape SQLite **does** translate, one unskipped `<Shape>_is_limited_in_sql_on_every_provider` with the server assertions.

- [ ] **Step 2: Run them on every provider and fix each name and assertion to what SQLite does**

Run: `dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*NestedLimitProbeTests"`, then with `LMG_TEST_PROVIDER=sqlserver … --max-parallel-test-modules 1` and `postgres`.
Expected after renaming: PASS on every provider. Fill in the comment table. If a server does not translate a shape, stop and report it: plan 3's default (limit in SQL on servers) assumes it does.

- [ ] **Step 3: Commit**

```bash
git add tests/LittleMonkeyGene.Core.Tests
git commit -m "tests: which limited nested shapes SQLite translates, probed on EF Core, and the servers limiting all of them in SQL"
```

---

### Task 4: Filter, guarded ordering, skip and take inside the projection

**Files:**
- Create: `src/LittleMonkeyGene.Core/Projection/CollectionShape.cs`
- Modify: `src/LittleMonkeyGene.Core/Model/NavigationBinding.cs`, `NavigationBinding{TParent,TChild}.cs`
- Modify: `src/LittleMonkeyGene.Core/Projection/ProjectionBuilder.cs` (`Shape`, collection branch)
- Modify: `src/LittleMonkeyGene.Core/Guards/GuardedKey.cs`, `src/LittleMonkeyGene.Core/InProcess/QueryStep.cs` (`Ordering<TKey>.Apply`)
- Test: `tests/LittleMonkeyGene.Core.Tests/NestedOptionTests.cs`

**Interfaces:**
- Consumes: task 2's `NavigationSelection` members; task 3's probe table; `GuardSession.GuardKey(key, path) : GuardedKey` with `Rank`, `NullRank`, `MayBeNull` and `KeyBody(Type)` as on `main`.
- Produces:
  ```csharp
  // GuardedKey: the terms one ordering key orders by, in order. Rank (when not null) ascending; NullRank (when not null)
  // in the key's direction; then KeyBody(keyType) in the key's direction. Bodies are over the key's own parameters.
  internal IReadOnlyList<(Expression Body, bool Descending)> Terms(Type keyType, bool descending);

  internal sealed record CollectionShape(
      LambdaExpression? Filter,                 // hook && guarded client filter, Func<TChild, bool>; null when neither
      IReadOnlyList<OrderingTerm> Order,        // guarded client terms (per key: GuardedKey.Terms); keys are appended by the binding
      bool Ordered,                             // Order non-empty, or the navigation has Skip or Take (own or default), whatever LimitInDatabase
      int? Skip,                                // null when LimitInDatabase is false
      int? Take);                               // null when LimitInDatabase is false
  internal readonly record struct OrderingTerm(ParameterExpression Parameter, Expression Body, bool Descending);

  // NavigationBinding (abstract) / NavigationBinding<TParent, TChild>:
  internal abstract Expression ProjectCollection(Expression collection, CollectionShape shape, IReadOnlyList<string> keyNames, LambdaExpression childProjection);
  internal abstract LambdaExpression GuardFilter(GuardSession session, LambdaExpression filter, IReadOnlyList<NavigationHop> path); // session.GuardPredicate<Func<TChild, bool>>
  ```
  The old `ProjectCollection(collection, filter, childProjection, keyNames, limit)` is removed.
- `QueryStep.Ordering<TKey>.Apply` builds its steps from `GuardedKey.Terms(typeof(TKey), descending)` (the rank and null-rank bodies are `int`, the value `TKey`); its SQL and every existing ordering test stay as they are.
- Ordering rule inside `ProjectCollection`: when `Ordered`, order by the terms (each converted to `object` and closed with `OrderBy`/`OrderByDescending`/`ThenBy`/`ThenByDescending<TChild, object>` templates), then by every key name ascending; then `Skip`, then `Take` when set. Otherwise no ordering, as today. So a caller that pages in memory (`LimitInDatabase = false`) still gets the rows in a stable order. On every provider EF writes the ordering of a limited leaf collection into the `ROW_NUMBER() OVER(PARTITION BY … ORDER BY …)` window (it may repeat it in the outer `ORDER BY`), so SQL-text tests look for the terms there.
- `ProjectionBuilder.Build`'s `collectionLimit` is used as `Take` for a navigation whose `Take` is null; when `LimitInDatabase` is false, `Skip` and `Take` are left out of the shape (filter, ordering and `Ordered` stay).

- [ ] **Step 1: Write failing tests**

Arrange shared by most tests: add lines 5 "Axe" (Quantity 3, tenant 1, Comment "b", ShipTo address 2, which is Berlin and tenant 2, so hidden under tenant 1) and 6 "Chisel" (Quantity 4, tenant 1, Comment "a", no ShipTo) to order 3 with explicit keys, set line 3's ShipTo to address 1 (Amsterdam, tenant 1), then `Db.Database.ResetKeySequences(context)`. Under tenant 1 order 3 then has lines 3 "Saw", 5 "Axe", 6 "Chisel" ("Secret" stays hidden).

```csharp
[Fact]
public async Task Nested_filter_at_the_first_level()
// Tenant 1; Query<Customer>() with Customers → Orders, Filter o => o.Status == OrderStatus.Closed:
// Ann has no orders, Cid has [3].

[Fact]
public async Task Nested_filter_is_combined_with_the_hook_filters()
// Tenant 1, seed only; Query<Order>() with Orders → Lines, Filter l => l.Quantity >= 2:
// order 2 → [] ("Drill", Quantity 5, passes the client filter but is tenant 2), order 3 → ["Saw"] ("Secret" hidden),
// order 1 → [] (Hammer has Quantity 1).

[Fact]
public async Task Nested_filter_navigations_are_guarded()
// Tenant 1, seed only; Customers → Orders → Lines with Filter l => l.Order.Customer!.Address!.City == "Berlin":
// no line appears, because customer 3's address (Berlin, tenant 2) is hidden by the tenant filter at that place.

[Fact]
public async Task Nested_any_filter_is_guarded()
// Tenant 1, seed only; Customers → Orders with Filter o => o.Lines.Any(l => l.ProductName == "Secret"): no orders,
// because line 4 ("Secret", tenant 2) is hidden inside the predicate too.

[Fact]
public async Task Nested_ordering_with_skip_and_take()
// Tenant 1; Query<Order>() with Orders → Lines ordered by ProductName descending:
// order 3 with Skip 0, Take 1 → ["Saw"]; Skip 1, Take 1 → ["Chisel"]; Skip 0, no Take → ["Saw", "Chisel", "Axe"].

[Fact]
public async Task Skip_and_take_without_ordering_order_by_key()
// Tenant 1; order 3's Lines with Take 1 → line Id 3; with Skip 1, Take 1 → line Id 5.
// The captured SQL matches ROW_NUMBER\(\) OVER\(PARTITION BY [^)]*ORDER BY <alias>\.{SqlPatterns.IdentifierPattern("Id")}
// (the line key orders the window), on every provider.

[Fact]
public async Task Nested_ordering_puts_null_first_ascending_and_last_descending()
// Tenant 1; order 3's Lines ordered by Comment (string?, MayBeNull per the EF model), Take 3:
// ascending → ids [3, 6, 5]; descending → ids [5, 6, 3]. PostgreSQL alone would give [6, 5, 3] ascending without the null rank.

[Fact]
public async Task Nested_ordering_by_a_required_value_adds_no_null_rank()
// Tenant 1; order 3's Lines ordered by ProductName (required in the model), Take 3: the ORDER BY of the captured
// ROW_NUMBER() window contains no CASE (neither rank nor null rank), as root ordering by a required column adds none since #17.

[Fact]
public async Task Nested_ordering_by_a_hidden_reference_uses_the_guarded_key()
// Tenant 1; Query<Order>() with Orders → Lines ordered by l.ShipTo!.City descending:
// order 3 → ids [3, 6, 5]: line 5's ShipTo (Berlin) is hidden, so it ranks last in both directions; line 6 has none
// (missing, not hidden) and its null sorts last descending. Unguarded it would be [5, 3, 6]. Ascending → [6, 3, 5].
// The captured command's ORDER BY for lines contains a CASE expression (the rank).
// Whether this test also sets Take 3 follows task 3's probe for "ordered by a reference's property": if SQLite limits it,
// Take 3 here and the test runs everywhere; if not, no Take here (ordering alone needs no APPLY) and a second test,
// On_servers_limited_nested_ordering_by_a_hidden_reference_uses_the_guarded_key (ServerApplyBehaviour, servers only),
// sets Take 3 and expects the same order.

[Fact]
public async Task Collection_limit_is_the_default_take()
// Tenant 1; Query<Order>() with Orders → Lines carrying no Take, Project(selection, collectionLimit: 1): order 3 → [3];
// with Lines carrying Take = 2 and collectionLimit 1: order 3 → [3, 5].

[Fact]
public async Task Limit_left_to_the_caller_keeps_filter_and_ordering()
// Tenant 1; Lines with LimitInDatabase = false, Ordering by ProductName descending, Skip 1, Take 1:
// order 3 returns all three lines, in order ["Saw", "Chisel", "Axe"]; the captured projection command is not limited
// for lines (SqlLimits.IsLimitedInSql is false for it). The same without Ordering returns ids [3, 5, 6] (key order kept
// because Skip and Take were set).
```

Write the fixture data the tests need into the test class's arrange code where the seed lacks it; do not change `SalesDb`'s seed, which other tests depend on. Every test here runs on all providers unless task 3's probe makes the hidden-reference test split as described.

- [ ] **Step 2: Run to verify they fail**

Run: `dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*NestedOptionTests"`
Expected: the new tests FAIL (options ignored).

- [ ] **Step 3: Implement**

Add `GuardedKey.Terms` and move `QueryStep.Ordering<TKey>.Apply` onto it first (the in-process and GraphQL ordering tests are the guard that nothing changed). In `NavigationBinding<TParent, TChild>` add templates for `OrderByDescending<TChild, object>`, `ThenByDescending<TChild, object>` and `Skip<TChild>` beside the existing ones, implement `ProjectCollection` and `GuardFilter` as specified. In `ProjectionBuilder.Shape`'s collection branch: combine `session.FiltersAt(...)` with `binding.GuardFilter(session, navigation.Filter, path)` as `hook && client` (inline the client body onto the hook's parameter with `ParameterReplacer`); build the `OrderingTerm`s from `session.GuardKey(key, path).Terms(typeof(object), ordering.Descending)`.

- [ ] **Step 4: Run the Core and GraphQL suites**

Run: `dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*NestedOptionTests"` on all providers; then `dotnet test --project tests/LittleMonkeyGene.Core.Tests` and `dotnet test --project tests/LittleMonkeyGene.GraphQL.Tests` on all providers (the GraphQL nested-list tests limit in SQL on the servers by default).
Expected: PASS everywhere; in particular `A_collection_limit_is_applied_in_sql_after_the_filters`, `A_collection_limit_above_the_rows_changes_nothing`, the root ordering tests (`InProcessApiTests.Ordering_is_guarded`, `GuardOwnedTests`, GraphQL `PagingTests.Nullable_column_is_ordered_by_its_null_rank_first`) unchanged.

- [ ] **Step 5: Commit**

```bash
git add src/LittleMonkeyGene.Core tests/LittleMonkeyGene.Core.Tests
git commit -m "core: a nested collection is filtered, ordered by guarded keys with the root's rank and null rank, skipped and taken inside the projection's one query"
```

---

### Task 5: Nested counts beside the projected entity

**Files:**
- Create: `src/LittleMonkeyGene.Core/Projection/CountTable.cs`
- Modify: `src/LittleMonkeyGene.Core/Model/NavigationBinding.cs`, `NavigationBinding{TParent,TChild}.cs`
- Modify: `src/LittleMonkeyGene.Core/Projection/ProjectionBuilder.cs` (`Shape`)
- Test: `tests/LittleMonkeyGene.Core.Tests/NestedOptionTests.cs`

**Interfaces:**
- Produces:
  ```csharp
  internal static class CountTable
  {
      internal static object Attach(object entity, string navigation, int count); // returns entity; called inside the projection
      internal static int? Find(object entity, string navigation);              // null when no count was asked for
  }
  // NavigationBinding:
  internal abstract Expression CountCollection(Expression collection, LambdaExpression? filter); // int: Enumerable.Count<TChild>
  ```
- Like `TokenTable`: a `ConditionalWeakTable<object, …>` keyed by the projected instance; `Attach` is called through a `MethodInfo` taken from a C# expression template. `Shape` wraps the created entity once per counted navigation (before the token attach), converting back to the entity type.

- [ ] **Step 1: Write failing tests**

```csharp
[Fact]
public async Task Nested_count_ignores_skip_and_take_but_not_filters()
// Tenant 1, seed only; Customers → Orders → Lines { Count = true, Skip = 0, Take = 0 }:
// CountTable.Find(order3, "Lines") == 1 (Saw; Secret hidden), CountTable.Find(order1, "Lines") == 1, Lines lists empty.
// With Filter l => l.Quantity >= 2 added: order 1's count is 0.
// (Orders carries no Take, so no limited collection has a navigation below it.)

[Fact]
public async Task Count_is_absent_when_not_asked()
// Lines without Count → CountTable.Find(order, "Lines") is null.

[Fact]
public async Task Count_and_tokens_both_attach()
// In the Ledger test model (tests/LittleMonkeyGene.Core.Tests/Ledger): Query<Account>() with ReadsTokens and
// Postings { Count = true }: TokenTable.Find (Account.Version, a CLR token every provider has) and
// CountTable.Find(account, "Postings") both give values for the same projected instance.
```

The Ledger fixture is `LedgerDb` (a `TestDatabase` on the test provider). All three tests run on all providers.

- [ ] **Step 2: Run to verify they fail**

Run: `dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*NestedOptionTests"`
Expected: FAIL (`CountTable` missing).

- [ ] **Step 3: Implement `CountTable`, `CountCollection` and the wrapping in `Shape`**

- [ ] **Step 4: Run to verify they pass**

Run: `dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*NestedOptionTests"` on all providers, then `dotnet test --project tests/LittleMonkeyGene.Core.Tests`.
Expected: PASS on every provider.

- [ ] **Step 5: Commit**

```bash
git add src/LittleMonkeyGene.Core tests/LittleMonkeyGene.Core.Tests
git commit -m "core: a projection can count a nested collection under its filters, kept beside the projected parent"
```

---

### Task 6: `NeedsLateralJoin`, and the probed shapes through the projection

**Files:**
- Modify: `src/LittleMonkeyGene.Core/Projection/ProjectionBuilder.cs`
- Modify: `tests/LittleMonkeyGene.Core.Tests/ProjectionTests.cs`

**Interfaces:**
- Produces: `internal static bool ProjectionBuilder.NeedsLateralJoin(NavigationSelection navigation)`: true when the navigation has its own `Skip` or `Take` and limiting it in SQL needs `APPLY` / `LATERAL`, according to task 3's probes. It sees only the `NavigationSelection`, so a default `collectionLimit` is not considered; plan 3 always sets `Take` on an expanded collection. It stays the SQLite decision: it describes the shape, not the provider, and plan 3 sets `LimitInDatabase = false` on exactly those navigations only when the provider lacks `APPLY` / `LATERAL` (SQLite by default). On SQL Server and PostgreSQL every shape is limited in SQL.

- [ ] **Step 1: Write failing tests**
  - `Needs_lateral_join_matches_the_probes`: one `[Theory]` row per task 3 shape, built as `NavigationSelection`s with `Take = 1`, asserting `NeedsLateralJoin` is true exactly for the shapes SQLite did not translate, and false for every navigation without `Skip`/`Take`. It opens no database, so it runs unskipped on every provider.
  - `On_sqlite_the_projection_fails_exactly_where_a_lateral_join_is_needed` (`SkipReasons.SqliteLacksApply`, SQLite only): a `[Theory]` over the same shapes through `Project`; the read throws "*APPLY*" exactly when `NeedsLateralJoin` is true.
  - `On_servers_every_probed_shape_is_limited_through_the_projection` (`SkipReasons.ServerApplyBehaviour`, servers only): the same theory; every read succeeds with at most one child per parent and `SqlLimits.IsLimitedInSql` holds.
  - The existing pair `On_sqlite_a_limited_collection_that_selects_a_navigation_does_not_translate` / `On_servers_…_translates` stays.

- [ ] **Step 2: Implement `NeedsLateralJoin` and run**

Run: `dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*ProjectionTests"` on all providers, then `dotnet test --project tests/LittleMonkeyGene.Core.Tests`.
Expected: PASS; the SQLite-only theory skipped on the servers and the server theory skipped on SQLite.

- [ ] **Step 3: Commit**

```bash
git add src/LittleMonkeyGene.Core tests/LittleMonkeyGene.Core.Tests
git commit -m "core: NeedsLateralJoin reports which nested limits need APPLY on SQLite; the servers limit every probed shape in SQL"
```

---

### Task 7: Whole-branch verification, the CI test minimum and the findings

**Files:**
- Modify: `.github/workflows/ci.yml` (`test-provider` job, `--minimum-expected-tests`, and its comment)
- Modify: `docs/real-database-findings.md`

- [ ] **Step 1:** `dotnet build` — 0 warnings, 0 errors.
- [ ] **Step 2:** `build/test-providers.sh all` — all projects pass on SQLite, SQL Server and PostgreSQL (one provider at a time; locally SQL Server 2022 under Rosetta). Note each provider's total, passed and skipped from the run summaries (the total is the sum over every test module; Microsoft.Testing.Platform counts skipped tests, so the total is the same on every provider).
- [ ] **Step 3:** In `ci.yml`, set `--minimum-expected-tests` to the new total minus 10 (the rule the comment there states), and change the total named in the comment to the new one.
- [ ] **Step 4:** In `docs/real-database-findings.md`: the closing paragraph of "Whole suite: CI and local durations" (the current total and CI minimum) gets the new total and minimum, with one sentence on what this plan added (multi-hop, nested options, the probes); the Core rows of "Skips per provider" and the Core "Skips" table gain the new SQLite-only and server-only tests; the Core table's test counts are updated or the section says they predate this work.
- [ ] **Step 5:** `build/check-publish-warnings.sh` — clean for the trimmed and AOT publish.
- [ ] **Step 6:** Commit (`ci: the minimum expected tests follows the new total …` and `docs: …`), plus any fix-ups with the area of the code they touch.
