# Update and Delete, Plan 2: OData Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The OData adapter answers `PATCH`, `PUT` and `DELETE` on an entity addressed by key, through Core's `UpdateAsync` and `DeleteAsync`, with ETags on every entity it writes out and `If-Match` passed as the expected concurrency token.

**Architecture:** Reads of a set whose entity type has concurrency go through `ApiQuery<T>.WithConcurrencyTokens()` (plan 1), so the token is read beside each row whatever `$select` says; `ResourceWriter` turns it into `@odata.etag` and the `ETag` header. Writes get two handlers beside `InsertHandler`: `DeleteHandler` and `UpdateHandler` (`PATCH` and `PUT`). Both build Core's change list from the body through the existing descriptors, and pass `If-Match` as `expected`. `PUT` is a full change list over what OData exposes, never `ReplaceAsync`.

**Tech Stack:** .NET 11, ASP.NET Core minimal endpoints, Microsoft.OData.Core / Edm 9 (`ODataMessageReader`, `ODataUriParser`, `CoreVocabularyModel`), EF Core 11 with SQLite, xUnit v3 on Microsoft.Testing.Platform, AwesomeAssertions.

**Spec:** the vault note *Update and Delete Design* (`~/Library/Mobile Documents/iCloud~md~obsidian/Documents/little-monkey-gene-vault/Update and Delete Design.md`), sections "OData", "Concurrency" and "Testing". Plan 1 (`docs/superpowers/plans/2026-12-05-update-delete-1-core.md`) built the Core surface this plan consumes.

## Global Constraints

- Branch `feature/update-delete-adapters` from `feature/update-delete` (27ddbc3). Plan 3 (GraphQL) continues on the same branch.
- Warnings are errors, StyleCop applies, every member of a `src` project has XML documentation. `dotnet build` ends with 0 warnings after every task.
- No reflection on a request path (no `MakeGenericMethod`, `MakeGenericType`, untyped `Expression.Lambda`). `build/check-publish-warnings.sh` stays clean on the trimmed and AOT publish of the sample.
- A hidden row and a missing key answer the same: `404`, the `Problem` Core returns (`"There is no {SetName} with key {key}."`), whatever `If-Match` says.
- `ETag` format: `W/"<ConcurrencyToken.ToString()>"`. `If-Match` accepts one entity tag, weak (`W/"…"`) or strong (`"…"`), or `*`. Accepting a weak tag departs from RFC 9110's strong comparison for `If-Match`; it is OData practice, and the only tags issued are weak.
- The `OptimisticConcurrency` annotation is written although the version stays optional (spec "Non-goals": no `428`). The OASIS term reads "data modification requires the use of ETags"; the adapter accepts writes without `If-Match` all the same (Claude's call: clients learn which sets have ETags, and the spec's later option to require them needs no schema change).
- A write's `404` carries Core's message (`"There is no Accounts with key 2."`), a read's keeps the adapter's (`"No visible entity of 'Accounts' has that key."`). Both reveal nothing; aligning them is left for later.
- `PreconditionFailed` → `412` (mapped by plan 1 in `ODataErrors`).
- Database detail never reaches a client (Core already maps save failures to `Conflict` / `PreconditionFailed`).
- Writes through a navigation (`PATCH /Categories(1)/Products(5)`), `$ref`, `@odata.bind`, upserts and key changes stay out (spec "Non-goals").
- The spec's "inside `$expand`" and "`MapODataOpenApi`" lines have nothing to attach to: the adapter supports neither `$expand` nor an OpenAPI endpoint today. Nothing to build for them.
- Tests: `dotnet test --project tests/LittleMonkeyGene.OData.Tests --filter-class "*<Class>"` for one class, `dotnet test` for all.
- Commit messages: a lower-case area, a colon, a sentence; "(breaking: …)" where a public type or signature changes.
- `docs/api/` is generated; do not edit it.

## Review Focus

1. **An ETag taken from a feed** (`@odata.etag` of an entity in `GET /Accounts`) sent as `If-Match` on `PATCH /Accounts(1)`. It must be accepted, the same as the `ETag` header of a single read. Pinned in task 3 (`Etag_from_a_feed_is_accepted_by_patch`).
2. **A hidden row with an `If-Match`** (a stale or valid ETag on another tenant's row). It must be `404` with the same body as a missing key, never `412`, which would confirm the row exists. Pinned in task 2 (`Hidden_row_with_if_match_is_404_like_a_missing_key`).
3. **Two writes in a row with the ETag of the first response** (`PATCH`, then `PATCH` with the `ETag` header the first `204` sent). The second is accepted. Pinned in task 3 (`Etag_from_a_patch_response_is_accepted_by_the_next`).
4. **`PUT` on an entity with values OData cannot see** (a shadow token, a property the descriptor table leaves out). They keep their database values; only exposed properties are reset. Pinned in task 4 (`Put_keeps_what_odata_does_not_expose`).
5. **A composite key written in another order** (`LineItems(LineNo=2,OrderNo=1)`). It addresses the same row as `LineItems(OrderNo=1,LineNo=2)`: the key goes to Core in the order of the EF primary key, matched by name. Pinned in task 2 (`Composite_key_in_any_order_deletes_the_same_row`).

## File Structure

| File | Change | Responsibility |
|---|---|---|
| `src/LittleMonkeyGene.OData/Edm/ODataSchema.cs` | Modify | `HasConcurrency`, `IsConcurrencyToken`, `KeyOf` |
| `src/LittleMonkeyGene.OData/Edm/EdmModelFactory.cs` | Modify | The `OptimisticConcurrency` annotation |
| `src/LittleMonkeyGene.OData/Http/ODataRows.cs` | Create | Reads with or without tokens, as `Versioned<T>` |
| `src/LittleMonkeyGene.OData/Http/ETags.cs` | Create | Format and parse ETags; read `If-Match` |
| `src/LittleMonkeyGene.OData/Http/ResourceWriter.cs` | Modify | `@odata.etag`, the `ETag` header |
| `src/LittleMonkeyGene.OData/Http/ReadHandler.cs`, `InsertHandler.cs` | Modify | Versioned reads and read-backs |
| `src/LittleMonkeyGene.OData/Http/ODataRequestHandler.cs`, `src/LittleMonkeyGene.OData/ODataEndpointRouteBuilderExtensions.cs` | Modify | Routing of the three methods (and the route's XML docs) |
| `src/LittleMonkeyGene.OData/Edm/ODataLog.cs` | Modify | `UpdateReadBackFailed` |
| `tests/LittleMonkeyGene.OData.Tests/Http/SkeletonTests.cs` | Modify | `405` cases that are writes now |
| `src/LittleMonkeyGene.OData/Http/DeleteHandler.cs`, `UpdateHandler.cs` | Create | The writes |
| `src/LittleMonkeyGene.OData/Http/ResourceReader.cs` | Modify | Reads a body as a list of property values; insert builds on it |
| `src/LittleMonkeyGene.OData/Query/ODataQueryOptions.cs` | Modify | `RefuseAll` (moved out of `InsertHandler`) |
| `src/LittleMonkeyGene.OData/Descriptors/ODataProperty{T}.cs`, `ODataProperty{T,TValue}.cs` | Modify | `ClrValue`, `DefaultValue`, `IsValueType` |
| `src/LittleMonkeyGene.Core/Writes/Changes{T}.cs` | Modify | Internal `Add` by path |
| `tests/LittleMonkeyGene.OData.Tests/Models/Ledger.cs` | Create | Fixture with tokens and a composite key |
| `tests/LittleMonkeyGene.OData.Tests/Http/LedgerHost.cs` | Create | Hosts the fixture |
| `tests/LittleMonkeyGene.OData.Tests/Http/ETagReadTests.cs`, `DeleteTests.cs`, `PatchTests.cs`, `PutTests.cs` | Create | Tests per task |
| `samples/LittleMonkeyGene.Samples.Shop/*`, `tests/LittleMonkeyGene.OData.Tests/Smoke/SmokeScenarios.cs` | Modify | Sample token, soft delete, smoke |

---

### Task 1: ETags on everything the adapter reads

**Files:**
- Create: `tests/LittleMonkeyGene.OData.Tests/Models/Ledger.cs`, `tests/LittleMonkeyGene.OData.Tests/Http/LedgerHost.cs`, `tests/LittleMonkeyGene.OData.Tests/Http/ETagReadTests.cs`
- Create: `src/LittleMonkeyGene.OData/Http/ODataRows.cs`, `src/LittleMonkeyGene.OData/Http/ETags.cs`
- Modify: `src/LittleMonkeyGene.OData/Edm/ODataSchema.cs`, `Edm/EdmModelFactory.cs`, `Http/ResourceWriter.cs`, `Http/ReadHandler.cs`, `Http/InsertHandler.cs`
- Test: `tests/LittleMonkeyGene.OData.Tests/EdmModelFactoryTests.cs` (add)

**Interfaces:**
- Produces, the fixture (namespace `LittleMonkeyGene.OData.Tests.Models`):
  - `Account { int Id; string Name; string? Note; int? Limit; int Balance; Guid Version /* IsConcurrencyToken */; int? BranchId; List<Posting> Postings }`
  - `Branch { int Id; string Name; List<Account> Accounts }`, `Account.BranchId` with `DeleteBehavior.Restrict` (for the `409` of a delete a foreign key refuses)
  - `Posting { int Id; int AccountId; int Amount; Account Account }` with a shadow `long` property `"Stamp"` marked `IsConcurrencyToken()`
  - `LineItem { int OrderNo; int LineNo; string Text }`, key declared `HasKey(nameof(OrderNo), nameof(LineNo))` (not alphabetical on purpose)
  - `Memo { int Id; string Text }` without a concurrency token
  - `LedgerContext : DbContext` with `Accounts`, `Postings`, `LineItems`, `Memos`, `Branches`
  - Hooks: `AccountVersionStamp : IBeforeUpdate<Account>` (sets `Version = Guid.NewGuid()`); `PostingStamp : IBeforeUpdate<Posting>` (adds 1 to the shadow `Stamp` through `context.DbContext.Entry(item).Property("Stamp")`); `HiddenAccountFilter : IFilter<Account>` (hides `Name == "Hidden"`)
  - `LedgerOData.Sets`: hand-written descriptors as in `DescriptorTables.cs`. `Account` exposes every CLR property except `Note` and has the `Postings` collection; `Posting` exposes `Id`, `AccountId`, `Amount` and the `Account` reference; `LineItem`, `Memo` and `Branch` everything. `Account.Note` is left out of the table on purpose (task 4 needs a property OData does not expose).
  - Seed (`LedgerSeed.Add(LedgerContext)`): account 1 "First" (`Version` `11111111-1111-1111-1111-111111111111`, balance 10) with postings 1 (amount 5, stamp 1) and 2 (amount 7, stamp 2); account 2 "Hidden"; branch 1 "Main" holding account 1; line items (1, 2, "1-2") and (2, 1, "2-1"); memo 1 "hello".
- Produces, `LedgerHost` (namespace `LittleMonkeyGene.OData.Tests.Http`): `static Task<LedgerHost> StartAsync(Action<ApiModelBuilder>? model = null)`, `HttpClient Client`, `Task<T> InScopeAsync<T>(Func<LedgerContext, Task<T>> read)`, `IAsyncDisposable`. Same shape as `ODataTestHost`: SQLite in memory, `AddOData<LedgerContext>(() => LedgerOData.Sets)`, `MapOData<LedgerContext>("odata")`, the five sets registered (`AccountVersionStamp` and `HiddenAccountFilter` on accounts, `PostingStamp` on postings), the navigations `.Collection<Account, Posting>("Postings", a => a.Postings)` and `.Reference<Posting, Account>("Account", p => p.Account)` as `SkeletonTests` registers them, and every hook class added with `AddScoped`. `model` adds to these registrations, as in `ODataTestHost`.
- Produces, `ODataSchema`:
  - `bool HasConcurrency(ODataEntitySet set)` — the set's EF entity type has at least one `IsConcurrencyToken` property (`ConcurrencyTokens.Of`)
  - `bool IsConcurrencyToken(ODataEntitySet set, string property)`
- Produces, `ODataRows` (internal static, OData):
  - `Task<ApiResult<IReadOnlyList<Versioned<T>>>> ListAsync<T>(ApiQuery<T> query, bool versioned, CancellationToken ct)`
  - `Task<ApiResult<Versioned<T>?>> FirstOrDefaultAsync<T>(ApiQuery<T> query, bool versioned, CancellationToken ct)`
  - With `versioned`, through `query.WithConcurrencyTokens()` (it works after `Select`/`SelectMany`; Core's `InProcessUpdateDeleteTests` covers a hop); without it, the plain terminal call with each row wrapped as `new Versioned<T>(item, null)`.
- Produces, `ETags` (internal static, OData):
  - `string Format(ConcurrencyToken token)` → `W/"{token}"`
  - `ConcurrencyToken? Expected(HttpRequest request, ODataSchema schema, ODataEntitySet set)` — used from task 2 on: no `If-Match` or `*` → `null`; one entity tag → its token; `If-None-Match` present, several tags, a malformed tag, or a tag on a set without concurrency → `ODataRequestException.BadRequest` with the messages in task 2.
- Produces, `ResourceWriter`: `WriteFeedAsync<T>` and `WriteEntityAsync<T>` take `IReadOnlyList<Versioned<T>>` / `Versioned<T>` instead of `T`. Each resource gets `ODataResource.ETag = ETags.Format(token)` when the token is not null; `WriteEntityAsync` also sets the `ETag` response header.

- [ ] **Step 1: Write the failing tests** in `ETagReadTests` (against `LedgerHost`):
  - `Key_read_sends_the_etag_header_and_annotation` — `GET /odata/Accounts(1)`: header `ETag` equals `W/"…"`, and the body's `@odata.etag` equals the header's value.
  - `Feed_carries_an_etag_per_entity` — `GET /odata/Accounts`: every element of `value` has `@odata.etag`.
  - `Etag_survives_select` — `GET /odata/Accounts(1)?$select=Name`: no `Version` property in the body, `@odata.etag` and `ETag` present and equal to the unselected read's.
  - `Shadow_token_gives_an_etag` — `GET /odata/Postings(1)` and `GET /odata/Postings(2)`: both have ETags, and they differ (stamps 1 and 2).
  - `Navigation_reads_carry_etags` — `GET /odata/Accounts(1)/Postings` has `@odata.etag` on each element; `GET /odata/Postings(1)/Account` sends the `ETag` header equal to `GET /odata/Accounts(1)`'s.
  - `Set_without_concurrency_has_no_etag` — `GET /odata/Memos(1)`: no `ETag` header, no `@odata.etag`.
  - `Insert_response_carries_the_etag` — `POST /odata/Accounts` with `{"Name":"New","Balance":0}`: `201`, `ETag` header and `@odata.etag` present.
  - In `EdmModelFactoryTests`: `Concurrency_annotation_lists_exposed_tokens` — `$metadata` of the ledger has `Org.OData.Core.V1.OptimisticConcurrency` on `Accounts` with the one path `Version`; on `Postings` with an empty collection (its token is a shadow property OData cannot name); none on `Memos`.
- [ ] **Step 2: Run them** — `dotnet test --project tests/LittleMonkeyGene.OData.Tests --filter-class "*ETagReadTests"`. Expected: compile errors for `LedgerHost` until the fixture is in, then failures on the missing ETags.
- [ ] **Step 3: Implement.** `ODataSchema` reads the tokens from `ExposedEntity.EntityType`. `ReadHandler` (set, key, reference and collection navigation) and `InsertHandler`'s read-back go through `ODataRows` with `versioned: schema.HasConcurrency(childSet)`. `EdmModelFactory` calls `_edm.SetOptimisticConcurrencyAnnotation(edmSet, properties, EdmVocabularyAnnotationSerializationLocation.Inline)` per set with concurrency. `properties` are the token properties when every one of them is exposed, and empty otherwise (the Core vocabulary reads an empty collection as "computed in a way the service does not describe").
- [ ] **Step 4: Run the tests** — the class from step 1, `--filter-class "*EdmModelFactoryTests"`, then `dotnet test --project tests/LittleMonkeyGene.OData.Tests`. Expected: PASS; existing read and insert tests unchanged.
- [ ] **Step 5: Commit** — `odata: ETags on every entity read or written out, and the OptimisticConcurrency annotation`.

### Task 2: Routing, preconditions and `DELETE`

**Files:**
- Create: `src/LittleMonkeyGene.OData/Http/DeleteHandler.cs`, `tests/LittleMonkeyGene.OData.Tests/Http/DeleteTests.cs`
- Modify: `src/LittleMonkeyGene.OData/ODataEndpointRouteBuilderExtensions.cs`, `Http/ODataRequestHandler.cs`, `Http/ETags.cs`, `Http/InsertHandler.cs`, `Query/ODataQueryOptions.cs`, `Edm/ODataSchema.cs`, `tests/LittleMonkeyGene.OData.Tests/Http/SkeletonTests.cs`
- Modify: `src/LittleMonkeyGene.OData/Descriptors/ODataProperty{T}.cs`, `ODataProperty{T,TValue}.cs`

**Interfaces:**
- Consumes: `ETags.Expected`, `ODataSchema.HasConcurrency` (task 1); `ApiCaller<TContext>.DeleteAsync<T>(object key, ConcurrencyToken? expected, CancellationToken)` (plan 1).
- Produces:
  - `ODataProperty<T>.ClrValue(object? value) : object?` (abstract; `ODataProperty<T,TValue>` returns its private `Convert(value)` boxed, with the same `400` message)
  - `ODataSchema.KeyOf<T>(ODataEntitySet<T> set, KeySegment key) : object` — each part converted with `ClrValue`, ordered by `IEntityType.FindPrimaryKey()!.Properties` and matched by name; a single value for a one-part key, an `object[]` otherwise (the convention of `ApiCaller.DeleteAsync`)
  - `ODataQueryOptions.RefuseAll(HttpRequest request, string method)` — the loop now in `InsertHandler` (`"The query option '{name}' is not supported on {method}."`); insert calls it with `"POST"`
  - `DeleteHandler.DeleteAsync<TContext>(ODataRequest<TContext> request)` with a set visitor as `InsertHandler.Inserter`

- [ ] **Step 1: Write the failing tests** in `DeleteTests`:
  - Ledger: `Delete_answers_204_and_removes_the_row` (`DELETE /odata/Memos(1)`; the row is gone).
  - Ledger: `Delete_with_current_etag_succeeds` (ETag from `GET /odata/Accounts(1)` as `If-Match`; `204`).
  - Ledger: `Delete_with_stale_etag_is_412` (`If-Match: W/"<token of other values>"`, built by reading the account, then updating `Version` directly in the database; `412`, code `PreconditionFailed`, row still there).
  - Ledger: `If_match_star_deletes_without_a_check` (`204`).
  - Ledger: `Missing_key_is_404` (`DELETE /odata/Memos(99)`, message `"There is no Memos with key 99."`).
  - Ledger: `Hidden_row_with_if_match_is_404_like_a_missing_key` — `DELETE /odata/Accounts(2)` with a well-formed but stale ETag and `DELETE /odata/Accounts(99)` with the same ETag: both `404`, and the two bodies are equal after replacing the key in the message.
  - Ledger: `Composite_key_in_any_order_deletes_the_same_row` — `DELETE /odata/LineItems(LineNo=2,OrderNo=1)` removes the row `Text == "1-2"` and leaves `"2-1"`.
  - Ledger: `Malformed_if_match_is_400` — headers set with `TryAddWithoutValidation` (`HttpClient` refuses them otherwise): `If-Match: W/"not a token"` and the unquoted `If-Match: abc` → `400`, message `"The If-Match header is not an ETag this service issued."`; `If-Match: "a", "b"` → `400`, message `"The If-Match header must hold one ETag or *."`.
  - Ledger: `If_match_on_a_set_without_etags_is_400` — `DELETE /odata/Memos(1)` with any well-formed ETag → `400`, message `"The entity set 'Memos' has no ETags; If-Match must be * or left out."`.
  - Ledger: `If_none_match_is_400` — `If-None-Match: *` on `DELETE` → `400`, message `"If-None-Match is not supported."`.
  - Ledger: `Query_option_on_delete_is_400` — `DELETE /odata/Memos(1)?$select=Text` → `400`, message `"The query option '$select' is not supported on DELETE."`.
  - Ledger: `Write_methods_on_a_set_are_405` — `DELETE`, `PATCH`, `PUT` on `/odata/Memos` → `405` with `Allow: GET, POST`.
  - Ledger: `Post_on_a_key_is_405` — `POST /odata/Memos(1)` → `405` with `Allow: GET, DELETE` (one constant, `KeyMethods`, lists the methods built so far; tasks 3 and 4 extend it and this test to `GET, PATCH, DELETE` and `GET, PATCH, PUT, DELETE`).
  - Ledger: `Delete_refused_by_a_foreign_key_is_409` — `DELETE /odata/Branches(1)` (account 1 still refers to it) → `409`, code `Conflict`, message `"The change conflicts with data the database holds, such as a duplicate key or a row that still refers to this one."`.
  - Ledger: `Write_through_a_navigation_is_400` — `DELETE /odata/Accounts(1)/Postings(1)` → `400`, message `"Writes through a navigation are not supported; address the entity through its own entity set."`. The same answer for any longer path holding a key (`/Accounts(1)/Postings`, `/Accounts(1)/Postings/$count`), on purpose.
  - Sample (`ShopFactory`): `Delete_of_another_tenants_product_is_404` (tenant 1 deleting a tenant 2 product id answers as a missing key; the row is still there).
- [ ] **Step 2: Run them** — `--filter-class "*DeleteTests"`. Expected: `405` for every write method (the route does not accept them yet).
- [ ] **Step 3: Implement.** The route accepts `PATCH`, `PUT` and `DELETE` beside `GET` and `POST`. In `DispatchAsync`: a path of exactly `[EntitySetSegment, KeySegment]` with one of the three methods goes to the write handlers (`DELETE` here; `PATCH` and `PUT` are not routed to a handler yet and take the key path's `405` with `Allow` from `KeyMethods`); a longer path holding a `KeySegment` and one of them is the navigation `400`; an entity set with one of them is `405 GET, POST`; a key path with any other non-`GET` method is `405` with `Allow` from `KeyMethods`. `DeleteHandler` refuses query options, reads `ETags.Expected`, converts the key, and calls `DeleteAsync`; success is `204` with `OData-Version`, a problem goes through `ODataErrors.WriteProblemAsync`. A body on `DELETE` is ignored.
- [ ] **Step 4: Run the tests** — the class from step 1, then `dotnet test --project tests/LittleMonkeyGene.OData.Tests`. Expected: PASS. In `SkeletonTests`, `Other_methods_are_405` sends `DELETE /odata/Products(1)`, which is now a delete: retarget it to `OPTIONS`; the `/odata/Products(1)` row of `Post_outside_an_entity_set_is_405_allowing_get` now expects `Allow` from `KeyMethods`. No other existing test changes.
- [ ] **Step 5: Commit** — `odata: DELETE by key with If-Match, and routing of the write methods`.

### Task 3: `PATCH`

**Files:**
- Create: `src/LittleMonkeyGene.OData/Http/UpdateHandler.cs`, `tests/LittleMonkeyGene.OData.Tests/Http/PatchTests.cs`
- Modify: `src/LittleMonkeyGene.OData/Http/ResourceReader.cs`, `Http/ODataRequestHandler.cs`, `Edm/ODataLog.cs`, `src/LittleMonkeyGene.Core/Writes/Changes{T}.cs`
- Test: `tests/LittleMonkeyGene.Core.Tests/ChangesTests.cs` (add)

**Interfaces:**
- Consumes: `ODataSchema.KeyOf`, `ETags`, `ODataRows` (tasks 1–2); `ApiCaller<TContext>.UpdateAsync<T>(object key, Action<Changes<T>> changes, ConcurrencyToken? expected, CancellationToken)` returning `ApiResult<Versioned<T>>` (plan 1).
- Produces:
  - Core: `internal Changes<T> Add(IReadOnlyList<string> path, object? value)` — the same duplicate check and message as `Set` (`"The property '{path}' is already set."`); `Set` calls it.
  - `ResourceReader.ReadValuesAsync<T>(HttpContext http, ODataSchema schema, ODataEntitySet<T> set, IEdmEntitySetBase edmSet, long maxBodySize, bool update) : Task<IReadOnlyList<(ODataProperty<T> Property, object? Value, bool IsKey)>>` — the body's properties, each checked (unknown, set by the server, not writable, `null` for a non-nullable type) and converted to its CLR type with `ClrValue`, in body order. With `update`, a key property skips the set-by-the-server check (EF marks every single integer or `Guid` key generated on add) and comes back with `IsKey` for the URL comparison; the navigation message ends "(deep updates and @odata.bind are not supported)" instead of naming insert. `ReadAsync` (insert) builds its item from this list with `update: false`; its behaviour and messages are unchanged.
  - `ODataLog.UpdateReadBackFailed(ILogger, Exception, string set, string location)` — next free event id, "OData update of {Set} at {Location} committed, but reading it back failed; answered with 204."
  - `UpdateHandler.UpdateAsync<TContext>(ODataRequest<TContext> request, bool replace)` — `replace: false` is `PATCH`; task 4 adds `true`.

- [ ] **Step 1: Write the failing tests** in `PatchTests`:
  - Ledger: `Patch_changes_the_given_properties_only` — `PATCH /odata/Accounts(1)` `{"Balance":20}`: `204`, database `Balance == 20`, `Name == "First"`, `Version` changed (the stamp hook ran).
  - Ledger: `Patch_sends_the_new_etag` — the `204` has an `ETag` header equal to the one `GET /odata/Accounts(1)` gives afterwards.
  - Ledger: `Etag_from_a_patch_response_is_accepted_by_the_next` — two `PATCH`es, the second with the first's `ETag` header as `If-Match`: both `204`.
  - Ledger: `Etag_from_a_feed_is_accepted_by_patch` — `If-Match` taken from `@odata.etag` of account 1 in `GET /odata/Accounts`: `204`.
  - Ledger: `Stale_etag_is_412_and_changes_nothing` — `412`, `Balance` unchanged.
  - Ledger: `Shadow_token_patch_checks_the_stamp` — `PATCH /odata/Postings(1)` `{"Amount":6}` with the ETag from a read: `204`; again with the same (now stale) ETag: `412`.
  - Ledger: `Return_representation_answers_200_with_the_entity` — `Prefer: return=representation`: `200`, `Preference-Applied: return=representation`, body `Balance == 20`, `ETag` header equal to the body's `@odata.etag`.
  - Ledger: `Representation_of_a_row_the_caller_no_longer_sees_is_204` — `PATCH /odata/Accounts(1)` `{"Name":"Hidden"}` with `Prefer: return=representation`: `204`, the database has the new name.
  - Ledger: `Key_in_body_must_match_the_url` — `{"Id":1,"Balance":3}` is accepted (`204`); `{"Id":5,"Balance":3}` → `400`, message `"The key property 'Id' in the body does not match the key in the URL."`.
  - Ledger: `Round_trip_of_a_read_is_accepted` — the JSON body of `GET /odata/Accounts(1)` (with `@odata.context`, `@odata.etag` and `Id`), `Balance` edited, sent back as `PATCH` with its ETag: `204`. If ODataLib's reader refuses the annotations, the reader skips instance annotations; the test pins whichever answer is chosen.
  - Ledger: `Odata_bind_in_body_is_400` — `{"Account@odata.bind":"Accounts(1)"}` on `PATCH /odata/Postings(1)` → `400`.
  - Ledger: `Token_in_body_is_400` — `{"Version":"33333333-3333-3333-3333-333333333333"}` → `400`, message `"The property 'Version' is a concurrency token; send its ETag in If-Match instead."`.
  - Ledger: `Empty_body_touches_the_row` — `{}`: `204`, `Version` changed by the hook, other values unchanged.
  - Ledger: `Null_for_non_nullable_is_400` — `{"Name":null}` → `400`, message `"The property 'Name' cannot be null."`.
  - Ledger: `Navigation_in_body_is_400` — `{"Postings":[]}` → `400` (the reader's existing message).
  - Ledger: `Missing_content_type_is_415`.
  - Sample: `Validation_hook_rejects_the_update` — `PATCH /odata/Products(<tenant 1 id>)` `{"Price":-1}` → `400`, message `"The price cannot be negative."`, price unchanged.
  - Sample: `Patch_of_another_tenants_product_is_404`.
  - Core, `ChangesTests`: `Add_refuses_a_path_set_twice`.
- [ ] **Step 2: Run them** — `--filter-class "*PatchTests"`. Expected: `405` (task 2 left `PATCH` unrouted).
- [ ] **Step 3: Implement.** `UpdateHandler` refuses query options, reads `ETags.Expected`, converts the key, then reads the body. A key property in the body is compared with the URL key (`Equals` of the CLR values) and left out of the change list; a token property is refused as above. Every other value becomes `Add([descriptor.Name], value)`. Success: `204` with `OData-Version` and, when the result carries a token, the `ETag` header. With `Prefer: return=representation` the entity is re-read through `ODataRows.FirstOrDefaultAsync(caller.Query<T>().Where(ReadHandler.ByKey(...)), versioned, ct)` and written with `200` and `Preference-Applied`. A row the caller can no longer see is `204`, and so is a re-read that throws (logged with `ODataLog.UpdateReadBackFailed`: the write has committed).
- [ ] **Step 4: Run the tests** — the classes from step 1, then `dotnet test`. Expected: PASS; `InsertTests` unchanged. Extend `KeyMethods` and `Post_on_a_key_is_405` to `GET, PATCH, DELETE`.
- [ ] **Step 5: Commit** — `odata: PATCH by key through UpdateAsync, with ETags and return=representation`.

### Task 4: `PUT`

**Files:**
- Modify: `src/LittleMonkeyGene.OData/Http/UpdateHandler.cs`, `Http/ODataRequestHandler.cs`, `Edm/ODataSchema.cs`, `Descriptors/ODataProperty{T}.cs`, `Descriptors/ODataProperty{T,TValue}.cs`
- Create: `tests/LittleMonkeyGene.OData.Tests/Http/PutTests.cs`

**Interfaces:**
- Consumes: `UpdateHandler.UpdateAsync(request, replace)` (task 3).
- Produces: `ODataProperty<T>.DefaultValue : object?` (`default(TValue)` boxed), `ODataProperty<T>.IsValueType : bool` (`typeof(TValue).IsValueType`), and `ODataSchema.IsGenerated(ODataEntitySet set, string property) : bool` (`ValueGenerated != Never` on the EF property, the rule Core refuses changes by; `IsSetByServer` covers only on-add and computed values).

- [ ] **Step 1: Write the failing tests** in `PutTests`:
  - Ledger: `Put_sets_absent_nullable_and_value_properties_to_their_defaults` — seed account 1 with `Balance 10` and `Limit 5`; `PUT /odata/Accounts(1)` `{"Name":"Renamed"}`: `204`, `Name == "Renamed"`, `Balance == 0`, `Limit == null`.
  - Ledger: `Put_without_a_required_string_is_400` — `PUT /odata/Accounts(1)` `{"Balance":3}` → `400`, message `"The property 'Name' cannot be left out of a PUT: it has no default."`; nothing changed.
  - Ledger: `Put_keeps_what_odata_does_not_expose` — set `Note` to `"kept"` in the database; `PUT /odata/Accounts(1)` `{"Name":"N","Balance":1}`: `Note` is still `"kept"`. Then `PUT /odata/Postings(1)` `{"AccountId":1,"Amount":9}`: the shadow `Stamp` is the old value plus one (the hook), not reset to 0.
  - Ledger: `Put_with_etag_and_stale_etag` — current ETag `204`, stale `412`.
  - Ledger: `Put_on_composite_key` — `PUT /odata/LineItems(OrderNo=1,LineNo=2)` `{"Text":"new"}`: `204`, `Text == "new"`.
  - Ledger: `Put_key_mismatch_is_400` (same message as `PATCH`).
  - Ledger: `Put_with_the_key_in_the_body` — `PUT /odata/Accounts(1)` `{"Id":1,"Name":"N","Balance":1}`: `204` (the identity key is compared, not refused as set by the server).
- [ ] **Step 2: Run them** — `--filter-class "*PutTests"`. Expected: `405`.
- [ ] **Step 3: Implement.** With `replace`, after the body checks of task 3, every exposed property that is writable (`CanWrite`), not a key, not generated (`IsGenerated`) and not a concurrency token joins the change list: the body's value when present; otherwise `null` when its EDM type is nullable, `DefaultValue` when `IsValueType`, and otherwise the `400` above. Route `PUT` to it; `KeyMethods` and `Post_on_a_key_is_405` become `GET, PATCH, PUT, DELETE`.
- [ ] **Step 4: Run the tests** — the class from step 1, then `dotnet test`. Expected: PASS.
- [ ] **Step 5: Commit** — `odata: PUT by key as a full change list over the exposed properties`.

### Task 5: Sample, smoke list, publish checks and docs

**Files:**
- Modify: `samples/LittleMonkeyGene.Samples.Shop/Shop.cs`, `Hooks.cs`, `ShopSeed.cs`, `CompiledModels/*` (regenerated)
- Modify: `tests/LittleMonkeyGene.OData.Tests/Smoke/SmokeScenarios.cs`
- Modify: `README.md` (writes section), vault *Update and Delete Design* (status) and *OData Adapter Design* (writes)

**Interfaces:**
- Produces, the sample (plan 3's smoke and parity tests use it):
  - `Supplier` gains `bool Archived` and a shadow `Guid` property `"Version"` marked `IsConcurrencyToken()`.
  - `SupplierVersionStamp : IAroundInsert<Supplier>, IBeforeUpdate<Supplier>` sets the shadow `Version` to `Guid.NewGuid()` through `context.DbContext.Entry(item)`: on insert after `next` has staged the entity (a before-insert step runs while the entity is not tracked yet), on update before staging.
  - `SupplierArchive : IAroundDelete<Supplier>` sets `Archived = true` and does not call `next` (the soft delete the spec names).
  - `ArchivedSupplierFilter : IFilter<Supplier>` hides `Archived` suppliers.

- [ ] **Step 1: Write the failing smoke scenarios** (data scenarios, so they also run in process through `InProcessSmokeTests`): insert a supplier with code `smoke-{Guid}`; `GET` it and keep its `ETag`; `PATCH` its name with that `If-Match` (`204`); the same `If-Match` again (`412`); `DELETE` it with the new `ETag` (`204`); `GET` it (`404`, archived and hidden). A second inserted supplier gets a different `ETag` (the insert stamp took). `SmokeScenarios` gains `PatchAsync` and `DeleteAsync` helpers that can send `If-Match`, beside its `GET` and `POST` helpers.
- [ ] **Step 2: Run them** — `--filter-class "*InProcessSmokeTests"`. Expected: FAIL (no token, no soft delete).
- [ ] **Step 3: Implement the sample changes**, then regenerate the compiled model: `dotnet tool run dotnet-ef dbcontext optimize --project samples/LittleMonkeyGene.Samples.Shop --nativeaot --output-dir CompiledModels --namespace LittleMonkeyGene.Samples.Shop.CompiledModels`. Only the supplier files and the model id may change beyond the new properties.
- [ ] **Step 4: Run** `dotnet test` (all projects; the sample's startup cascade check must pass, suppliers have no relationships) and the trimmed publish check: `dotnet publish samples/LittleMonkeyGene.Samples.Shop -c Release -r osx-arm64 --self-contained -p:PublishTrimmed=true -o /tmp/lmg-trim 2>&1 | tee /tmp/lmg-trim.log && build/check-publish-warnings.sh /tmp/lmg-trim.log`. Expected: PASS, "No trim or AOT warnings." Then seed and start it as `ci.yml`'s `publish-trimmed` job does: `dotnet run --project samples/LittleMonkeyGene.Samples.Shop -- --seed /tmp/lmg-shop.db`, then `ConnectionStrings__Shop="Data Source=/tmp/lmg-shop.db" /tmp/lmg-trim/LittleMonkeyGene.Samples.Shop --urls http://127.0.0.1:5199`, and run `ODATA_SMOKE_URL=http://127.0.0.1:5199 dotnet test --project tests/LittleMonkeyGene.OData.Tests --filter-class "*PublishedSmokeTests"`. Expected: PASS.
- [ ] **Step 5: Update the README and the vault notes** (status: `core and OData built (plans 1 and 2); GraphQL not built`). Full `dotnet build`, 0 warnings.
- [ ] **Step 6: Commit** — `samples, docs: a versioned, soft-deleted supplier and the OData write smoke list` (the vault separately in its own repository).
