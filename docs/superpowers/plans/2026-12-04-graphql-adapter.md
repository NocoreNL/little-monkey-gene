# GraphQL Adapter (Spike 2) Implementation Plan

> **Renamed after the review of pull request 9:** `GraphQLArgumentException` is now `GraphQLBadRequestException` and `GraphQLApiOptions` is now `GraphQLOptions`; this plan uses the new names.

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Serve every entity set of a marked `DbContext` as GraphQL on Hot Chocolate 16 (root lists with `where`, `order` and cursor paging, key lookups, nested selections up to a maximum depth, an insert mutation), entirely through the typed in-process API, and find out how it behaves under Autofac, parallel resolvers, trimming and Native AOT.

**Architecture:** A new package `LittleMonkeyGene.GraphQL` builds Hot Chocolate types at host start from EF Core's `IModel` and a generated descriptor table (`GraphQLEntitySet<T>`, `GraphQLProperty<T, TValue>`, navigations), using Hot Chocolate's dynamic schema API with plain delegate resolvers. Each root field is one pipeline operation through a request-scoped `ApiCaller<TContext>` that an HTTP request interceptor builds once per request. Nested selections are described as a protocol-neutral `EntitySelection` and turned by Core into one guarded `Select` (filters at every navigation, strict guard on references), so the adapter never writes a projection lambda.

**Tech Stack:** .NET 11 / C# 15, ASP.NET Core 11, EF Core 11 (SQLite in tests), `HotChocolate.AspNetCore` 16.7.8, `Autofac.Extensions.DependencyInjection` 11.0.2 (tests only), Roslyn incremental generator (netstandard2.0), xUnit v3 with AwesomeAssertions, `Microsoft.AspNetCore.Mvc.Testing`.

**Spec:** `/Users/jws/Library/Mobile Documents/iCloud~md~obsidian/Documents/little-monkey-gene-vault/GraphQL Adapter Design.md` (approved 2026-12-04). Read it first, all of it; this plan argues from it and does not repeat its reasons. Background: `OData Adapter Design.md`, `In-Process API Design.md` ("The rewriter's rules") and `Hook Pipeline Design.md` in the same folder; `docs/spike-1-findings.md` in this repository.

## Deviations from the spec (decided while planning)

- **Projection pieces need no Core generator change.** The spec puts the per-navigation `Where`/`Select`/`ToList` pieces in the Core generator's output. They already have a home: `NavigationBinding<TParent, TChild>` is constructed by the Core generator's `BuildModel()` with both types closed, so the closed templates live there (Task 3). Scalar member templates and the `new T()` template come from the GraphQL descriptors.
- **Entity-table reading is shared, not duplicated.** The spec allowed the GraphQL generator to duplicate the OData generator's reading code for this spike. Linking one shared reader into both (Task 2) costs about as much as copying it and removes the later refactor; `Literals` moves to Core for the same reason.

## Global Constraints

- Work on branch `feature/graphql-adapter` from `main`, not on `main`.
- Packages (add to `Directory.Packages.props`): `HotChocolate.AspNetCore` 16.7.8 (or the latest 16.x stable at build time; record which), `Autofac.Extensions.DependencyInjection` 11.0.2.
- All public types are in namespace `LittleMonkeyGene`, whatever folder they sit in. Generated code uses `global::`-qualified names.
- No `MakeGenericMethod`, `MakeGenericType`, `Activator`, `Type.GetProperty`/`GetField`/`GetMethod`/`GetConstructor`, `Expression.Compile`, `Expression.New(Type)` or untyped `Expression.Lambda(body, params)` in `LittleMonkeyGene.GraphQL` or `LittleMonkeyGene.Core`. Members and constructors come from compiler-written templates (`e => e.Name`, `() => new Category()`); closed generic methods come from templates inside generic classes (the `NavigationBinding<TParent, TChild>.WhereMethod` pattern).
- Argument values reach EF as parameters through Core's `Literals` (moved in Task 2), never `Expression.Constant(value)`.
- Never use Hot Chocolate's data middleware (`UseProjection`, `UseFiltering`, `UseSorting`, `UsePaging`, `AddFiltering`, `AddSorting`, `AddProjections`) on anything the adapter builds.
- `LittleMonkeyGene.Core` and `LittleMonkeyGene.GraphQL` set `IsAotCompatible=true` and build with 0 warnings under `TreatWarningsAsErrors`. Every public member in `src` has a real XML summary. StyleCop as configured. Tests use xUnit v3 and AwesomeAssertions only.
- Schema options on the generated schema: `DefaultQueryDependencyInjectionScope = Request`; HTTP request batching off; Nitro tool off unless the host turns it on; exception details left at Hot Chocolate's default.
- Defaults (all on `GraphQLOptions`, Task 4): `MaxSelectionDepth` 3; `PageSize` 100 (default and cap for `first`); `MaxEntitiesPerField` 10 000; `AssumedNestedListSize` 50; `where` limits `MaxFilterDepth` 32, `MaxFilterNodes` 200, `MaxFilterNavigations` 16.
- Error codes (`extensions.code`): `AUTH_NOT_AUTHENTICATED` (Forbidden, anonymous user), `AUTH_NOT_AUTHORIZED` (Forbidden, authenticated), `NOT_FOUND`, `INVALID`, `CONFLICT` (Conflict problem or unique-constraint `DbUpdateException`), `INVALID_ARGUMENT` (unsupported argument, bad cursor, depth, limits, materialisation cap, bad caller value), `INTERNAL` (missing required caller value, guard `NotSupportedException`, EF translation failure; logged, no detail). Each failing root field is null with one error carrying its path; other root fields are unaffected. Errors are produced inside the adapter's resolvers; no schema-wide `IErrorFilter`.
- Run one test class with `dotnet test --project <test project> --filter-class "*ClassName"`; everything with `dotnet test`.

## Out of scope

Update and delete mutations, paging inside nested lists, Relay global IDs and `node`, subscriptions, aggregation, `@defer`/`@stream`, persisted operations, backward paging, ordering a connection through a navigation (refused; see the spec's "Deferred" section), tuning single versus split queries, removing Nitro, a public projection API, OData `$expand`, owned types, `DateTime` properties, `IConfigureApi`, WebSockets.

## Review Focus

1. **A selection that names the same navigation twice under different aliases, or reaches an entity through a fragment** (`products { a: category { name } b: category { id } }`, `... on Product { category { name } }`) must load once and answer both, not throw or drop one. Test in Task 6.
2. **`first: 0`, `first` above `PageSize`, a negative `first`, and `after` from a different `order`** must give an empty page, a capped page, `INVALID_ARGUMENT`, and `INVALID_ARGUMENT` respectively, never `INTERNAL`. Tests in Task 8.
3. **A `where` value of the wrong kind for its property** (`price: { eq: "x" }` is caught by GraphQL validation, but `status: { eq: RETIRED }` on an enum, `name: { eq: null }`, and `eq: null` on a non-nullable `Int`) must filter correctly or give `INVALID_ARGUMENT`, never `INTERNAL`. Tests in Task 7.
4. **A request without `X-Tenant`, and one with `X-Tenant: abc`** must give tenant-less results (the sample's filters show no tenant rows) and `INVALID_ARGUMENT` respectively, never rows of every tenant. Tests in Task 6.
5. **A composite-key lookup with one key argument hidden by a filter** (`stockLevel(productId: <tenant 2 product>, warehouse: "A")` as tenant 1) must answer null, the same as a missing row. Test in Task 6.

---

## File structure

| File | Responsibility |
|---|---|
| `samples/Probes/GraphQLProbes/*` | Throwaway probes (Task 1); not in the solution; deleted in Task 11 |
| `src/LittleMonkeyGene.Core/Projection/EntitySelection.cs`, `NavigationSelection.cs` | Protocol-neutral description of what a request selected |
| `src/LittleMonkeyGene.Core/Projection/ProjectionBuilder.cs` | Selection → guarded `Expression<Func<T, T>>` |
| `src/LittleMonkeyGene.Core/InProcess/ApiQuery.cs` | Internal `Project`, applied after paging (keyset paging needs nothing new: it is a `Where`) |
| `src/LittleMonkeyGene.Core/Model/NavigationBinding*.cs` | Closed `Where`/`Select`/`ToList` templates for nested collections |
| `src/LittleMonkeyGene.Core/Model/Literals.cs` | Moved from OData: parameterised literals shared by both adapters |
| `src/LittleMonkeyGene.Generators/Tables/*` | Entity-table reading shared (linked) by the OData and GraphQL generators |
| `src/LittleMonkeyGene.GraphQL/LittleMonkeyGene.GraphQL.csproj` | New package; packs `LittleMonkeyGene.GraphQL.Generators.dll` under `analyzers/dotnet/cs`; pins Core `[x.y.z]` |
| `src/LittleMonkeyGene.GraphQL/Descriptors/*.cs` | `GraphQLEntitySet<T>`, `GraphQLProperty<T, TValue>`, `GraphQLReference<TParent, TChild>`, `GraphQLCollection<TParent, TChild>` and bases |
| `src/LittleMonkeyGene.GraphQL/Schema/*.cs` | Schema model from `IModel` + descriptors (names, warnings), Hot Chocolate type construction, cost data |
| `src/LittleMonkeyGene.GraphQL/Execution/*.cs` | Request interceptor and per-request state (caller, lock), resolvers, selection builder, `where` translator, cursor codec, error mapping, insert |
| `src/LittleMonkeyGene.GraphQL/GraphQLApiServiceCollectionExtensions.cs`, `GraphQLApiEndpointRouteBuilderExtensions.cs`, `GraphQLOptions.cs`, `GraphQLCallerValues{TContext}.cs` | Public surface |
| `src/LittleMonkeyGene.GraphQL.Generators/*` | Emits `Add{Context}GraphQL` and typed `Add` overloads |
| `samples/LittleMonkeyGene.Samples.Shop/*` | New navigations, optional reference, stock validator, GraphQL endpoint, regenerated compiled model |
| `tests/LittleMonkeyGene.GraphQL.Tests/*` | Unit, generator, HTTP, Autofac, parity and smoke tests |
| `build/check-package.sh`, `build/check-publish-warnings.sh`, `.github/workflows/ci.yml`, `tests/PackageConsumer/*` | Delivery |
| `docs/spike-2-findings.md` | Findings |

---

### Task 1: Probes (throwaway)

Answers the open questions before anything is built. No tests; the output is the first version of `docs/spike-2-findings.md`, which later tasks read.

**Files:**
- Create: `samples/Probes/GraphQLProbes/GraphQLProbes.csproj`, `Program.cs` (not in `LittleMonkeyGene.slnx`; references Core and the sample's model files by `Compile Include` link)
- Create: `docs/spike-2-findings.md`
- Modify: `Directory.Packages.props`

**Interfaces:**
- Produces: findings sections "Dynamic schema API", "Execution defaults", "Autofac", "Guarded projection in EF", "Trimmed and AOT publish". Tasks 4–6 use the exact Hot Chocolate members recorded under the first two.

- [ ] **Step 1: Branch and packages.** `git switch -c feature/graphql-adapter origin/main`; add the Global Constraints packages.
- [ ] **Step 2: Schema probe.** One object type `Item { id: Int!, name: String! }` and a root field `items` built with the dynamic API (`ITypeModule` / `ObjectTypeConfiguration` / `ObjectType.CreateUnsafe`), the resolver a plain `FieldResolverDelegate` returning a list, nested field resolvers that read the parent through `IResolverContext.Parent<T>()`. Serve it with `MapGraphQL` and the Nitro tool off. Record: the exact types and members used; how to name a schema; how a resolver reads its `ISelection` and child selections (fragments, aliases, `@skip` resolved); how to add `@listSize` / `@cost` data to a dynamic field.
- [ ] **Step 3: Execution probe.** Two async root fields that each record start/end timestamps: confirm they overlap (parallel). Set `DefaultQueryDependencyInjectionScope = Request` and confirm a scoped service resolved in two root fields is the same instance as `HttpContext.RequestServices`'. Write an `IHttpRequestInterceptor` that stores an object per HTTP request and read it from a resolver. Confirm how to switch off HTTP request batching. Record the members.
- [ ] **Step 4: Autofac probe.** Host the same app under `AutofacServiceProviderFactory`; record whether the schema builds and resolvers see request services without extra registration.
- [ ] **Step 5: Projection probe.** Over the sample's SQLite model (after adding, in the probe only, `Product.StockLevels` and `StockLevel.Product`), run by hand: `db.Categories.Select(c => new Category { Id = c.Id, Name = c.Name, Products = c.Products.Where(p => p.TenantId == 1).Select(p => new Product { Id = p.Id, Name = p.Name, Category = p.Category != null && p.Category.Name != "Archive" ? new Category { Id = p.Category.Id, Name = p.Category.Name } : null }).ToList() })`. Record: translates or not, the SQL, that literals are parameters. If it does not translate, write "Projection: fallback to one query per level" at the top of the findings and stop to report (Task 3 changes shape).
- [ ] **Step 6: Publish probe.** Trimmed and Native AOT publish of the probe (`-r osx-arm64` locally; `-p:TreatWarningsAsErrors=false -p:TrimmerSingleWarn=false`). Record warnings per assembly (Hot Chocolate, Nitro, YARP), whether the schema builds and introspection answers under AOT.
- [ ] **Step 7: Commit** `git add -A samples/Probes/GraphQLProbes docs/spike-2-findings.md Directory.Packages.props && git commit -m "spike: GraphQL, projection and AOT probes"`

---

### Task 2: Shared pieces for two adapters

Moves what both adapters need into one place before the second adapter copies it.

**Files:**
- Move: `src/LittleMonkeyGene.OData/Query/Literals.cs` → `src/LittleMonkeyGene.Core/Model/Literals.cs` (internal; Core gets `InternalsVisibleTo` for `LittleMonkeyGene.GraphQL` and `LittleMonkeyGene.GraphQL.Tests`)
- Create: `src/LittleMonkeyGene.Generators/Tables/EntityTableReader.cs`, `Tables/EntityTableModel.cs`, `Tables/EntityModel.cs`, `Tables/PropertyModel.cs`, `Tables/NavigationTableModel.cs` — the reading half of `ODataGenerator` (`ReadContext`, `Properties`, `IsDescribable`, `NotCreatableBecause`) and its models, renamed from `OData*Model`
- Modify: `src/LittleMonkeyGene.OData.Generators/ODataGenerator.cs`, `ODataEmitter.cs`, its `.csproj` (link `Tables/*`), delete `Models/*`
- Test: existing `tests/LittleMonkeyGene.Generators.Tests` OData snapshot tests and `tests/LittleMonkeyGene.OData.Tests`

**Interfaces:**
- Produces: `internal static class Literals` in Core with the same members as today. `EntityTableReader.Read(INamedTypeSymbol context, Compilation compilation) : EntityTableModel?` returning value-equatable models (`EntityTableModel { string Namespace; string ContextName; string ContextFullName; EquatableArray<EntityModel> Entities }`, `EntityModel { string SetName; string TypeFullName; string? NotCreatableBecause; EquatableArray<PropertyModel> Properties; EquatableArray<NavigationModel> Navigations }`, `PropertyModel { string Name; string TypeFullName; bool CanWrite }`). The GraphQL generator (Task 4) links the same files.

- [ ] **Step 1: Move `Literals`** to Core, update OData's usings; run `dotnet test --project tests/LittleMonkeyGene.OData.Tests`. Expected: PASS.
- [ ] **Step 2: Extract the reader** into `Tables/`, keeping the emitted text byte-identical. Run `dotnet test --project tests/LittleMonkeyGene.Generators.Tests`. Expected: PASS with unchanged snapshots.
- [ ] **Step 3: Run** `dotnet build` (0 warnings) and `dotnet test`. Expected: all pass.
- [ ] **Step 4: Commit** `git commit -am "refactor: share literals and entity-table reading between adapters"` (add moved files).

---

### Task 3: Guarded projection in Core

**Files:**
- Create: `src/LittleMonkeyGene.Core/Projection/EntitySelection.cs`, `NavigationSelection.cs`, `ProjectionBuilder.cs`
- Modify: `src/LittleMonkeyGene.Core/InProcess/ApiQuery.cs`, `Model/NavigationBinding.cs`, `Model/NavigationBinding{TParent,TChild}.cs`, `Guards/GuardSession.cs` (add `internal IReadOnlyList<string> KeyNames(Type entityType)` over its index)
- Test: `tests/LittleMonkeyGene.Core.Tests/ProjectionTests.cs` (Sales model: `Customer` with optional `Address`, `Orders`, `Order.Lines`, `Order.Customer`; tenant filter; `DenyCustomers`)

**Interfaces:**
- Produces (all internal; GraphQL sees them through `InternalsVisibleTo`):
  - `internal sealed class EntitySelection` — `Type EntityType`, `NewExpression Create`, `IReadOnlyList<LambdaExpression> Members`, `IReadOnlyList<NavigationSelection> Navigations`; ctor `(NewExpression create, IReadOnlyList<LambdaExpression> members, IReadOnlyList<NavigationSelection> navigations)` validates: `create.Type` is the entity type and has no arguments; every member is `e => e.Prop` on its own parameter with `e.Type == EntityType` and the property has a setter; navigation names unique. `int Depth` (0 without navigations). `static string? PathDeeperThan(EntitySelection selection, int maxDepth)` returns the first path over the limit as `products/stockLevels/product`, or null.
  - `internal sealed record NavigationSelection(string Name, EntitySelection Child)`.
  - `ApiQuery<T>.Project(EntitySelection selection) : ApiQuery<T>` — allowed once, after any `Where`/ordering/paging (it does not change which rows; it shapes them). Analyse: for each navigation path `basePath + hops`, `session.AddOccurrence(childType, path)` (which also touches the type, so its authorizers run); throws `InvalidOperationException` when a selection at any level lacks one of `session.KeyNames(type)` among its members. Build: after paging, `QueryOperators.Select(query, ProjectionBuilder.Build<T>(selection, session, basePath, model))`.
  - `NavigationBinding.ProjectCollection(Expression collection, LambdaExpression? filter, LambdaExpression childProjection) : Expression` — `ToList(Select(Where(collection, filter), childProjection))` with `Enumerable.Where<TChild>`, `Enumerable.Select<TChild, TChild>`, `Enumerable.ToList<TChild>` taken from templates; no `Where` when `filter` is null. `NavigationBinding.Access(Expression parent) : Expression` (the template body inlined).
  - `ProjectionBuilder.Build<T>(EntitySelection, GuardSession, IReadOnlyList<NavigationHop> basePath, ApiModel model) : Expression<Func<T, T>>` — `MemberInit(create, Bind(member, access)...)`; a reference becomes `Condition(AndAlso(NotEqual(access, null), filterInlined ?? true), childInit, Constant(null, childType))` (the **strict** guard); a collection becomes `ProjectCollection(...)` with `session.FiltersAt(childType, path)`; a navigation whose property type cannot take a `List<TChild>` throws `NotSupportedException` naming it.

- [ ] **Step 1: Write the failing tests** in `ProjectionTests`:
  - `Projects_only_selected_members_and_keys`: `Query<Customer>().Project(sel(Name))` → throws `InvalidOperationException` mentioning `Id`; with `Id, Name` → every result has `Age == 0`, `Name` set.
  - `Collection_filters_apply_at_the_navigation`: tenant 1 caller, `customers { id orders { id } }` → no order of tenant 2 in any `Orders` list, including under a customer that has orders of both tenants.
  - `Missing_and_hidden_references_read_as_null`: a customer without address → `Address.Should().BeNull()`; a customer whose address is tenant 2 → `BeNull()`; a visible address → `City` set.
  - `Two_levels_apply_filters_on_each_level`: `orders { customer { address { city } } }` as tenant 1 with a tenant-2 address on a tenant-1 customer → address null, customer present.
  - `A_denied_type_in_the_selection_denies_the_operation`: selection reaching `Customer` with `DenyCustomers` registered → `Problem.Kind.Should().Be(ProblemKind.Forbidden)`.
  - `Depth_is_reported_with_its_path`: `EntitySelection.PathDeeperThan(threeLevelSelection, 2).Should().Be("orders/customer/address")`.
  - `Literals_in_filters_are_parameters`: capture the SQL (existing logging helper) of a projected query with a tenant filter; it contains `@` parameters, no tenant number literal.
- [ ] **Step 2: Run** `dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*ProjectionTests"`. Expected: FAIL (types missing).
- [ ] **Step 3: Implement** the interfaces above.
- [ ] **Step 4: Run** the class, then `dotnet test`. Expected: all pass, 0 warnings, and the AOT analyzer clean on Core.
- [ ] **Step 5: Commit** `git commit -m "core: guarded projection of protocol-neutral selections"` (add new files).

---

### Task 4: GraphQL package, descriptors, generator and schema model

**Files:**
- Create: `src/LittleMonkeyGene.GraphQL/LittleMonkeyGene.GraphQL.csproj` (as the OData project: `IsAotCompatible`, framework reference, `HotChocolate.AspNetCore`, Core `PrivateAssets="none"`, `PinCoreVersion`, `AddGeneratorToPackage`, `InternalsVisibleTo` tests)
- Create: `src/LittleMonkeyGene.GraphQL/Descriptors/GraphQLEntitySet.cs`, `GraphQLEntitySet{T}.cs`, `GraphQLProperty{T}.cs`, `GraphQLProperty{T,TValue}.cs`, `GraphQLNavigation.cs`, `GraphQLReference.cs`, `GraphQLCollection.cs`
- Create: `src/LittleMonkeyGene.GraphQL/Schema/GraphQLSchemaModel.cs`, `Schema/GraphQLNames.cs`, `GraphQLOptions.cs`
- Create: `src/LittleMonkeyGene.GraphQL.Generators/*` (generator, emitter; links `Tables/*` and the shared files the OData generator links)
- Modify: `LittleMonkeyGene.slnx`
- Create: `tests/LittleMonkeyGene.GraphQL.Tests/LittleMonkeyGene.GraphQL.Tests.csproj` (as OData's tests, plus Autofac)
- Test: `tests/LittleMonkeyGene.GraphQL.Tests/SchemaModelTests.cs`, `tests/LittleMonkeyGene.Generators.Tests/GraphQLGeneratorTests.cs`

**Interfaces:**
- Produces (public, XML-documented; the generator emits exactly these calls):
  - `GraphQLEntitySet<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(string name, Expression<Func<T>>? create, Func<T>? createInstance, IReadOnlyList<GraphQLProperty<T>> properties, IReadOnlyList<GraphQLNavigation<T>> navigations)`; the generator emits `static () => new T()` for both, or `null` for both when `T` is not creatable. Internal: `NewExpression? CreateExpression` (the template's body, used by projections), `Func<T>? CreateInstance` (used by inserts). Without `create` the entity is left out of the GraphQL schema with a warning, because it cannot be projected.
  - `GraphQLProperty<T, TValue>(string name, Expression<Func<T, TValue>> template, Func<T, TValue> get, Action<T, TValue>? set)`; internal `LambdaExpression Template`, `Expression Access(Expression)`, `Expression Literal(object? value)` (through `Literals`; throws `GraphQLBadRequestException` on a value it cannot convert), `object? Get(T)`, `void Set(T, object?)`, `ApiQuery<T> Order(ApiQuery<T> query, bool descending, bool then)`.
  - `GraphQLReference<TParent, TChild>(string name, Expression<Func<TParent, TChild?>> template)`, `GraphQLCollection<TParent, TChild>(string name, Expression<Func<TParent, IEnumerable<TChild>>> template)`; internal `Access`, `Any`, `All` as in OData.
  - `public sealed class GraphQLOptions` with the Global Constraints defaults and `Validate()` (all positive; `PageSize <= MaxEntitiesPerField`).
  - `internal sealed class GraphQLSchemaModel` — `static GraphQLSchemaModel Build(IModel model, IReadOnlyList<GraphQLEntitySet> sets, GraphQLOptions options, ILogger logger)`; `IReadOnlyList<Entity> Entities`, `Entity? Find(Type clrType)`, `Entity? FindByTypeName(string graphQLTypeName)`. The nested `internal sealed class GraphQLSchemaModel.Entity` exposes `GraphQLEntitySet Set` and, per entity: GraphQL type name, list field name (camelCase set name), lookup field name (camelCase entity type name), key properties in `IModel` order, scalar properties with their Hot Chocolate scalar name, navigations with target and nullability, `bool CanInsert`, insert input properties (writable, not `ValueGenerated.OnAdd`, not computed). `IReadOnlyList<string> Warnings`.
- Generated (by the GraphQL generator for each marked context, only when `LittleMonkeyGene.GraphQL` is referenced): `public static IRequestExecutorBuilder Add{Context}GraphQL(this IServiceCollection services, Action<GraphQLOptions>? configure = null)` calling `GraphQLApiServiceCollectionExtensions.AddGraphQLApi<TContext>(services, static () => [ ...sets... ], configure)` (Task 5), and `public static GraphQLCallerValues<TContext> Add(this GraphQLCallerValues<TContext> values, TValue value)` per caller-context value type.

Rules for `GraphQLSchemaModel.Build` (spec, "The schema"): left out with one warning each — keyless types, derived types without their own set, owned references and collections, properties of type `DateTime`/`DateTime?` or of unsupported CLR types, properties without a descriptor (shadow), entities whose `create` is null (left out, see above), navigations whose CLR property type is not one of `List<T>`, `IList<T>`, `ICollection<T>`, `IEnumerable<T>`, `IReadOnlyList<T>`, `IReadOnlyCollection<T>`. A key property without a descriptor → `InvalidOperationException`. Two fields with the same root name → `InvalidOperationException` naming both sets. Scalar map: `int`→`Int`, `long`→`Long`, `short`→`Short`, `byte`→`Byte`, `decimal`→`Decimal`, `double`/`float`→`Float`, `bool`→`Boolean`, `string`→`String`, `Guid`→`UUID`, `DateTimeOffset`→`DateTime`, `DateOnly`→`Date`, `TimeOnly`→`LocalTime`, `TimeSpan`→`TimeSpan`, `byte[]`→`Base64String`, enums → GraphQL enum named after the CLR enum, values in `UPPER_SNAKE_CASE` from `Enum.GetNames`.

- [ ] **Step 1: Write the failing tests:** `SchemaModelTests` over small hand-written descriptor tables (copy the OData tests' `Models/` pattern): names (`products`, `product`, `stockLevel(productId, warehouse)`), each "left out" rule with its warning text, the key-without-descriptor and name-collision exceptions, the scalar map, `CanInsert` and insert inputs (generated key excluded). `GraphQLGeneratorTests`: not emitted without the package reference; snapshot of the Shop context's output.
- [ ] **Step 2: Run** both classes. Expected: FAIL.
- [ ] **Step 3: Implement** package, descriptors, options, schema model and generator.
- [ ] **Step 4: Run** the classes, `dotnet build` (0 warnings), `dotnet test`. Expected: all pass.
- [ ] **Step 5: Commit** `git commit -m "graphql: package, descriptors, generator and schema model"`.

---

### Task 5: Sample model changes, registration, mapping and the request interceptor

**Files:**
- Modify: `samples/LittleMonkeyGene.Samples.Shop/Shop.cs` (add `Product.StockLevels : List<StockLevel>`, `StockLevel.Product : Product` with FK `ProductId`, `Product.ReplacedById : int?` and `Product.ReplacedBy : Product?`), `Hooks.cs` (`StockLevelProductCheck : IValidate<StockLevel>` — rejects with "invalid" when the caller cannot see `ProductId` through `context.Set<Product>()` with filters, as `TenantCheck` does), `Program.cs` (GraphQL registration and mapping as in the spec's snippet), `ShopSeed` (a product with a missing `ReplacedBy`, one replaced by a visible product, one by a tenant-2 product; stock levels for two warehouses)
- Regenerate: `samples/LittleMonkeyGene.Samples.Shop/CompiledModels/*` (`dotnet ef dbcontext optimize --nativeaot`, as `docs/spike-1-findings.md` describes)
- Create: `src/LittleMonkeyGene.GraphQL/GraphQLApiServiceCollectionExtensions.cs`, `GraphQLApiEndpointRouteBuilderExtensions.cs`, `GraphQLCallerValues{TContext}.cs`, `Execution/GraphQLService{TContext}.cs`, `Execution/GraphQLRequestInterceptor{TContext}.cs`, `Execution/GraphQLRequestState.cs`, `Execution/GraphQLBadRequestException.cs`
- Test: `tests/LittleMonkeyGene.GraphQL.Tests/Http/ShopFactory.cs`, `Http/GraphQLClient.cs` (posts a query, returns `data` and `errors` as `JsonElement`), `Http/RegistrationTests.cs`; re-run `tests/LittleMonkeyGene.OData.Tests`

**Interfaces:**
- Consumes: `GraphQLSchemaModel` (Task 4), `RequestCallers.Create` (Core).
- Produces:
  - `public static IRequestExecutorBuilder AddGraphQLApi<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(this IServiceCollection services, Func<IReadOnlyList<GraphQLEntitySet>> sets, Action<GraphQLOptions>? configure = null) where TContext : DbContext` — registers `GraphQLService<TContext>` (singleton: options, sets, `ApiModel`, logger, lazily built `GraphQLSchemaModel` from `IModel` of a context created in a fresh startup scope), a hosted service that builds the schema model **and** warms the request executor at start, the named schema `typeof(TContext).Name` with the Global Constraints options, the bridged services (`AddApplicationService`), and the interceptor. Returns the schema's `IRequestExecutorBuilder`.
  - `public static GraphQLEndpointConventionBuilder MapGraphQLApi<TContext>(this IEndpointRouteBuilder endpoints, string path, Action<GraphQLCallerValues<TContext>>? values = null)` — stores `values` on the service (throws if mapped twice), maps the named schema with Nitro off.
  - `public sealed class GraphQLCallerValues<TContext>` — `HttpContext Http`, `With<TValue>(TValue)`, same rules as `ODataCallerValues<TContext>`.
  - `public sealed class GraphQLBadRequestException : Exception` — thrown by host callbacks and the adapter for `INVALID_ARGUMENT`.
  - The XML docs of `AddGraphQLApi` and of the generated `Add{Context}GraphQL` say that a host field added to a generated type sees only what the root query loaded (an unselected navigation reads as its default) and that host fields do not run through the pipeline unless they call the in-process API.
  - `internal sealed class GraphQLRequestState` — built once per HTTP request by the interceptor: `ApiCaller<TContext> Caller` (or the captured exception of the callback, rethrown by the first resolver that asks, as `INVALID_ARGUMENT` for `GraphQLBadRequestException`, else `INTERNAL`), `SemaphoreSlim? OperationLock` (non-null when no `IDbContextFactory<TContext>` is registered), `int EntitiesLoaded` (per root field counter lives in the resolver, not here). Stored in the request's global state under one key; `static GraphQLRequestState Get(IResolverContext)`.

- [ ] **Step 1: Write the failing tests** in `RegistrationTests`: `__typename` query answers; `products` exists in introspection with type `ProductsConnection!`; `MapGraphQLApi` before `AddShopContextGraphQL` throws naming the call; the schema is built at start (a host whose model has a key without descriptor fails in `StartAsync`, not on the first request); two root fields in one request see the same `GraphQLRequestState` (a test-only field via the returned `IRequestExecutorBuilder`); a test-only host field that injects `CurrentTenant` sees the tenant from `X-Tenant: 1`; `X-Tenant: abc` on any query → error code `INVALID_ARGUMENT`.
- [ ] **Step 2: Run** `dotnet test --project tests/LittleMonkeyGene.GraphQL.Tests --filter-class "*RegistrationTests"`. Expected: FAIL.
- [ ] **Step 3: Implement** the sample changes, regenerate the compiled model, implement the interfaces.
- [ ] **Step 4: Run** the class, then `dotnet test` (OData tests must still pass with the new navigations; update only tests whose `$metadata` snapshot gains the new navigation properties). Expected: all pass.
- [ ] **Step 5: Commit** `git commit -m "graphql: registration, mapping, per-request caller and sample model"`.

---

### Task 6: Reads — root lists, lookups and nested selections

**Files:**
- Create: `src/LittleMonkeyGene.GraphQL/Schema/GraphQLTypeFactory.cs` (Hot Chocolate object, connection, page-info and payload types from `GraphQLSchemaModel`), `Execution/SelectionBuilder.cs`, `Execution/ReadResolvers.cs`, `Execution/ProblemErrors.cs`, `Execution/OperationGate.cs`
- Test: `tests/LittleMonkeyGene.GraphQL.Tests/Http/ReadTests.cs`, `Http/NestingTests.cs`, `Http/ParallelTests.cs`

**Interfaces:**
- Consumes: `EntitySelection`, `ApiQuery<T>.Project` (Task 3); `GraphQLRequestState` (Task 5).
- Produces:
  - `SelectionBuilder.Build(GraphQLSchemaModel.Entity entity, ISelection selection, IResolverContext context, int maxDepth) : EntitySelection` — from Hot Chocolate's compiled selections (fragments, aliases, `@skip`/`@include` already applied); merges `nodes` and `edges.node`; merges aliases of one navigation; always adds key members; throws `GraphQLBadRequestException("Selection too deep at products/stockLevels/product/category (maximum 3).")` from `EntitySelection.PathDeeperThan`.
  - `OperationGate.RunAsync<TResult>(GraphQLRequestState state, Func<Task<TResult>> operation)` — awaits `OperationLock` when present; every adapter operation goes through it.
  - `ProblemErrors.ToError(Problem problem, ClaimsPrincipal user, Path path) : IError` and `ProblemErrors.FromException(Exception, Path, ILogger) : IError` implementing the Global Constraints code table. `DbUpdateException` other than concurrency → `CONFLICT` with the message "The item conflicts with an existing one." and no database text.
  - Resolvers: root list (no arguments yet besides `first`, which Task 8 completes; until then `first` caps at `PageSize`), lookup by key arguments (`Where` with one equality per key from `Access` + `Literal`, `Project`, `FirstOrDefaultAsync`), nested fields read through the descriptors' `Get`. Root field counts materialised entities (walk the result through the descriptors) and fails with `INVALID_ARGUMENT` above `MaxEntitiesPerField`.

- [ ] **Step 1: Write the failing tests:**
  - `ReadTests`: tenant 1 sees only its products in `products { nodes { id name } }`; `product(id:)` of a tenant 2 product → `null`, no error; `stockLevel(productId:, warehouse:)` found and hidden-by-filter (Review Focus 5); anonymous request → `products` null with `AUTH_NOT_AUTHENTICATED` (the sample's `ProductAuthorizer`), sibling `categories` still answered; no `X-Tenant` → no tenant rows (Review Focus 4); a required caller value missing (test host without callback) → `INTERNAL`, message without detail.
  - `NestingTests`: `products { nodes { category { products { name } } } }` as tenant 1 lists no tenant-2 product at level 2; `stockLevels { nodes { product { category { name } } } }` gives null `product` for a retired product and null `category` for the Archive category; `replacedBy` null for missing, null for a tenant-2 target, set for a visible one; aliases and a fragment (Review Focus 1); depth 4 → `INVALID_ARGUMENT` naming the path, before any hook runs (the test's recording authorizer did not run); the materialisation cap set to 5 → `INVALID_ARGUMENT`.
  - `ParallelTests`: `{ a: products {…} b: categories {…} }` without a factory succeeds 50 times in a row (no EF concurrency exception); with `AddDbContextFactory` registered in a test host, both fields succeed and a recording hook shows overlap is allowed.
- [ ] **Step 2: Run** the three classes. Expected: FAIL.
- [ ] **Step 3: Implement** the interfaces.
- [ ] **Step 4: Run** the classes, then `dotnet test`. Expected: all pass.
- [ ] **Step 5: Commit** `git commit -m "graphql: root lists, lookups and guarded nested selections"`.

---

### Task 7: `where`

**Files:**
- Create: `src/LittleMonkeyGene.GraphQL/Schema/FilterInputFactory.cs` (`{Entity}FilterInput` with `and`, `or`, per-property operation inputs, nested reference filters, `some`/`all`/`none` for collections), `Execution/WhereTranslator.cs`
- Test: `tests/LittleMonkeyGene.GraphQL.Tests/Query/WhereTranslatorTests.cs`, `Http/WhereTests.cs`

**Interfaces:**
- Produces: `WhereTranslator.Translate<T>(GraphQLSchemaModel.Entity entity, IValueNode where, GraphQLOptions options) : Expression<Func<T, bool>>`. Operations: `eq`, `neq`, `gt`, `gte`, `lt`, `lte` on every scalar; `contains`, `startsWith`, `endsWith` on strings; `eq: null`/`neq: null` on nullable properties and references; string ordering comparisons through `string.Compare(a, b) op 0`; enums compared on the enum type. Every literal through `GraphQLProperty.Literal`. Counts depth, nodes and navigations while walking and throws `GraphQLBadRequestException` naming the limit. Never reuses a `ParameterExpression` across lambdas (rewriter rule 9).

- [ ] **Step 1: Write the failing tests:** `WhereTranslatorTests` — each operation to the expected shape (compare `ToString()` of the body), literals as member access on a closure (not `ConstantExpression` of the value), `some`/`all`/`none` shapes, `and`/`or` nesting, each limit at limit (ok) and limit+1 (refused), `eq: null` on non-nullable `Int` refused (Review Focus 3), enum `eq: RETIRED`. `WhereTests` over HTTP — `products(where: { category: { name: { eq: "Archive" } } })` as tenant 1 returns nothing (filter inside the predicate); `categories(where: { products: { some: { name: { eq: "Drill" } } } })` as tenant 1 finds nothing when only tenant 2 has a Drill; a `startsWith` filter; SQL of one request contains parameters only.
- [ ] **Step 2: Run** both classes. Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** the classes, then `dotnet test`. Expected: all pass.
- [ ] **Step 5: Commit** `git commit -m "graphql: where translated through the guard rewriter"`.

---

### Task 8: `order`, cursor paging, `totalCount` and cost data

**Files:**
- Create: `src/LittleMonkeyGene.GraphQL/Schema/SortInputFactory.cs` (`{Entity}SortInput`, root scalar properties only), `Execution/CursorCodec.cs`, `Execution/KeysetPredicate.cs`
- Modify: `Schema/GraphQLTypeFactory.cs` (arguments `where`, `order`, `first`, `after`; `@listSize(slicingArguments: ["first"])` on connections, assumed size `AssumedNestedListSize` on nested lists), `Execution/ReadResolvers.cs`
- Test: `tests/LittleMonkeyGene.GraphQL.Tests/Query/CursorTests.cs`, `Http/PagingTests.cs`

**Interfaces:**
- Produces:
  - `CursorCodec.Encode(string orderSignature, IReadOnlyList<object?> values) : string` and `Decode(string cursor, string expectedSignature, IReadOnlyList<Type> valueTypes) : IReadOnlyList<object?>` — base64url of a compact JSON array `[signature, v1, v2, …]`; values typed by the column's `ValueType` through the same conversion as `Literal`; signature = the ordering as `name:ASC|name:DESC|…` including the appended key; any mismatch or malformed input → `GraphQLBadRequestException("The cursor does not belong to this ordering.")`.
  - `KeysetPredicate.Build<T>(IReadOnlyList<(GraphQLProperty<T> Column, bool Descending)> columns, IReadOnlyList<object?> values) : Expression<Func<T, bool>>` — `(a > x) || (a == x && b > y) || …`, `<` for descending, strings through `string.Compare`, nulls with an explicit branch that follows SQLite's order (NULL first ascending); the column list always ends with the key properties (ascending, as Core appends them).
  - Root list resolver: refuses an `order` that names a navigation (cannot happen through the schema; asserted); applies `where`, keyset from `after`, ordering, `Take(first + 1)`, `Project`; `hasNextPage` from the extra row; `endCursor` from the last returned row's column values (read through `Get` on the projected row; every ordering column is added to the selection's members, so nothing is read unguarded); `startCursor`, `hasPreviousPage: false`. `totalCount` runs `CountAsync` with the same `where` as a separate operation through `OperationGate`, only when selected.

- [ ] **Step 1: Write the failing tests:** `CursorTests` — round trip per supported scalar type including `null`, `Guid`, `decimal`, `DateTimeOffset`, enums; tampered base64, wrong signature, wrong value type → `GraphQLBadRequestException`; keyset shapes for ascending, descending, nullable and composite keys. `PagingTests` over HTTP — tenant 1's 250 smoke products paged with `first: 100` reach the end in three pages, no duplicates, no gaps, no empty trailing page, for `order: [{ price: DESC }]` and the default order; `first: 0`, `first: 500`, `first: -1`, `after` from another `order` (Review Focus 2); `totalCount` equals the filtered count beside a sibling root field without a factory; `order: { category: … }` is rejected by GraphQL validation (the field does not exist).
- [ ] **Step 2: Run** both classes. Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** the classes, then `dotnet test`. Expected: all pass.
- [ ] **Step 5: Commit** `git commit -m "graphql: order, cursor connections, totalCount and cost data"`.

---

### Task 9: Insert mutation

**Files:**
- Create: `src/LittleMonkeyGene.GraphQL/Schema/MutationTypeFactory.cs` (`Create{Entity}Input`, `Create{Entity}Payload { <key fields>, {entity}: {Entity} }`, field `create{Entity}`), `Execution/InsertResolver.cs`
- Test: `tests/LittleMonkeyGene.GraphQL.Tests/Http/InsertTests.cs`

**Interfaces:**
- Produces: `InsertResolver` — builds `T` with `CreateInstance` and `Set` per input field; `InsertAsync` through `OperationGate`; on success the payload's key fields come from the inserted entity and `{entity}` is re-read by key with the field's nested selection (`Where` + `Project` + `FirstOrDefaultAsync`) as a separate operation; any failure of the re-read becomes an error on the `{entity}` field only, with the field null. Problems of the insert itself map through `ProblemErrors` onto the mutation field.

- [ ] **Step 1: Write the failing tests:** valid insert → payload key and `product { name category { name } }`; `PriceValidator` rejection → `INVALID`; client value for the generated key is not in the input type (GraphQL validation error); `TenantStamp` sets the tenant, `tenantId: 2` as tenant 1 → `INVALID`; duplicate composite key on `createStockLevel` → `CONFLICT` with the fixed message; `createStockLevel` for a tenant-2 product as tenant 1 → `INVALID` (`StockLevelProductCheck`); payload re-read denied (test authorizer on `Category` denies reads, insert a product selecting `product { category { name } }`) → the key fields are present, `product` is null with an error at `createProduct.product`, the row exists in the database.
- [ ] **Step 2: Run** `--filter-class "*InsertTests"`. Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** the class, then `dotnet test`. Expected: all pass.
- [ ] **Step 5: Commit** `git commit -m "graphql: insert mutation with a payload that never fails a committed insert"`.

---

### Task 10: Autofac and protocol parity

**Files:**
- Create: `tests/LittleMonkeyGene.GraphQL.Tests/Containers/AutofacShopFactory.cs` (the sample's `Program` under `AutofacServiceProviderFactory` via `WebApplicationFactory.WithWebHostBuilder` / `IHostBuilder.UseServiceProviderFactory`), `Containers/AutofacTests.cs`, `Parity/ParityTests.cs`

**Interfaces:**
- Consumes: everything above; OData over the same host.

- [ ] **Step 1: Write the tests:**
  - `AutofacTests`: run the `ReadTests`, `NestingTests` and `InsertTests` scenarios (make those classes abstract over a factory, with Microsoft-DI and Autofac subclasses), plus OData `GET /odata/Products` and `POST /odata/Products` under Autofac; one subclass registers `AddDbContextFactory`.
  - `ParityTests` (tenant 1): for (a) `price gt 10` ordered by name, first 20; (b) category name `Tools` through the navigation; (c) products whose category is hidden — OData, GraphQL and `IApi<ShopContext>.For(user).For(new Tenant(1))` return the same product ids in the same order.
- [ ] **Step 2: Run** both classes. Expected: PASS where the design holds; any Autofac difference is a finding — fix it in `src/` if the adapter is wrong, otherwise record the registration a host must add and pin it in the test.
- [ ] **Step 3: Commit** `git commit -m "graphql: Autofac host and protocol parity tests"`.

---

### Task 11: Delivery, publish smoke tests and findings

**Files:**
- Modify: `build/check-package.sh` (kind `graphql`: generator under `analyzers/dotnet/cs`, signed, SourceLink, Core pinned `[x.y.z]`), `build/check-publish-warnings.sh` (accept `HotChocolate`, `GreenDonut`, `ChilliCream.Nitro`, `Yarp` namespaces; record which actually warn), `.github/workflows/ci.yml` (pack and check the GraphQL package; GraphQL smoke tests in `publish-trimmed` and `publish-aot`; DotNetDocs gets the assembly), `tests/PackageConsumer/*` (references the GraphQL package, maps one endpoint), `samples/LittleMonkeyGene.Samples.Shop/LittleMonkeyGene.Samples.Shop.csproj` (`WarningsNotAsErrors` additions, one line per code)
- Create: `tests/LittleMonkeyGene.GraphQL.Tests/Smoke/SmokeScenarios.cs`, `InProcessSmokeTests.cs`, `PublishedSmokeTests.cs` (skipped unless `GRAPHQL_SMOKE_URL`; `GRAPHQL_SMOKE_AOT=1` reduces to introspection plus one data query that must answer `INTERNAL`)
- Modify: `docs/spike-2-findings.md`, `README.md` (status line: GraphQL endpoint exists), the vault notes `GraphQL Adapter Design.md` (Implementation status section), `Hook Pipeline Design.md` (open question 3 answered, nested GraphQL selections built), `In-Process API Design.md` (GraphQL row), `Introduction.md`
- Delete: `samples/Probes/GraphQLProbes`

- [ ] **Step 1: Smoke scenarios** as listed in the spec's "Trimming and AOT" (trimmed: introspection, root list with `where`/`order`/paging to the end, lookup, composite key, two-level nesting with a filter on each level, hidden and missing optional reference, `totalCount`, `createProduct` with the tenant rule, tenant from the callback). Run in process: `dotnet test --project tests/LittleMonkeyGene.GraphQL.Tests --filter-class "*InProcessSmokeTests"`. Expected: PASS.
- [ ] **Step 2: Publish locally** trimmed and AOT as in `docs/spike-1-findings.md`, run `PublishedSmokeTests` against each binary, run `build/check-publish-warnings.sh` on each log. Expected: trimmed all pass and no warning from our code; AOT introspection passes and the data query answers `INTERNAL`.
- [ ] **Step 3: Package checks** `dotnet pack -c Release` and `build/check-package.sh <nupkg> graphql`; `tests/PackageConsumer` builds. Expected: OK.
- [ ] **Step 4: Findings** — answers to the four questions, where the design bent, warning baselines per assembly, the Nitro cost observed in the publish size, what the projection's SQL looks like for two levels, Autofac notes, and what the `where` and `$filter` translators could share.
- [ ] **Step 5: Run** `dotnet build` (0 warnings) and `dotnet test`. Expected: all pass.
- [ ] **Step 6: Commit** `git commit -m "graphql: delivery, publish smoke tests and spike 2 findings"`; the vault is committed in its own repository.
