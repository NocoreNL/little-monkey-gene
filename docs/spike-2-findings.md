# Spike 2 findings: the GraphQL adapter

Date: 2026-12-04. Stack: .NET SDK 11.0.100, EF Core 11.0.0 (SQLite), HotChocolate.AspNetCore 16.7.8 (the latest stable 16.x on nuget.org on this date; 16.8.0 exists only as previews), Autofac.Extensions.DependencyInjection 11.0.2, xUnit v3 4.0.3, AwesomeAssertions 9.6.0. Built on macOS arm64; the publish jobs were run locally with `-r osx-arm64` and are written for `linux-x64` on `ubuntu-latest` in CI.

The first half of this document is the result of the spike. The second half ("Probe results") is the record of the throwaway probes that came first and set the course (`samples/Probes/GraphQLProbes`, removed once its results were recorded here).

## Answers to the four questions

1. **Fit: yes.** Hot Chocolate types built at startup from `IModel` through the dynamic schema API (`ITypeModule`, `ObjectTypeConfiguration`, `ObjectType.CreateUnsafe`) carry every read and write through the typed in-process API. Root lists, key lookups, `where`, `order`, cursors, `totalCount` and the insert mutation each run as pipeline operations (`ApiQuery<T>`, `InsertAsync`) on the request's caller, so the guard rewriter, read authorization, filters and insert hooks apply exactly as for OData and in-process callers. The parity tests (`tests/LittleMonkeyGene.GraphQL.Tests/Parity`) ask the same four questions through OData, GraphQL and the in-process API and get the same keys in the same order, held against an EF oracle with the filters written out. **Nested selections fit too**, through a protocol-neutral selection in Core (`EntitySelection`) that Core turns into one guarded projection: collection navigations get the target's filters as `Where`, references become `guard ? new T { ... } : null`, keys are always projected, every reached type is authorized, and the depth limit is checked before any hook runs. EF Core 11 translates it into one SQL statement (see "What the projection's SQL looks like"). Hot Chocolate's data middleware is not used anywhere. A search of `src/LittleMonkeyGene.GraphQL` and `src/LittleMonkeyGene.Core` for `MakeGeneric`, `Activator.`, `GetMethod(`, `GetProperty(`, `GetField(`, `GetConstructor(`, `.Compile()`, `UseProjection`, `UseFiltering`, `UseSorting`, `UsePaging`, `AddFiltering`, `AddSorting` and `AddProjections` finds nothing. Members come from compiler-written templates, closed generic methods from templates inside generic classes (`NavigationBinding<TParent, TChild>`), and argument values reach EF as parameters through Core's `Literals`. Both packages build with `IsAotCompatible` and without a trim or AOT suppression.
2. **Containers: yes, with nothing extra.** Under `AutofacServiceProviderFactory` the sample's `Program` and the test host build Hot Chocolate's schema services, the type module, the request interceptor and our hooks with no registration beyond what they do under Microsoft DI. `AddApplicationService` is not needed: the adapter takes services from `HttpContext.RequestServices`, and the generated schema uses `DefaultQueryDependencyInjectionScope = Request`, so host fields get the same scope. The read, nesting and insert tests run three times (Microsoft DI, Autofac, Autofac with an `IDbContextFactory`), plus OData reads and inserts on Autofac. No difference was found, so nothing is pinned as Autofac-specific.
3. **Parallel fields: yes, and the adapter serialises.** `SchemaOptions.DefaultResolverStrategy` is `Parallel`: the probe's two async root fields started in the same millisecond on different threads. Without an `IDbContextFactory` the adapter runs every operation of a request (the page, `totalCount`, a payload re-read, a lookup) one after another behind one asynchronous lock per request. A singleton hook that counts how many calls are inside it at once sees at most one across 60 calls from 20 requests, and taking the lock out makes the same test fail with an EF concurrency error. With a factory each operation gets its own context and the lock is not taken. Hot Chocolate's execution strategy is left alone, so host fields keep running in parallel.
4. **Trimming and AOT.**
   - **Hot Chocolate 16.7.8 does not build its schema in a trimmed or Native AOT app unless `HotChocolate.Types` and `HotChocolate.CostAnalysis` are rooted.** Issue #10566 is not the whole story: plain trimming fails the same way, and no warning points at it. The package ships `buildTransitive/LittleMonkeyGene.GraphQL.props` with the two `TrimmerRootAssembly` items; the sample, which uses project references, carries them itself.
   - With them, a **trimmed** publish of the sample works end to end: all 9 runnable GraphQL smoke scenarios and all 18 runnable OData scenarios pass against the published binary. Our assemblies produce no trim warnings.
   - Under **Native AOT** the schema builds and introspection works. Every data query fails in EF exactly as spike 1 found (`Query wasn't precompiled and dynamic code isn't supported with NativeAOT.`); the adapter logs it and answers a field error with `INTERNAL` and no detail.

## Trimmed and Native AOT publish of the sample

### How the sample is published

As in spike 1 (compiled model under `COMPILED_MODEL`, `--seed` from a JIT run, the published binary started on the seeded file). The GraphQL endpoint adds:

- **Rooting.** `samples/LittleMonkeyGene.Samples.Shop/LittleMonkeyGene.Samples.Shop.csproj` has `<TrimmerRootAssembly Include="HotChocolate.Types" />` and `<TrimmerRootAssembly Include="HotChocolate.CostAnalysis" />`. A project reference does not import a package's `buildTransitive` props, so the sample states them itself; a host that installs `LittleMonkeyGene.GraphQL` as a package gets them from the package.
- **Introspection.** Hot Chocolate turns introspection off outside the Development environment. The sample calls `.DisableIntrospection(false)` on the builder `AddShopContextGraphQL` returns, so clients and the smoke tests can read the schema from the published (Production) binary.
- **CI.** The existing jobs `publish-trimmed` and `publish-aot` publish the same sample, which carries both endpoints; no job was added. Each runs the OData smoke tests and then `dotnet test --project tests/LittleMonkeyGene.GraphQL.Tests --filter-class "*PublishedSmokeTests"` with `GRAPHQL_SMOKE_URL` (and `GRAPHQL_SMOKE_AOT=1`). The wait loop still polls `/odata/$metadata`: the GraphQL schema is built by a hosted service at host start, so a schema that does not build stops the host before that answers. The AOT job's check that the log holds EF's "Query wasn't precompiled" now covers both endpoints' refusals.
- **Smoke scenarios** (`tests/LittleMonkeyGene.GraphQL.Tests/Smoke`): one abstract class with the spec's list, run in process (`InProcessSmokeTests`, on the same seed) and against the published binary (`PublishedSmokeTests`, skipped unless `GRAPHQL_SMOKE_URL` is set).
  - Trimmed (gating): introspection; a root list with `where`, `order` and cursor paging to the end (100, 100, 48); a key lookup, with another tenant's key reading as null; a composite key; two-level nesting with a filter on each level; a hidden and a missing optional reference (`replacedBy`); `totalCount` (250); `createProduct` with the tenant rule; the tenant from the callback.
  - The nesting scenario: `products { category { products } }` keeps tenant 2's drill out at level 2; `stockLevels { product { category } }` as tenant 2 reads tenant 1's hammer and the retired rake as null at level 1 and the lantern's archived category as null at level 2.
  - The insert scenario creates a product as tenant 3, checks the payload's re-read, reads it back as tenant 3 and as tenant 1 (null), and checks that `tenantId: 1` from tenant 3 is `INVALID`. The tenant scenario: tenant 2 sees its two products, `X-Tenant: abc` is `INVALID_ARGUMENT`, no header is `INTERNAL`.
  - Under `GRAPHQL_SMOKE_AOT=1` only introspection and one data query run; the query must answer `INTERNAL` with `products: null`.

### Results (local, `-r osx-arm64`)

| Publish | Output | GraphQL smoke | OData smoke |
|---|---|---|---|
| Trimmed | 62 MB folder (198 files) | 9 passed, 1 skipped (the AOT scenario); run again on the same database, 9 passed | 18 passed, 1 skipped |
| Native AOT | 68 MB binary | 2 passed (introspection; the data query answers `INTERNAL`), 8 skipped | 3 passed, 16 skipped |

The AOT binary's log has EF's "Query wasn't precompiled" from both endpoints (`GraphQL field products failed` and `OData request GET /odata/Products failed`).

### The warning gate

`build/check-publish-warnings.sh` accepts, besides spike 1's list, the namespaces `HotChocolate.`, `GreenDonut.` (Hot Chocolate's DataLoader library), `ChilliCream.Nitro.` and `Yarp.`. Of these, only Hot Chocolate (including GreenDonut) warns. Nitro and YARP raise none in either publish; they are listed because they ship with Hot Chocolate. Any warning located in `src/` or `samples/`, or about a member outside the listed namespaces, still fails the job.

The sample's `WarningsNotAsErrors` gained one code, `IL3000` (Hot Chocolate's `XmlDocumentationFileResolver.GetXmlDocumentationPath` reads `Assembly.Location`; Native AOT only, and an error that stopped the first AOT publish). Every other code Hot Chocolate raises was already in the list for EF; the comments now name Hot Chocolate where it raises them.

### Final warning baselines

Distinct warnings from the publish logs, attributed by the owning method's namespace as in spike 1.

Trimmed publish: 503 distinct, none in hand-written code.

| Assembly | Count | Codes |
|---|---|---|
| EF Core (Microsoft.EntityFrameworkCore*, incl. its shared helpers) | 450 | IL2026 x66, IL2055 x2, IL2060 x105, IL2062 x8, IL2067 x40, IL2069 x7, IL2070 x4, IL2071 x2, IL2072 x127, IL2073 x1, IL2074 x2, IL2075 x21, IL2076 x10, IL2077 x1, IL2081 x3, IL2087 x10, IL2090 x6, IL2091 x13, IL2092 x6, IL2093 x4, IL2111 x12 |
| Hot Chocolate (incl. GreenDonut) | 48 | IL2055 x1, IL2060 x2, IL2067 x8, IL2070 x5, IL2071 x1, IL2072 x8, IL2075 x13, IL2087 x10 |
| Microsoft.OData.Core / Edm | 5 | IL2026 x1, IL2070 x3, IL2072 x1 |
| ChilliCream.Nitro, Yarp | 0 | |
| LittleMonkeyGene.Core, .OData, .GraphQL, the sample | 0 | |

Native AOT publish: 671 distinct, none in hand-written code (EF's generated compiled model has its one IL3050, as in spike 1); no ILC "will always throw" lines.

| Assembly | Count | Codes |
|---|---|---|
| EF Core (incl. SQLite's `SpatialiteLoader`) | 602 | IL2026 x66, IL2046 x3, IL2055 x2, IL2060 x93, IL2062 x4, IL2067 x18, IL2069 x2, IL2070 x4, IL2071 x2, IL2072 x67, IL2074 x2, IL2075 x19, IL2076 x9, IL2081 x3, IL2087 x5, IL2090 x4, IL2091 x6, IL2092 x2, IL2093 x1, IL2111 x12, IL3002 x1, IL3050 x272, IL3051 x5 |
| Hot Chocolate (incl. GreenDonut) | 61 | IL2055 x1, IL2060 x2, IL2067 x8, IL2070 x5, IL2071 x1, IL2072 x8, IL2075 x13, IL2087 x10, IL3000 x1, IL3002 x1, IL3050 x11 |
| Microsoft.OData.Core / Edm | 6 | IL2026 x1, IL2070 x3, IL2072 x1, IL3050 x1 |
| Microsoft.Extensions.DependencyModel | 1 | IL3002 x1 |
| EF's generated compiled model (in the sample) | 1 | IL3050 x1 (`ProductEntityType.Create`, `Enum.GetValues(Type)`) |
| ChilliCream.Nitro, Yarp | 0 | |
| LittleMonkeyGene.Core, .OData, .GraphQL, the sample | 0 | |

Compared with spike 1, EF's and OData's counts are unchanged (450 and 5 trimmed, 602 and 6 AOT); the difference is all Hot Chocolate's, with the same counts the probe measured with the two assemblies rooted (48 and 61). Rooting accounts for most of them: without it the probe saw 19 and 26. Hot Chocolate's AOT warnings are in enum inference (`DefaultTypeInspector.GetEnumValues`, `FlagsEnumInterceptor`), `NamedTypeBase<T>.SetTypeIdentity`, `TypeExtensions.ToRuntimeType` / `LeafTypeToRuntimeType`, `RelayIdFieldHelpers.RewriteType`, `PagingHelper.ApplyConfiguration`, `SubscribeAttribute`, a resolver-compiler helper and `XmlDocumentationFileResolver`; the adapter's dynamic schema reaches none of them at run time (introspection and the error path work under Native AOT).

### What Nitro costs in the publish

`ChilliCream.Nitro.App.dll` is 18.3 MB of the trimmed 62 MB: more than EF Core (4.2 MB), Hot Chocolate (3.1 MB), OData (2.5 MB) and our assemblies (1.3 MB) together. It is not trimmed away, because it is mostly the IDE's embedded web assets, and it is there although the generated schema turns the tool off. YARP adds 0.1 MB, GreenDonut 0.05 MB. Nitro's share of the 68 MB Native AOT binary was not measured separately. This is the cost of the decided dependency (design, "The Nitro dependency"); revisit with Hot Chocolate 17 (issue #9687).

## Where the design bent

Decisions taken during the build, in the order they came up.

- **Hot Chocolate's cost limits are off on the generated schema by default.** The design put `@listSize` on connections and an assumed nested list size of 50 on nested lists "so the cost limits mean something". Hot Chocolate's static worst case then refuses two nested list levels at the adapter's defaults (`PageSize` 100, `AssumedNestedListSize` 50), so the default depth of 3 could never be used. The generated schema calls `ModifyCostOptions(o => o.EnforceCostLimits = false)` unless `GraphQLOptions.EnforceCostLimits` is set. The adapter still emits `@listSize` (it emits no `@cost`; Hot Chocolate weighs async resolvers itself), so `GraphQL-Cost: report` reports the estimate. The enforced limits are the adapter's: `MaxSelectionDepth` (3), `PageSize` (100, also the cap on `first`), `MaxEntitiesPerField` (10 000), `MaxEntitiesPerRequest` (50 000), `MaxRootFieldsPerRequest` (32) and `MaxConcurrentOperations` (4, added after the independent review of pull request 9) and the three `where` limits. Measured on the published sample with `GraphQL-Cost: report` (field cost / type cost):
  - `{ products { nodes { id } } }`: 11 / 102;
  - `{ categories { nodes { products { name } } } }`: 111 / 5102;
  - `{ categories(first: 10) { nodes { products { stockLevels { quantity } } } } }`: 521 / 25512, which Hot Chocolate's default `MaxTypeCost` of 10 000 would refuse;
  - `{ products { totalCount nodes { stockLevels { product { category { name } } } } } }`: 10111 / 15102, over both defaults.

  So the answer to the design's open question 2: `@listSize` and 50 are sensible as estimates, not as enforced limits at these page sizes. The materialisation caps are the guard: `MaxEntitiesPerField` (10 000) per root field and `MaxEntitiesPerRequest` (50 000) across all of a request's adapter root fields, aliases and mutation payload re-reads included. The request's count is kept in the request's state and changed atomically, since root fields run in parallel. As first built, the request cap only checked before a field loaded and counted after it, reserving nothing: the independent review of pull request 9 showed that with an `IDbContextFactory` parallel aliased fields all passed the check, loaded in full and were refused only afterwards, and that nothing bounded how many ran at once (a probe ran 10 at once; the parser allows about 2000 fields). Fixed after that review:
  - **Reserve before loading.** A root list reserves `min(first + 1, what is left)` of the request cap atomically before it loads, a lookup and a payload re-read reserve 1, and a field is refused with `INVALID_ARGUMENT` before it loads when nothing is left. After the load the field is charged everything it loaded (root and nested entities, the look-ahead row of a page and its nested entities included) against its reservation and gives back the rest. A test with ten aliases and a cap of four counts the loads through a recording authorizer: only the fields that fit load, with and without a factory.
  - **A field refused by its own cap still pays.** What a field loaded is charged against the request cap before the field cap is checked, so a field refused by `MaxEntitiesPerField` keeps its reservation and is charged its whole load (and exhausts the request when that does not fit). Without this, aliases that each loaded far more than the field cap gave their reservations back and left the request budget untouched (found by the second review of the fixes); a test shows such aliases draining the budget, with and without a factory.
  - **An over-budget field exhausts the request.** When a field's nested entities take it past what is left, it is refused after its load (a payload re-read then nulls only the payload's entity, never the committed mutation field) and the budget counts as used up: every later adapter root field of the request is refused before it loads. Without this (as first fixed), each later alias could reserve the same remainder, load in full and be refused, so the work was bounded by `MaxRootFieldsPerRequest` × `MaxEntitiesPerField` rather than by the request cap (found by the review of the fixes). A test counts the loads: after one over-budget refusal nothing more loads, with and without a factory.
  - **Bounded concurrency.** `GraphQLOptions.MaxConcurrentOperations` (default 4) bounds the adapter's operations that run at once in one request when a context factory gives each its own context and connection; without a factory they share the request's context and run one at a time, as before.
  - **Bounded root fields.** `GraphQLOptions.MaxRootFieldsPerRequest` (default 32) refuses the adapter's root fields beyond it, aliases and mutations included, with `INVALID_ARGUMENT` before they do any work; the host's own fields do not count. Query root fields run side by side, so which ones are refused depends on the order Hot Chocolate starts them, not on the document.
  - **Over-reservation.** A list field holds `first + 1` of the budget while it loads, so with a small budget and a context factory, fields running side by side can be refused although what they would have loaded fits. Accepted: the budget errs on refusing.
  **What is bounded:** the top level of every field is reserved before it loads; nested lists are counted only after the load. So one field may load past the cap (its whole load, which nested lists can make larger than `MaxEntitiesPerField`), after which the request refuses every further load: a request loads at most `MaxEntitiesPerRequest` plus what one field loads. With a context factory, the fields already loading side by side when that happens (at most `MaxConcurrentOperations`, including the one refused) may each overrun the same way, so the bound is `MaxEntitiesPerRequest` plus `MaxConcurrentOperations` fields' loads. What nested lists read in the database is bounded only where they are limited in SQL (see below), and there per parent: the bound multiplies across levels, so one nested level can read the page × (`MaxEntitiesPerField` + 1) rows (100 × 10 001 at the defaults) before the field is refused.

  **Nested lists in the database (finding 2 of the independent review of pull request 9, decided by Jan-Willem).** Nested lists are limited in SQL where the database can do it, and loaded in full and counted afterwards where it cannot:
  - **Core:** `ApiQuery<T>.Project(selection, collectionLimit)` (internal). With a limit, every projected collection is filtered, ordered by the child's key and taken (`Where` → `OrderBy`/`ThenBy(EF.Property<object>(k, key))` → `Take(limit)` → `Select` → `ToList`), from closed compiler-written templates in `NavigationBinding<TParent, TChild>`, the limit a parameter. EF Core translates it as `ROW_NUMBER() OVER(PARTITION BY parent ORDER BY key) ... WHERE row <= @limit`, with the child's filters inside the ranked subquery, so the limit counts only visible rows. The projection stays one statement.
  - **GraphQL:** `GraphQLOptions.LimitNestedCollectionsInDatabase` (`bool?`, default `null` = automatic). When limiting, the adapter passes `MaxEntitiesPerField + 1`; a nested list cut there is over the field cap with its parent, so the field is refused with `INVALID_ARGUMENT`, never answered truncated. Automatic means limited unless the context's provider (`Database.ProviderName`, read once from the context the schema is built from) is `Microsoft.EntityFrameworkCore.Sqlite`; `true` and `false` force it.
  - **Why SQLite is excluded:** a limit on a collection whose selection goes on to any navigation (a reference included, or another collection) needs `CROSS/OUTER APPLY` or `LATERAL`, and EF Core's SQLite provider refuses it ("Translating this query requires the SQL APPLY operation, which is not supported on SQLite"). Probed: plain and filtered references, reference chains, `Take` without `OrderBy`, `Take` after `Select`, `Skip(0).Take`, a rank predicate instead of `Take`, and split queries; all fail as soon as a navigation sits below the limit, so only collections of scalars translate. Common GraphQL shapes (`stockLevels { product { ... } }`) would fail, so on SQLite the default is not to limit: nested lists are loaded in full and counted afterwards against `MaxEntitiesPerField` and the request cap (charged even when the field is refused). Forcing `true` on SQLite works only for selections whose nested lists hold scalars (tested); others answer `INTERNAL`. Split queries were tried and rejected (they would give up the single statement and do not help with references).
  - **Other providers without `APPLY` / `LATERAL`:** automatic mode only recognises SQLite. On MariaDB, MySQL before 8.0.14 (Pomelo) or any other provider without them, selections with a navigation below a nested list answer `INTERNAL` unless the host sets `LimitNestedCollectionsInDatabase = false`. The decision (limited or not, the provider name and the option) is logged once at startup, at information level.
  - **Since superseded:** the default is now decided by `GraphQLOptions.LateralJoinProviders` (SQL Server and PostgreSQL by default), as in OData: with the option left at `null`, a listed provider limits in SQL and every other provider, SQLite and an unknown one included, loads nested lists in full; see the README's Known issues.
  - **Untested against a real database:** SQL Server and PostgreSQL support `APPLY` / `LATERAL`, and EF Core uses them for these shapes, but this repository's tests run on SQLite only, so the limited path with navigations below the limit has not been run against either. The Core tests and the forced-`true` GraphQL test cover the translatable SQLite shapes.

  **Residual risk:** on SQLite (and wherever `LimitNestedCollectionsInDatabase` is `false`) both caps count what was loaded; they bound the response, not the database work. A root page of 100 whose nested collections are large still reads every nested row and materialises it before the count refuses the field. A host on SQLite that needs a hard bound on database work has to bound the data (or turn on `EnforceCostLimits` with limits of its own); in production, use a database with `APPLY` / `LATERAL`.
- **Hot Chocolate's default security is kept.** The generated schema does not pass `disableDefaultSecurity`: introspection is off outside Development and the field-cycle depth rule (3) applies; the host's security is left to the host. The sample turns introspection back on. **Introspection off does not hide the schema:** Hot Chocolate still serves the SDL at `GET /graphql?sdl` in Production (the probe saw it, and `tests/PackageConsumer` reads the schema that way); the adapter does not change this, and the `AddGraphQLApi` remarks say so. A host that must not publish its schema has to refuse that request itself. `products { category { products { category { ... } } } }` meets `HC0087` before `MaxSelectionDepth`.
- **Trimming needs rooting**, shipped as `buildTransitive/LittleMonkeyGene.GraphQL.props` (see question 4); `build/check-package.sh` checks that the package carries it.
- **The projection's member bindings use `Expression.Bind(PropertyInfo, Expression)`** with the `PropertyInfo` taken from a compiler-written read template (`e => e.Name`), because a compiler-written member-init lambda carries IL2026. No suppression was needed.
- **Hidden reference columns are read from the database and discarded on the client.** EF turns the guard into a boolean column and still selects the hidden target's columns; no hidden value reaches the response. Accepted, as the design's "evaluated on the client" implies; recorded so nobody reads the projection as a database-side filter.
- **The projection's typed pieces need no Core generator change.** `NavigationBinding<TParent, TChild>`, which the Core generator already constructs with both types closed, holds the typed `Where` / `Select` / `ToList` pieces; scalar member templates and `new T()` come from the GraphQL descriptors.
- **Entity-table reading is shared, not duplicated.** The generators link one reader (`src/LittleMonkeyGene.Generators/Tables`) instead of copying the OData one, and `Literals.Of` moved to Core.
- **Core reports navigation paths with registered names** (`Orders/Customer/Address`); the adapter formats them as field names in its depth error. Core stays protocol-free.
- **Root list and lookup fields are nullable** (`products: ProductsConnection`), not `!`: a failing root field is null with its own error, and a non-null root field would null all of `data`.
- **The caller is entered once per request.** The interceptor builds the caller and applies the caller context classes at request entry, so host fields of the same request see their state (a host field that injects `CurrentTenant` sees the tenant). If the callback fails, nothing is applied and every adapter field fails with the stored error (`INVALID_ARGUMENT` for the sample's `X-Tenant: abc`). A caller context class that throws midway leaves the earlier ones applied: host fields can see partial state, adapter fields fail closed.
- **A host's own `AddHttpRequestInterceptor` replaces the adapter's.** Adapter fields then have no request state and fail closed with a logged `INTERNAL`; a host that needs its own interceptor would have to chain to the adapter's (later work). WebSocket requests bypass the HTTP interceptor and fail the same way.
- **Null order is explicit, not the provider's.** `ASC` puts null before every value and `DESC` after every value, and the keyset predicate assumes exactly that. SQLite orders null that way by default, PostgreSQL and Oracle do the opposite, so a provider default would make keyset pages over a nullable column skip or repeat rows. The adapter therefore orders every column the EF Core model allows to be null by its null rank first, `e => e.Column == null ? 0 : 1` in the column's direction (a typed `Expression<Func<T, int>>` built in `GraphQLProperty<T, TValue>` and passed to `ApiQuery<T>.OrderBy` / `ThenBy`, no reflection), then by the column: SQLite gives `ORDER BY CASE WHEN "p"."ReplacedById" IS NULL THEN 0 ELSE 1 END, "p"."ReplacedById", "p"."Id"` (tested by capturing the SQL). The keyset predicate compares the same rank before the value, written as `IS NULL` / `IS NOT NULL` tests so that it stays a plain column condition; the cursor keeps the column's values and the rank is derived from them. Columns that cannot be null get no rank term.
- **Reference `eq` / `neq` in `where` take the target's filter input:** `replacedBy: { eq: null }` means "missing or hidden", `eq: { ... }` means "present and matching". Ordering operators are not offered on `Boolean`, `UUID` and `Base64String`.
- **Scalar map corrected.** `TimeSpan` maps to `Duration` (Hot Chocolate 16 has no `TimeSpan` scalar) and `byte` to `UnsignedByte` (Hot Chocolate's `Byte` is signed). The adapter registers the non-spec scalars it uses on its schema.
- **Insert.** Input fields are all optional, as in OData `POST` (a left-out property keeps its default, so the tenant hook works). The adapter owns the `Mutation` type; hosts add fields with `[ExtendObjectType("Mutation")]`, not `AddMutationType`. The payload carries the new key directly and re-reads the entity once per alias. A payload selection deeper than the limit is refused before the insert, so a refusal never follows a committed insert. `details` from a `Problem` reach `extensions.details` on every problem kind, as in OData.
- **Left out with a startup warning:** setter-less properties and navigations, flags and member-less enums, and members named `and` / `or` (and `eq` / `neq` on referenced entities) from the filter inputs. An entity without input fields gets no insert. A name that clashes with a built-in or generated name (`Date`, `ID`, `Query`, `XFilterInput`, ...) stops the host, as does a key of an unsupported type (a value-converted strongly-typed ID), as in OData.

## Behaviour worth knowing

- **Without `X-Tenant` the sample's adapter fields answer `INTERNAL`** (its `TenantContext` is required; OData answers `500`), never rows of every tenant.
- **Stock levels are not tenant-owned in the sample**, so another tenant's stock level is visible with `product: null`, through GraphQL as through OData. That is the sample's data policy. A composite-key lookup of a row hidden by a filter reads as null like a missing one (tested with a test-only filter).
- **Ordering by `TimeSpan` or `DateTimeOffset` answers `INTERNAL` on SQLite**: EF's SQLite provider cannot translate the comparison, other providers can, so the sort inputs keep them. The same holds for `gt` / `lt` on `DateTimeOffset` in `where`.
- **Enums stored as strings** (`HasConversion<string>`) would order and compare by number in keyset predicates and `gt` / `lt`, not by their stored text. The sample stores enums as numbers.
- **A host scalar with the same name as one the adapter registers** (`Duration`, `UnsignedByte`, `LocalTime`, ...) conflicts. The `where` translator reads literals with standalone Hot Chocolate scalar instances, so a host that replaces a built-in scalar is not followed there.
- **A `totalCount`-only selection still reads one page** (`first + 1` keys), and `MaxEntitiesPerField` and `MaxEntitiesPerRequest` cap the response after the load.
- **Host fields and the request's context.** Root fields run in parallel and the adapter's operations take a per-request lock that host fields do not, so a host field must not use the request's `DbContext` unless an `IDbContextFactory` is registered; caller context classes must be thread-safe as well as idempotent (they are applied at request entry and by every operation, concurrently with a context factory). Stated in the `AddGraphQLApi` remarks.
- **Two aliased creates with the same key in one request** (shared `DbContext`) answer `INTERNAL` instead of `CONFLICT` for the second: EF refuses to track a second entity with the key of one still tracked after the first insert. Open.
- **Many-to-many relationships work through their skip navigations** (checked after the independent review of pull request 9): a skip navigation is a collection like any other in the descriptors, the schema and the projection, and EF Core translates the guarded projection and `some` / `all` / `none` over it through the join table. The target's filters apply inside the projected collection and inside `where`, its read authorization runs when it is reached either way, and the join entity (a shared-type entity without a CLR type) is not reported as left out (`tests/LittleMonkeyGene.GraphQL.Tests/Http/ManyToManyTests.cs`).
- **The sample's stock level check copies the product read filters by hand.** `StockLevelProductCheck` repeats the conditions of `TenantFilter` and `RetiredHiddenFilter`, since hooks get no request-scoped caller to read through; a test holds the copy to the filters for every seeded product and both tenants.
- **Variables:** `ArgumentLiteral<IValueNode>` gives the substituted literal for whole-object, nested and list variables; a JSON string for an enum arrives as an `EnumValueNode`.

## Autofac

`builder.Host.UseServiceProviderFactory(new AutofacServiceProviderFactory())` and nothing else. Hot Chocolate's schema container, the type module, the interceptor, our hooks, the current-scope runner and the lock decision (`IDbContextFactory<TContext>` looked up in Autofac's request scope) behave as under Microsoft DI, with and without a context factory. The tests check that the hosts really are `AutofacServiceProvider`s, so the Autofac variants cannot silently run on Microsoft DI. Autofac itself adds 9 trim warnings and 1 AOT warning (`RegisterGeneric(Type)`, measured in the probe); the sample does not use Autofac, so they are not in the baselines.

## What the projection's SQL looks like

From the trimmed binary's log, one statement per root field.

`{ products(where: { name: { eq: "Hammer" } }) { nodes { name category { name products { name } } } } }` as tenant 1, a reference at level 1 and a filtered collection at level 2:

```sql
-- Parameters=[@tenant_Id='?' (DbType = Int32), @value='?' (Size = 6), @p='?' (DbType = Int32)]
SELECT "p0"."Id", "p0"."Name", "c"."Name" <> 'Archive', "c"."Id", "c"."Name", "p2"."Id", "p2"."Name"
FROM (
    SELECT "p"."Id", "p"."CategoryId", "p"."Name"
    FROM "Products" AS "p"
    WHERE "p"."Status" <> 1 AND "p"."TenantId" = @tenant_Id AND "p"."Name" = @value
    ORDER BY "p"."Id"
    LIMIT @p
) AS "p0"
INNER JOIN "Categories" AS "c" ON "p0"."CategoryId" = "c"."Id"
LEFT JOIN (
    SELECT "p1"."Id", "p1"."Name", "p1"."CategoryId"
    FROM "Products" AS "p1"
    WHERE "p1"."Status" <> 1 AND "p1"."TenantId" = @tenant_Id
) AS "p2" ON "c"."Id" = "p2"."CategoryId"
ORDER BY "p0"."Id"
```

`{ stockLevels { nodes { productId warehouse product { name category { name } } } } }` as tenant 2, a guarded reference at both levels:

```sql
-- Parameters=[@tenant_Id='?' (DbType = Int32), @p='?' (DbType = Int32)]
SELECT "s0"."ProductId", "s0"."Warehouse", "p"."Status" <> 1 AND "p"."TenantId" = @tenant_Id, "p"."Id", "p"."Name", "c"."Name" <> 'Archive', "c"."Id", "c"."Name"
FROM (
    SELECT "s"."ProductId", "s"."Warehouse"
    FROM "StockLevels" AS "s"
    ORDER BY "s"."ProductId", "s"."Warehouse"
    LIMIT @p
) AS "s0"
INNER JOIN "Products" AS "p" ON "s0"."ProductId" = "p"."Id"
INNER JOIN "Categories" AS "c" ON "p"."CategoryId" = "c"."Id"
ORDER BY "s0"."ProductId", "s0"."Warehouse"
```

What it shows:

- Paging (`LIMIT @p`, with the ordering) is applied to the root in a subquery before the navigations are joined, so a page of 100 roots stays 100 roots whatever is nested.
- Each guard is a boolean column (`"p"."Status" <> 1 AND "p"."TenantId" = @tenant_Id`), and the hidden target's columns are still selected.
- A collection's filters sit inside its `LEFT JOIN`.
- Every client value is a parameter; `'Archive'` is the sample filter's own constant, not a client value.
- Required references join with `INNER JOIN`, the optional `replacedBy` with `LEFT JOIN`.
- EF uses one query with joins (no split queries), as the design left it; a wide nested result repeats the parent columns on every child row.

## What the `where` and `$filter` translators could share

The two were written separately, as the design said; `WhereTranslator` and OData's `FilterTranslator` are about 470 lines each. This answers the design's open question 4.

- **Identical today:** the `string` method templates (`Contains`, `StartsWith`, `EndsWith`, `string.Compare` and the compiler's `0`) and the enum ordering conversion (both sides to the underlying type). They could move to Core as one protocol-free helper, next to `Literals`.
- **Similar:** the comparison builder (nullable lifting, strings through `Compare`, enums through the underlying type, a named refusal for an operator a type lacks), the null-reference check (`Constant(null, entityType)`), and `Any` / `All` with a fresh parameter per lambda. Both already delegate to their descriptors' templates, so a Core `CollectionQuantifier<TParent, TChild>` could serve both descriptor families.
- **Not shared, by nature:** walking the input (ODataLib's `QueryNode` tree against Hot Chocolate's `IValueNode` objects), literal parsing (EDM primitives against Hot Chocolate scalars), the limit accounting (OData counts while it builds; GraphQL counts in a first walk, so nothing is built or run for an argument over a limit) and the error types. A shared builder would take an error factory.
- **Done (plan 2):** the helpers moved to Core as internal types: `StringMethods`, `ValueComparison`, `NumberConversion`, `CollectionQuantifier` and `KeyPredicate` in `Expressions`, `TypeNames` and `Excerpt` in `Diagnostics`, `ApiQuery<T>.Sort`, the neutral descriptor view in `Descriptors` and the exposed-model pass (`ExposedModelBuilder`) in `Exposure`. The translators still walk their own input.
- **Estimate:** 60 to 80 lines of each translator are protocol-free expression building; the rest is protocol walking. Worth moving to Core when a third consumer appears (OData `$expand` with a nested `$filter`, or a public projection API), not before.

## Deferred

From the design's non-goals: update and delete mutations, paging inside nested lists, Relay global IDs and `node`, subscriptions, aggregation, `@defer` / `@stream`, persisted operations, backward paging, ordering a connection through a navigation (see the design's "Deferred: cursors over navigated orderings"), tuning single versus split queries, removing Nitro, a public projection API, OData `$expand`, owned types, `DateTime` properties, `IConfigureApi`, WebSockets.

Found during the build:

- **Native AOT data path:** as in spike 1; the GraphQL schema is ready for it, EF is not.
- **Cost limits:** a cost model that matches the adapter's limits (or a documented per-host decision to enforce Hot Chocolate's), instead of off by default.
- **Hosts:** chaining a host's own HTTP request interceptor to the adapter's; the WebSocket transport; a sanctioned way for host fields to read the request's caller values beyond the scoped state caller contexts set.
- **Insert:** required input fields for non-nullable properties without a default; `CONFLICT` for a duplicate key across two aliased creates in one request; no `details` on `AUTH_NOT_AUTHENTICATED`.
- **Reads:** a `totalCount`-only selection that skips the page; a bound on cursor length before decoding; refusing or correctly ordering string-stored enums; refusing orderings a provider cannot translate (SQLite `TimeSpan` / `DateTimeOffset`) instead of answering `INTERNAL`.
- **Shared code:** the `where` / `$filter` helpers above; the Core generator compiles the shared `Tables` reader without using it.
- **Tests:** the parity tests run on Microsoft DI only; no test model has a `bool` or `Guid` key over HTTP; "absent versus null" for a nested variable in an insert input is unverified.

## Probe results

The probes ran before the adapter was built and answered the design's open questions; later tasks used the exact Hot Chocolate members recorded under "Dynamic schema API" and "Execution defaults". Probe project: `samples/Probes/GraphQLProbes` (throwaway, not in `LittleMonkeyGene.slnx`; removed once its results were recorded here).

### Summary of the probes

- **Projection: translates.** EF Core 11 translates the guarded projection (`guard ? new Category { ... } : null` inside `Select`, filtered `Where(...).Select(...).ToList()` per collection navigation, two levels deep) into one SQL query; captured values become parameters. No fallback to one query per level is needed. Two details matter for Core (see "Guarded projection in EF"): the hidden target's columns are still read from the database, and compiler-written member-init lambdas carry a trim warning.
- **Dynamic schema:** `ITypeModule` + `ObjectTypeConfiguration` + `ObjectType.CreateUnsafe` work as the design assumed. Plain `FieldResolverDelegate` / `PureFieldDelegate` resolvers, `Parent<T>()`, `GetSelections` (fragments merged, aliases kept, `@skip` / `@include` applied), enums from `EnumTypeConfiguration`, and `@listSize` / `@cost` from `DirectiveNode`s all work, under JIT, trimmed and Native AOT.
- **Execution:** async root fields run in parallel; with `DefaultQueryDependencyInjectionScope = Request` every root field sees the `HttpContext.RequestServices` scope; an `IHttpRequestInterceptor` hands a per-request object to resolvers through request features; `AllowedBatching.None` refuses both batching forms.
- **Hot Chocolate's default security is on** (`AddGraphQLServer` without `disableDefaultSecurity`): introspection is refused outside the Development environment, a field-cycle depth rule of 3 applies, and cost limits apply. **The cost limits reject the nested queries the spike's proposed defaults allow** (see "Cost analysis"). Decided before Task 4: the generated schema turns enforcement off by default (see "Where the design bent").
- **Autofac:** works with no extra registration; resolvers get Autofac's request scope.
- **Trimming / AOT: Hot Chocolate 16.7.8 does not build its schema in a trimmed or Native AOT app unless two of its assemblies are rooted.** The trimmer drops the constructors of internal type interceptors that Hot Chocolate creates with `ActivatorUtilities` (`DataLoaderRootFieldTypeInterceptor`, `CostTypeInterceptor`), without any warning that points at them. With `TrimmerRootAssembly` for `HotChocolate.Types` and `HotChocolate.CostAnalysis`, every probe passes trimmed and under Native AOT (introspection included); EF queries fail under AOT exactly as in spike 1. Nitro and YARP raise no warnings.

### Dynamic schema API

Probe: `samples/Probes/GraphQLProbes/Program.cs`, class `ProbeTypeModule`. Everything below was run and works on 16.7.8 under JIT, trimmed and Native AOT (with the rooting under "Trimmed and AOT publish").

#### Types and members

| What | Exact member (namespace) |
|---|---|
| Type module | `HotChocolate.Execution.Configuration.ITypeModule`: `event EventHandler<EventArgs> TypesChanged`; `ValueTask<IReadOnlyCollection<ITypeSystemMember>> CreateTypesAsync(IDescriptorContext context, CancellationToken cancellationToken)` (`IDescriptorContext` in `HotChocolate.Types.Descriptors`, `ITypeSystemMember` in `HotChocolate`) |
| Register the module | `IRequestExecutorBuilder AddTypeModule<T>(this IRequestExecutorBuilder builder, Func<IServiceProvider, T> factory)` (also `AddTypeModule<T>()`) |
| Object type | `HotChocolate.Types.Descriptors.Configurations.ObjectTypeConfiguration(string name, string? description = null, Type? runtimeType = null)`; fields in `IBindableList<ObjectFieldConfiguration> Fields` |
| Field | `ObjectFieldConfiguration(string name, string? description = null, TypeReference? type = null, FieldResolverDelegate? resolver = null, PureFieldDelegate? pureResolver = null)`; `IList<ArgumentConfiguration> Arguments`; `IList<DirectiveConfiguration> Directives`; `DependencyInjectionScope? DependencyInjectionScope` |
| Argument | `ArgumentConfiguration(string name, string? description = null, TypeReference? type = null, IValueNode? defaultValue = null, object? runtimeDefaultValue = null)` |
| Type reference | `HotChocolate.Types.Descriptors.TypeReference.Parse(string sourceText, ...)`, e.g. `TypeReference.Parse("[Item!]!")`; returns `SyntaxTypeReference` |
| Create the type | `HotChocolate.Types.ObjectType.CreateUnsafe(ObjectTypeConfiguration definition)` |
| Enum | `EnumTypeConfiguration(string name, string? description = null, Type? runtimeType = null)`; `Values.Add(new EnumValueConfiguration(string name, string? description = null, object? runtimeValue = null))`; `HotChocolate.Types.EnumType.CreateUnsafe(EnumTypeConfiguration definition)` |
| Resolver | `HotChocolate.Resolvers.FieldResolverDelegate`: `delegate ValueTask<object?> FieldResolverDelegate(IResolverContext context)` |
| Pure resolver | `HotChocolate.Resolvers.PureFieldDelegate`: `delegate object? PureFieldDelegate(IResolverContext context)` |
| Parent | `IResolverContext.Parent<T>()` |
| Arguments | `IResolverContext.ArgumentValue<T>(string name)`; `ArgumentLiteral<TValueNode>(string name) where TValueNode : IValueNode`; `ArgumentKind(string name)` |

A type named `Query` in the module becomes the query root without `AddQueryType` (SDL: `schema { query: Query }`). Only a `FieldResolverDelegate` or only a `PureFieldDelegate` per field is enough; both kinds were used. `ArgumentLiteral<IValueNode>` returns the variable's value already substituted (`query($w: Int) { argumentLiteral(where: $w) }` with `w = 7` gives `IntValue: 7`, not a `VariableNode`), so a `where` walker over value nodes does not need to resolve variables itself.

```csharp
var item = new ObjectTypeConfiguration("Item", "An item.", typeof(Item));
item.Fields.Add(new ObjectFieldConfiguration("id", type: TypeReference.Parse("Int!"),
    pureResolver: static ctx => ctx.Parent<Item>().Id));
item.Fields.Add(new ObjectFieldConfiguration("related", type: TypeReference.Parse("Item"),
    pureResolver: static ctx => Items[ctx.Parent<Item>().Id % Items.Length]));

var query = new ObjectTypeConfiguration("Query");
query.Fields.Add(new ObjectFieldConfiguration("items", type: TypeReference.Parse("[Item!]!"),
    resolver: static ctx => new ValueTask<object?>(Items)));

var status = new EnumTypeConfiguration("ProductStatus", runtimeType: typeof(ProductStatus));
status.Values.Add(new EnumValueConfiguration("ACTIVE", runtimeValue: ProductStatus.Active));
status.Values.Add(new EnumValueConfiguration("RETIRED", runtimeValue: ProductStatus.Retired));

IReadOnlyCollection<ITypeSystemMember> types =
    [ObjectType.CreateUnsafe(item), ObjectType.CreateUnsafe(query), EnumType.CreateUnsafe(status)];
```

The enum built this way works as output, as a literal argument (`echoStatus(value: ACTIVE)`) and as a variable (`"RETIRED"`), also under Native AOT; `ctx.ArgumentValue<ProductStatus>("value")` gives the CLR value. Hot Chocolate's own enum inference (`DefaultTypeInspector.GetEnumValues`, `Enum.GetValues(Type)`) carries IL3050 and is not used by this path.

#### Naming a schema

`builder.Services.AddGraphQLServer("probe")` and `app.MapGraphQL("/graphql", schemaName: "probe")`. Signatures: `IRequestExecutorBuilder AddGraphQLServer(this IServiceCollection services, string? schemaName = null, int maxAllowedRequestSize = 20480000, bool disableDefaultSecurity = false)`; `GraphQLEndpointConventionBuilder MapGraphQL(this IEndpointRouteBuilder endpointRouteBuilder, string path = "/graphql", string? schemaName = null)`.

#### Reading the selection

`IResolverContext.Selection` is `HotChocolate.Execution.Processing.Selection` (not the `ISelection` interface). Child selections come from `SelectionEnumerator IResolverContext.GetSelections(ObjectType typeContext, Selection? selection = null, bool allowInternals = false)`, which enumerates `Selection`s of the compiled operation filtered by the request's include flags. Useful members of `Selection`: `ResponseName`, `Field` (`ObjectField`; `Field.Name`), `Type` (`IType`; `Type.NamedType()` from `HotChocolate.Types` gives the `ITypeDefinition`, cast to `ObjectType`), `IsLeaf`, `IsList`, `Arguments` (`ArgumentMap`).

```csharp
private static string Describe(IResolverContext ctx, Selection selection)
{
    var type = (ObjectType)selection.Type.NamedType();
    var parts = new List<string>();
    foreach (var child in ctx.GetSelections(type, selection))
    {
        var part = child.ResponseName == child.Field.Name ? child.Field.Name : $"{child.ResponseName}:{child.Field.Name}";
        if (!child.IsLeaf)
        {
            part += " " + Describe(ctx, child);
        }

        parts.Add(part);
    }

    return "{ " + string.Join(", ", parts) + " }";
}
```

For

```graphql
query ($skip: Boolean!, $inc: Boolean!) {
  items {
    a: name
    b: name
    ...F
    ... on Item { related { name } }
    id @skip(if: $skip)
    related @include(if: $inc) { id x: id }
  }
}
fragment F on Item { id related { id } }
```

the resolver of `items` saw `{ a:name, b:name, id, related { id, name, x:id } }` with `skip = true, inc = true`, and `{ a:name, b:name, id, related { id, name } }` with `skip = false, inc = false`. So: fragments and inline fragments are merged; two `related` selections become one selection whose children are merged; aliases of a scalar stay separate selections (`a`, `b`, and `x:id` beside `id`); `@skip` / `@include` are applied (here `id` stays because the fragment selects it unconditionally, as GraphQL requires). The adapter only has to merge aliases of the same navigation itself.

#### `@listSize` and `@cost` on a dynamic field

A `DirectiveConfiguration` built from a syntax node works; the cost analyser reads it (the costs below change with it), and the SDL shows it:

```csharp
items.Directives.Add(new DirectiveConfiguration(new DirectiveNode("listSize", new ArgumentNode("assumedSize", 50))));
items.Directives.Add(new DirectiveConfiguration(new DirectiveNode("cost", new ArgumentNode("weight", "7")))); // weight is String!
page.Directives.Add(new DirectiveConfiguration(new DirectiveNode(
    "listSize",
    new ArgumentNode("slicingArguments", new ListValueNode(new StringValueNode("first"))),
    new ArgumentNode("slicingArgumentDefaultValue", 100),
    new ArgumentNode("requireOneSlicingArgument", false))));
```

(`DirectiveNode`, `ArgumentNode`, `ListValueNode`, `StringValueNode` are in `HotChocolate.Language`; `DirectiveConfiguration(DirectiveNode directiveNode)` in `HotChocolate.Types.Descriptors.Configurations`.) The typed classes `HotChocolate.CostAnalysis.Types.ListSizeDirective` / `CostDirective` exist too, but attaching them needs an `ExtendedTypeDirectiveReference`; the syntax-node form is simpler and was the one tested.

#### Cost analysis

Hot Chocolate puts `@cost(weight: "10")` (`CostOptions.DefaultResolverCost`, read by the probe as 10; its setter was not called) on every field with an async resolver (`FieldResolverDelegate`); fields with only a `PureFieldDelegate` get none (field cost 0; a composite field still counts 1). Measured with the `GraphQL-Cost: report` header (`extensions.operationCost`), `page` sliced by `first` (default 100), `children` a pure `[Item!]!` with `@listSize(assumedSize: 50)`:

| Query | fieldCost | typeCost | Result with the defaults (`MaxFieldCost` 1000, `MaxTypeCost` 10000) |
|---|---|---|---|
| `{ page { id } }` | 10 | 101 | ok |
| `{ page(first: 100) { id children { id } } }` | 110 | 5101 | ok |
| `{ page(first: 10) { id children { id } } }` | 20 | 511 | ok |
| `{ page(first: 100) { children { children { id } } } }` | 5110 | 255101 | refused, `HC0047` field cost |
| `{ page(first: 10) { children { children { id } } } }` | 520 | 25511 | refused, `HC0047` type cost |
| `{ page(first: 1) { children { children { id } } } }` | 61 | 2552 | ok |
| `{ page(first: 100) { idAsync } }` | 1010 | 101 | refused, `HC0047` field cost (one async leaf per row) |

Consequences for the adapter:

- Nested field resolvers that only read loaded values must be `PureFieldDelegate`s: an async leaf costs 10 per assumed row, and 100 rows of one async leaf already exceed `MaxFieldCost`.
- **With `PageSize` 100 and `AssumedNestedListSize` 50, two nested list levels are refused by Hot Chocolate's default limits** (even with `first: 10`), and three (`MaxSelectionDepth` 3) can never pass. The adapter's own `MaxEntitiesPerField` (10 000) is the real cap on materialisation; the cost analyser's type cost is a static worst case of the same thing. The limits are changed on the generated schema as below (exercised by the probe).

##### Changing the limits (exercised)

Member: `IRequestExecutorBuilder ModifyCostOptions(this IRequestExecutorBuilder builder, Action<CostOptions> configure)` (class `CostAnalyzerRequestExecutorBuilderExtensions`, namespace `Microsoft.Extensions.DependencyInjection`, package HotChocolate.CostAnalysis); `HotChocolate.CostAnalysis.CostOptions` has settable `bool EnforceCostLimits`, `double MaxFieldCost`, `double MaxTypeCost`. The probe calls it on the same builder as the rest of the schema; the options it sees on entry are `EnforceCostLimits=True MaxFieldCost=1000 MaxTypeCost=10000 DefaultResolverCost=10`.

```csharp
builder.Services
    .AddGraphQLServer("probe")
    .AddTypeModule(_ => new ProbeTypeModule())
    .ModifyCostOptions(o => o.EnforceCostLimits = false);                         // --cost-off
    // or: .ModifyCostOptions(o => { o.MaxFieldCost = 100_000; o.MaxTypeCost = 1_000_000; }) // --cost-high
```

Step "cost limits" in `Program.cs`, run with `dotnet run --project samples/Probes/GraphQLProbes -- [--cost-off | --cost-high]` (JIT):

| Options | `{ page(first: 10) { children { children { id } } } }` | same with `GraphQL-Cost: report` | `{ page(first: 100) { children { children { id } } } }` with report |
|---|---|---|---|
| defaults | `400` `HC0047` "The maximum allowed type cost was exceeded." (`typeCost` 25511 > 10000) | `400`, `operationCost` `{"fieldCost":520,"typeCost":25511}` | `400` `HC0047` field cost (5110 > 1000), `{"fieldCost":5110,"typeCost":255101}` |
| `EnforceCostLimits = false` | `200` with data | `200` with data, `operationCost` `{"fieldCost":520,"typeCost":25511}` | `200` with data, `{"fieldCost":5110,"typeCost":255101}` |
| `MaxFieldCost = 100000`, `MaxTypeCost = 1000000`, limits enforced | `200` with data | `200` with data, `{"fieldCost":520,"typeCost":25511}` | `200` with data, `{"fieldCost":5110,"typeCost":255101}` |

So `EnforceCostLimits = false` (the controller's ruling for the generated schema) stops the refusals while the analyser still runs: the report header still returns the same costs. Raising `MaxFieldCost` / `MaxTypeCost` with enforcement on works too.

#### Default security of `AddGraphQLServer`

Without `disableDefaultSecurity: true`, `AddGraphQLServer` adds:

- the cost analyser (`AddCostAnalyzer`; named from Hot Chocolate's source, not exercised by the probe; its effect, the limits above, is);
- `DisableIntrospection(...)` unless `IHostEnvironment.IsDevelopment()` (the conditional call is from Hot Chocolate's source; the probe exercised its effect and `DisableIntrospection(false)`): in the probe (Production) `{ __schema { ... } }` answered `400` `HC0046` "Introspection is not allowed for the current request." `GET /graphql?sdl` still served the schema. `.DisableIntrospection(false)` turns introspection back on (used for the rest of the probe and needed by the AOT smoke test);
- `AddMaxAllowedFieldCycleDepthRule(3)` (named from Hot Chocolate's source, not exercised by the probe; its effect is): `items { related { related { related { id } } } }` passes, one more `related` is refused with `HC0087` "Maximum allowed coordinate cycle depth was exceeded." A selection such as `categories { products { category { products { ... } } } }` meets this rule before `MaxSelectionDepth`.

### Execution defaults

| What | Exact member | Result |
|---|---|---|
| Parallel root fields | `SchemaOptions.DefaultResolverStrategy` is `ExecutionStrategy.Parallel` (value 1) by default | `{ slowA slowB }`, each `await Task.Delay(300)`: both started at the same millisecond (`17:06:04.083`) and ended together (`.531`), on different threads. Parallel, confirmed. |
| DI scope | `.ModifyOptions(o => o.DefaultQueryDependencyInjectionScope = DependencyInjectionScope.Request)` (`HotChocolate.SchemaOptions`, `HotChocolate.DependencyInjectionScope`); per field `ObjectFieldConfiguration.DependencyInjectionScope` | With `Request`, both root fields resolved the same scoped instance from `ctx.Services`, `ctx.RequestServices` and `HttpContext.RequestServices`, and `ReferenceEquals(ctx.Services, httpContext.RequestServices)` is true. With the default (`Resolver`), each root field got its own scope in `ctx.Services` (two different instances), while `ctx.RequestServices` was still the HTTP request's scope. |
| Per-request object | `HotChocolate.AspNetCore.IHttpRequestInterceptor.OnCreateAsync(HttpContext context, IRequestExecutor requestExecutor, OperationRequestBuilder requestBuilder, CancellationToken cancellationToken)`; derive from `DefaultHttpRequestInterceptor` and call `base.OnCreateAsync` (it sets the request services, the `HttpContext` feature and the `HttpContext` / `ClaimsPrincipal` global state); register with `AddHttpRequestInterceptor<T>(Func<IServiceProvider, T> factory)` | `requestBuilder.Features.Set(value)` is read in a resolver with `ctx.Features.Get<T>()`; `requestBuilder.SetGlobalState(name, value)` with `ctx.ContextData[name]`. A new value per HTTP request (`request #12`, `#13`). `ctx.Operation.Features.Get<T>()` does not see it. `ctx.Features.Get<HttpContext>()` gives the request's `HttpContext`. |
| HTTP batching | `.ModifyServerOptions(o => o.Batching = AllowedBatching.None)` (`HotChocolate.AspNetCore.GraphQLServerOptions.Batching`, `[Flags] enum AllowedBatching { None, VariableBatching, RequestBatching, All }`); per endpoint also `MapGraphQL(...).WithOptions(Action<GraphQLServerOptions>)` | Default is `VariableBatching`: a request with a `variables` array answered `200` with one `application/jsonl` result per set. Request batching (a JSON array of requests) is already refused by default. With `None` both answer `400` `HC0009` "Invalid GraphQL Request." |
| Nitro tool | `.ModifyServerOptions(o => o.Tool.Enable = false)` (`GraphQLServerOptions.Tool` is `ChilliCream.Nitro.App.NitroAppOptions`) | Off: `GET /graphql` with `Accept: text/html` answers `404`. Default: `200` with the Nitro HTML. |
| Exception details | `SchemaOptions` / request options left alone | Not changed, as the constraints say. |

```csharp
builder.Services
    .AddGraphQLServer("probe")
    .AddTypeModule(_ => new ProbeTypeModule())
    .DisableIntrospection(false)
    .ModifyOptions(o => o.DefaultQueryDependencyInjectionScope = DependencyInjectionScope.Request)
    .ModifyServerOptions(o =>
    {
        o.Batching = AllowedBatching.None;
        o.Tool.Enable = false;
    })
    .AddHttpRequestInterceptor(_ => new ProbeInterceptor());

public sealed class ProbeInterceptor : DefaultHttpRequestInterceptor
{
    public override ValueTask OnCreateAsync(HttpContext context, IRequestExecutor requestExecutor, OperationRequestBuilder requestBuilder, CancellationToken cancellationToken)
    {
        requestBuilder.Features.Set(new PerRequest(...));
        return base.OnCreateAsync(context, requestExecutor, requestBuilder, cancellationToken);
    }
}
```

### Autofac

`builder.Host.UseServiceProviderFactory(new AutofacServiceProviderFactory())` on `WebApplication.CreateSlimBuilder`, nothing else registered. Every probe gives the same results as under Microsoft DI (JIT, trimmed and Native AOT): the schema builds, the type module and the interceptor are created, and resolvers resolve application services. With `Request` scope `ctx.Services` is `AutofacServiceScope` and the same instance as `HttpContext.RequestServices`; with the `Resolver` default each root field gets its own `AutofacServiceScope`. No `AddApplicationService<T>` was needed: resolvers reach application services through the request's provider, not Hot Chocolate's schema container.

Autofac adds 9 trim warnings and 1 AOT warning (`AutofacRegistration.Register`, `RegisterGeneric(Type)`, IL3050) of its own; they did not affect the probes.

### Guarded projection in EF

Probe: `ProjectionProbe` in `Program.cs`, over a copy of the sample's model (`samples/Probes/GraphQLProbes/ProbeShop.cs`) with `Product.StockLevels` and `StockLevel.Product` added in the probe only. In-memory SQLite, data: categories Tools (1), Archive (2), Garden (3); products Hammer (tenant 1, Tools), Drill (tenant 2, Tools), Old saw (tenant 1, Archive), Rake (tenant 1, Garden); stock levels Hammer A=5, B=0, Drill A=9, Rake A=3.

**Translates: yes**, as one SQL statement, in all three shapes; results are correct.

1. The brief's shape, verbatim (constants `1` and `"Archive"`):

   ```sql
   SELECT "c"."Id", "c"."Name", "s"."Id", "s"."Name", "s"."c", "s"."Id0", "s"."Name0"
   FROM "Categories" AS "c"
   LEFT JOIN (
       SELECT "p"."Id", "p"."Name", "c0"."Name" <> 'Archive' AS "c", "c0"."Id" AS "Id0", "c0"."Name" AS "Name0", "p"."CategoryId"
       FROM "Products" AS "p"
       INNER JOIN "Categories" AS "c0" ON "p"."CategoryId" = "c0"."Id"
       WHERE "p"."TenantId" = 1
   ) AS "s" ON "c"."Id" = "s"."CategoryId"
   ORDER BY "c"."Id"
   ```

   Result: `Tools[Hammer cat=Tools]; Archive[Old saw cat=null]; Garden[Rake cat=Garden]`. Literal C# constants are inlined in the SQL, as expected.

2. The same with the values captured in a closure (the form Core's `Literals.Of` produces), plus a second level (`StockLevels.Where(s => s.Quantity >= minimum).Select(s => new StockLevel { ... }).ToList()` under each product):

   ```sql
   -- Parameters=[@archive='?' (Size = 7), @minimum='?' (DbType = Int32), @tenant='?' (DbType = Int32)]
   SELECT "c"."Id", "c"."Name", "s1"."Id", "s1"."Name", "s1"."c", "s1"."Id0", "s1"."Name0", "s1"."ProductId", "s1"."Warehouse", "s1"."Quantity"
   FROM "Categories" AS "c"
   LEFT JOIN (
       SELECT "p"."Id", "p"."Name", "c0"."Name" <> @archive AS "c", "c0"."Id" AS "Id0", "c0"."Name" AS "Name0", "s0"."ProductId", "s0"."Warehouse", "s0"."Quantity", "p"."CategoryId"
       FROM "Products" AS "p"
       INNER JOIN "Categories" AS "c0" ON "p"."CategoryId" = "c0"."Id"
       LEFT JOIN (
           SELECT "s"."ProductId", "s"."Warehouse", "s"."Quantity"
           FROM "StockLevels" AS "s"
           WHERE "s"."Quantity" >= @minimum
       ) AS "s0" ON "p"."Id" = "s0"."ProductId"
       WHERE "p"."TenantId" = @tenant
   ) AS "s1" ON "c"."Id" = "s1"."CategoryId"
   ORDER BY "c"."Id", "s1"."Id", "s1"."ProductId", "s1"."Warehouse"
   ```

   Result: `Tools[Hammer cat=Tools stock=A=5]; Archive[Old saw cat=null]; Garden[Rake cat=Garden stock=A=3]`. Every value is a parameter.

3. A guarded reference at the root with a filtered collection under it (`Products.Where(p => p.TenantId == tenant).Select(p => new Product { ..., Category = guard ? new Category { ..., Products = p.Category.Products.Where(...).Select(...).ToList() } : null })`): one statement, `"c"."Name" <> @archive` as the guard column, the nested collection as a `LEFT JOIN`; result `Hammer cat=Tools[Hammer]; Old saw cat=null; Rake cat=Garden[Rake]`.

What this means for Core (Task 3):

- **The guard becomes a boolean column; the hidden target's columns are still selected** (`"c0"."Id" AS "Id0", "c0"."Name" AS "Name0"` and, in shape 3, the hidden category's products). EF builds `null` on the client from the guard column, so no hidden value reaches the result, but hidden values do cross from the database into the process. That is what the design's "EF evaluates the final projection on the client" implies; it is recorded here so nobody later reads the projection as a database-side filter of the hidden reference.
- For a required reference EF drops `p.Category != null` and uses an `INNER JOIN`. An optional reference (nullable foreign key) was not in the probe model and was not tested.
- **Compiler-written member-init lambdas carry IL2026.** Each `new Category { Id = c.Id, ... }` inside an expression tree compiles to `Expression.Bind(MethodInfo, Expression)` ("The Property metadata or other accessor may be trimmed"), one IL2026 per lambda (the three `Run(...)` calls in `ProjectionProbe`, `Program.cs` lines 463, 482, 499, in the trimmed and AOT logs). Reads (`c.Id`, `Expression.Property(Expression, MethodInfo)`) and `Expression.New` for the parameterless constructor do not warn. The generated "member-binding template per settable scalar property" in Core will therefore raise IL2026 where it is written (in a generated file of the host's assembly or in Core), under `IsAotCompatible` and warnings as errors. Task 3 has to plan for it: build bindings with `Expression.Bind(MemberInfo, Expression)` from a `PropertyInfo` taken from a compiler-written read template, or suppress with a justification at the template, and check which is warning-free.

### Trimmed and AOT publish

Commands (from the repository root):

```
dotnet publish samples/Probes/GraphQLProbes -c Release -r osx-arm64 --self-contained -p:PublishTrimmed=true -p:TreatWarningsAsErrors=false -p:TrimmerSingleWarn=false [-p:RootHotChocolate=true]
dotnet publish samples/Probes/GraphQLProbes -c Release -r osx-arm64 --self-contained -p:PublishAot=true -p:TreatWarningsAsErrors=false -p:TrimmerSingleWarn=false [-p:RootHotChocolate=true]
```

The probe uses an EF compiled model in published builds as spike 1 does (`CompiledModels/`, generated with `dotnet ef dbcontext optimize --project samples/Probes/GraphQLProbes --nativeaot --output-dir CompiledModels --namespace GraphQLProbes.CompiledModels`, `UseModel` under `COMPILED_MODEL`, the assembly attribute excluded), and creates its SQLite schema with raw SQL. The binary starts the app on a free port, runs every probe over HTTP against itself, then runs the projection probe; `--autofac` repeats it under Autofac.

#### Without rooting: the schema does not build

Both the trimmed and the Native AOT binary fail at startup (exit 134):

```
System.InvalidOperationException: A suitable constructor for type 'HotChocolate.Fetching.DataLoaderRootFieldTypeInterceptor' could not be located. ...
   at Microsoft.Extensions.DependencyInjection.ActivatorUtilities.CreateInstance(IServiceProvider provider, Type instanceType, Object[] parameters)
   at HotChocolate.SchemaBuilder.Setup.Create(SchemaBuilder builder, LazySchema lazySchema, IDescriptorContext context)
   ...
   at HotChocolate.AspNetCore.Warmup.RequestExecutorWarmupService.StartAsync(CancellationToken cancellationToken)
```

Cause: `TryAddTypeInterceptor<T>()` registers internal interceptors by type, and `SchemaBuilder.Setup.Create` instantiates them with `ActivatorUtilities.CreateInstance(context.Services, type)`. `T` carries no `DynamicallyAccessedMembers` annotation, so the trimmer removes the constructor, and no warning in the publish log names `SchemaBuilder`, `TypeInterceptor` or `ActivatorUtilities` in that path: the `IsTrimmable` / `IsAotCompatible` marks on the packages do not hold for schema building in 16.7.8. With `HotChocolate.Types` rooted, the next failure is the same error for `HotChocolate.CostAnalysis.CostTypeInterceptor` (registered by the default security's `AddCostAnalyzer`). Other interceptors registered the same way: `ApplyFieldMiddlewareInterceptor`, `CostDirectiveTypeInterceptor`, `NodeFieldTypeInterceptor`, `NodeIdSerializerTypeInterceptor`, `NodeResolverTypeInterceptor`, `QueryFieldTypeInterceptor`, `RequirementsTypeInterceptor`, `SourceSchemaKeyInferenceTypeInterceptor` (the probe did not reach the ones in assemblies it does not use).

Issue #10566 ("schema under AOT") is therefore not the whole story: under plain trimming the schema does not build either.

#### With rooting: everything works

```xml
<TrimmerRootAssembly Include="HotChocolate.Types" />
<TrimmerRootAssembly Include="HotChocolate.CostAnalysis" />
```

With these two roots, the trimmed binary (55 MB folder, of which `ChilliCream.Nitro.App.dll` is 18 MB) and the Native AOT binary (60 MB) pass every probe under both containers, with output identical to JIT apart from timestamps and GUIDs: dynamic schema, SDL, introspection (with `DisableIntrospection(false)`), selections with fragments / aliases / `@skip`, enums, cost report, parallel root fields, request scope, interceptor, batching refused, Nitro off. Under Native AOT `RuntimeFeature.IsDynamicCodeSupported` is false and Hot Chocolate still builds and executes the dynamic schema.

The EF projection works in the trimmed binary (same SQL and results as JIT, compiled model). Under Native AOT all three projection queries fail as in spike 1: `System.InvalidOperationException: Query wasn't precompiled and dynamic code isn't supported with NativeAOT.`

The sample needs the same two `TrimmerRootAssembly` items (it has them now; the package ships them in `buildTransitive`), or an equivalent `ILLink` descriptor that keeps the interceptors' constructors; a narrower descriptor was not tried. The adapter could also register its schema with `disableDefaultSecurity: true` and add the parts it wants, but `DataLoaderRootFieldTypeInterceptor` is registered by `AddGraphQL` itself, so at least `HotChocolate.Types` must be kept either way.

#### Warnings

Distinct warnings, attributed by the owning method's namespace as in spike 1 (EF's shared helpers in `System.SharedTypeExtensions` and `System.Reflection.*` count as EF; `GreenDonut` counts as Hot Chocolate). With rooting, the rooted assemblies add warnings for code that a trim would otherwise remove.

Trimmed publish, rooted (510 distinct):

| Assembly | Count | Codes |
|---|---|---|
| EF Core | 450 | IL2026 x65, IL2055 x2, IL2060 x105, IL2062 x8, IL2067 x40, IL2069 x7, IL2070 x4, IL2071 x2, IL2072 x129, IL2073 x1, IL2074 x2, IL2075 x22, IL2076 x10, IL2077 x1, IL2081 x3, IL2087 x10, IL2090 x5, IL2091 x12, IL2092 x6, IL2093 x4, IL2111 x12 |
| Hot Chocolate (incl. GreenDonut) | 48 | IL2055 x1, IL2060 x2, IL2067 x8, IL2070 x5, IL2071 x1, IL2072 x8, IL2075 x13, IL2087 x10 |
| Autofac | 9 | IL2026 x1, IL2057 x1, IL2067 x2, IL2070 x1, IL2072 x4 |
| Probe code | 3 | IL2026 x3 (`Expression.Bind(MethodInfo, Expression)`, the member-init lambdas) |
| Nitro (ChilliCream.Nitro.App) | 0 | |
| YARP (Yarp.ReverseProxy) | 0 | |

Without rooting the trimmed publish has 481 distinct: Hot Chocolate 19 (IL2055 x1, IL2060 x1, IL2067 x1, IL2070 x2, IL2072 x3, IL2075 x11), the rest the same.

Native AOT publish, rooted (684 distinct, no ILC "will always throw" lines):

| Assembly | Count | Codes |
|---|---|---|
| EF Core | 606 | IL2026 x65, IL2046 x3, IL2055 x2, IL2060 x93, IL2062 x4, IL2067 x20, IL2069 x2, IL2070 x4, IL2071 x2, IL2072 x71, IL2074 x2, IL2075 x20, IL2076 x9, IL2081 x3, IL2087 x5, IL2090 x3, IL2091 x5, IL2092 x2, IL2093 x1, IL2111 x12, IL3002 x1, IL3050 x272, IL3051 x5 |
| Hot Chocolate (incl. GreenDonut) | 61 | IL2055 x1, IL2060 x2, IL2067 x8, IL2070 x5, IL2071 x1, IL2072 x8, IL2075 x13, IL2087 x10, IL3000 x1, IL3002 x1, IL3050 x11 |
| Autofac | 10 | IL2026 x1, IL2057 x1, IL2067 x2, IL2070 x1, IL2072 x4, IL3050 x1 |
| Probe code | 5 | IL2026 x3 (member-init lambdas), IL3050 x2 (`GenerateCreateScript`, a JIT-only probe switch) |
| EF's compiled model (probe) | 1 | IL3050 x1 (`Enum.GetValues(Type)` for `ProductStatus`, as in spike 1) |
| Microsoft.Extensions.DependencyModel | 1 | IL3002 x1 |
| Nitro, YARP | 0 | |

Without rooting the AOT publish has 649 distinct: Hot Chocolate 26 (IL3050 x5 instead of x11, IL2xxx as in the unrooted trimmed publish, IL3000 x1, IL3002 x1).

Hot Chocolate's AOT warnings are in `DefaultTypeInspector.GetEnumValues` and `FlagsEnumInterceptor` (`Enum.GetValues(Type)`), `NamedTypeBase<T>.SetTypeIdentity`, `TypeExtensions.ToRuntimeType` / `LeafTypeToRuntimeType`, `RelayIdFieldHelpers.RewriteType` (`MakeGenericType`), `PagingHelper.ApplyConfiguration`, `SubscribeAttribute`, a resolver-compiler helper, and `XmlDocumentationFileResolver` (IL3000 / IL3002). None fired on the probed paths. For `build/check-publish-warnings.sh` the third-party namespaces to add are `HotChocolate`, `GreenDonut` and, for the Autofac test host if it is ever published, `Autofac`; Nitro and YARP raise none.

### Deviations in the probe

- The brief puts the sample's model files into the probe by `Compile Include` link. The probe has its own copy (`ProbeShop.cs`) instead, because the projection probe needs `Product.StockLevels` and `StockLevel.Product`, which the sample does not have yet; the copy has no `[ApiContext]` and no generator runs over it.
- The probe project sets `TreatWarningsAsErrors=false` and suppresses the StyleCop documentation and layout rules; it is not in `LittleMonkeyGene.slnx`.
