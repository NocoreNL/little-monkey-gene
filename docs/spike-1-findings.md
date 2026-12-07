# Spike 1 findings: the OData adapter

Date: 2026-12-04. Stack: .NET SDK 11.0.100, EF Core 11.0.0 (SQLite), Microsoft.OData.Core / Edm 9.0.0, xUnit v3 4.0.3, AwesomeAssertions 9.6.0. Built on macOS arm64; the publish jobs were run locally with `-r osx-arm64` and are written for `linux-x64` on `ubuntu-latest` in CI.

The first half of this document is the result of the spike. The second half ("Probe results") is the record of the throwaway probes that came first and set the course.

## Answers to the three questions

1. **Fit: yes.** `Microsoft.OData.Core` / `Edm` 9 sits on top of the hook pipeline without bending it. ODataLib parses the URL and the body; the adapter translates the semantic tree into calls on the typed in-process API (`ApiQuery<T>`, `InsertAsync`), so every read and insert runs through the guard rewriter, read authorization, filters and insert hooks. Predicates that navigate (`Category/Name eq 'Tools'`, `Products/any(...)`, `$orderby=Category/Name`) are rewritten like any other lambda, so a filter on the target applies inside them: `Categories?$filter=Products/any(p: p/Name eq 'Drill')` finds nothing for tenant 1. The adapter never queries a `DbContext` itself, and a search of `src/LittleMonkeyGene.OData` and `src/LittleMonkeyGene.Core` for `MakeGeneric`, `Activator.`, `GetMethod(`, `GetProperty(`, `.Compile()`, `GetCustomAttribute` and `GetTypes(` finds nothing: everything that needs a concrete type is generated (the descriptor table, `AddShopContextOData`). What reflection remains is light and trim/AOT-safe: enum handling in `ValueConverter` and `EdmTypes` uses `Enum.TryParse(Type, ...)`, `Enum.ToObject`, `Enum.GetNames` / `GetValuesAsUnderlyingType` and `IsDefined(typeof(FlagsAttribute))`, none of which the trimmer or ILC warns about. The anti-goal is generic instantiation at runtime (`MakeGeneric*`), `Activator` and member lookup by name, not every use of `System.Type`.
2. **Trimming and AOT.**
   - A **trimmed** self-contained publish of the sample works end to end: all 18 runnable smoke scenarios pass against the published binary (the other one is the Native AOT scenario). EF Core needs its compiled model for that (see "Trimmed and Native AOT publish of the sample"); our own assemblies produce no trim warnings.
   - Under **Native AOT**, the service document and `$metadata` work (the EDM model is built from the compiled EF model), and every data request fails exactly as EF's documentation says. The binary logs:
     `System.InvalidOperationException: Query wasn't precompiled and dynamic code isn't supported with NativeAOT.` at `Microsoft.EntityFrameworkCore.Query.Internal.QueryCompiler.ExecuteCore`, and the client gets `500`. The adapter composes every query per request from the URL, so precompiled queries cannot cover it. That is the expected answer, not a failure of the spike: an AOT data path needs either EF support for interpreted queries or a non-EF data path.
3. **OpenAPI: no.** `Microsoft.OpenApi.OData` 3.2.1 is binary-incompatible with `Microsoft.OData.Edm` 9: it throws `MissingMethodException` (`ExtensionMethods.GetReturn(IEdmOperation)`) on a model with no operations at all, in every publish mode, and ILC lists eight methods that "will always throw" (see "OpenAPI on Edm 9" below). The endpoint is dropped from the spike, `LittleMonkeyGene.OData` does not reference the library, and the OpenAPI test and smoke scenario, first kept as skipped placeholders, are removed (SonarCloud flags skipped tests; this document is the record). A home-grown EDM-to-OpenAPI conversion is a non-goal; revisit when a release built against Edm 9 exists. The library also pulls `Microsoft.OpenApi` 3.5.1, which restore flags as `NU1903` (high severity, GHSA-v5pm-xwqc-g5wc); 3.5.4 exists. Moot while the endpoint is dropped, but a pin is needed when it comes back.

## Trimmed and Native AOT publish of the sample

### How the sample is published

- **Compiled model.** `samples/LittleMonkeyGene.Samples.Shop/CompiledModels/` is generated with `dotnet ef dbcontext optimize --nativeaot` (tool `dotnet-ef` 11.0.0 from `.config/dotnet-tools.json`) and committed. A trimmed or Native AOT build (`PublishTrimmed` or `PublishAot` true) defines `COMPILED_MODEL`, and the sample then calls `options.UseModel(ShopContextModel.Instance)`. The generated assembly attribute that would make EF pick the compiled model in every build is excluded from compilation, so JIT builds and the tests keep building the model from `OnModelCreating` and a stale compiled model cannot hide a model change from them. Run the command again after any model change; only the random `modelId` differs when nothing changed.
- **Seeding.** A published binary never builds the EF model and never calls `EnsureCreated` (which throws under Native AOT). `dotnet run --project samples/LittleMonkeyGene.Samples.Shop -- --seed <path>` (JIT) creates and seeds a SQLite file and exits; the published binary is then started on it with `ConnectionStrings__Shop="Data Source=<path>"` and `--urls`. A published binary refuses `--seed`. The seed (`ShopSeed`) is the same data the in-process tests use, plus 248 bulk products so that tenant 1 has 250 products and three pages.
- **CI jobs** `publish-trimmed` and `publish-aot` (`needs: build`, `ubuntu-latest`, `contents: read`): restore tools, seed, publish with `-r linux-x64 --self-contained -p:PublishTrimmed=true` or `-p:PublishAot=true`, check the log with `build/check-publish-warnings.sh`, start the binary in the background, wait for `/odata/$metadata` (60 attempts), run `dotnet test --project tests/LittleMonkeyGene.OData.Tests --filter-class "*PublishedSmokeTests"` with `ODATA_SMOKE_URL` (and `ODATA_SMOKE_AOT=1`), then always print the binary's console output and stop it. The AOT job installs `clang` and `zlib1g-dev` only if the runner image lacks them.
- **Smoke scenarios** (`tests/LittleMonkeyGene.OData.Tests/Smoke`): one abstract class with the spec's list, run in process (`InProcessSmokeTests`, on the same seed) and against the published binary (`PublishedSmokeTests`, skipped unless `ODATA_SMOKE_URL` is set). Skips use xUnit v3's `SkipUnless`; under `ODATA_SMOKE_AOT=1` the data scenarios are skipped and one scenario asserts that `GET /odata/Products` answers `500`. The sample gained an `ArchivedCategoryFilter` and a tenant 2 product in the hidden "Archive" category so that a reference navigation can answer `204` against the published binary.

### The warning gate

`TreatWarningsAsErrors` stays on for the publish (ILLink and ILC honour it), and `TrimmerSingleWarn=false` reports every call site. The third-party codes below are `WarningsNotAsErrors` in the sample's project, one line per code with the assemblies that raise it. Because that list is per code and the codes are generic (IL2026 is raised by EF and would be by us), `build/check-publish-warnings.sh` fails closed: a warning is accepted only when it has no location in this repository (`src/`, `samples/`) and the member it is about lies in a listed third-party namespace (EF Core and its shared helpers, SQLite, ODataLib, `Microsoft.Extensions.DependencyModel`); any other warning fails the job, whatever its code, including one about the sample's top-level `Program`. It reports, without failing, warnings in EF's generated compiled model.

Our code needed three changes to publish without warnings:

- `HasKey(s => new { s.ProductId, s.Warehouse })` compiles to `Expression.New` with members (IL2026); the sample uses `HasKey(nameof(...), nameof(...))`.
- EF marks every `DbContext` constructor `RequiresUnreferencedCode` and `RequiresDynamicCode`, a blanket statement that EF is not trim-safe. Passing the mark on (annotating `ShopContext`'s constructor) puts it on every generated registration that names the context (`AddShopContextApi`, `AddShopContextOData`) and on `Program`. The sample's constructor therefore carries `UnconditionalSuppressMessage` for IL2026 and IL3050 with that justification; EF's own warnings stay visible. Any real host has the same choice to make.
- The two generator projects (netstandard2.0) treat `PublishTrimmed` and `PublishAot` as local properties set to false: `-p:PublishTrimmed=true` on the command line reaches them as a global property, and the SDK refuses it with `NETSDK1124` ("Trimming assemblies requires .NET Core 3.0 or higher").

### Final warning baselines

Distinct warnings from the publish logs, attributed by the owning method's namespace (EF's shared helpers in `System.Reflection.*`, `System.SharedTypeExtensions` and `Microsoft.Extensions.DependencyInjection.EntityFrameworkServiceCollectionExtensions` count as EF). Verbatim lists: `docs/spike-1-sample-warnings-trimmed.txt` and `docs/spike-1-sample-warnings-aot.txt`.

Trimmed publish: 455 distinct, none in hand-written code.

| Assembly | Count | Codes |
|---|---|---|
| EF Core (Microsoft.EntityFrameworkCore*) | 450 | IL2026 x66, IL2055 x2, IL2060 x105, IL2062 x8, IL2067 x40, IL2069 x7, IL2070 x4, IL2071 x2, IL2072 x127, IL2073 x1, IL2074 x2, IL2075 x21, IL2076 x10, IL2077 x1, IL2081 x3, IL2087 x10, IL2090 x6, IL2091 x13, IL2092 x6, IL2093 x4, IL2111 x12 |
| Microsoft.OData.Core / Edm | 5 | IL2026 x1, IL2070 x3, IL2072 x1 |

Native AOT publish: 610 distinct, none in hand-written code (the EF-generated compiled model in the sample has one IL3050, accepted; see the last row); no ILC "will always throw" lines (they all came from Microsoft.OpenApi.OData, which is gone).

| Assembly | Count | Codes |
|---|---|---|
| EF Core (Microsoft.EntityFrameworkCore*, incl. SQLite's `SpatialiteLoader`) | 602 | IL2026 x66, IL2046 x3, IL2055 x2, IL2060 x93, IL2062 x4, IL2067 x18, IL2069 x2, IL2070 x4, IL2071 x2, IL2072 x67, IL2074 x2, IL2075 x19, IL2076 x9, IL2081 x3, IL2087 x5, IL2090 x4, IL2091 x6, IL2092 x2, IL2093 x1, IL2111 x12, IL3002 x1, IL3050 x272, IL3051 x5 |
| Microsoft.OData.Core / Edm | 6 | IL2026 x1, IL2070 x3, IL2072 x1, IL3050 x1 |
| Microsoft.Extensions.DependencyModel | 1 | IL3002 x1 |
| EF's generated compiled model (in the sample) | 1 | IL3050 x1 (`ProductEntityType.Create`: `Enum.GetValues(Type)` for the `ProductStatus` property) |

The sample's `WarningsNotAsErrors` is the union: IL2026, IL2046, IL2055, IL2060, IL2062, IL2067, IL2069, IL2070, IL2071, IL2072, IL2073, IL2074, IL2075, IL2076, IL2077, IL2081, IL2087, IL2090, IL2091, IL2092, IL2093, IL2111, IL3002, IL3050, IL3051. OData's only warnings are in the Edm validator and `UriParserHelper.TryRemoveQuotes` (a `JsonSerializer.Deserialize<string>` call); the message writer and reader paths are warning-free.

Compared with the probe: the trimmed total is the same (455), now with EF's count including its shared helpers; OpenAPI's warnings and the probe's own `DbContext` warnings are gone.

## Where the design bent

Decisions taken during the build, in the order they came up.

- **OpenAPI dropped.** See question 3. `Microsoft.OpenApi.OData` is not referenced, its version entry left `Directory.Packages.props` with the probes, and the probe project is deleted.
- **No async message interfaces in ODataLib 9.** There is no `IODataResponseMessageAsync` / `IODataRequestMessageAsync`; `IODataResponseMessage` / `IODataRequestMessage` themselves have `GetStreamAsync`. The adapter's messages implement those, and their synchronous `GetStream()` throws `NotSupportedException`, so any synchronous path fails loudly. ODataLib needs no service provider (it falls back to its defaults), so none is supplied.
- **EF needs the compiled model in every published build, and published binaries do not create the schema.** Trimmed EF only worked with a compiled model in the probe, and `EnsureCreated` throws under Native AOT. Hence `COMPILED_MODEL` for every trimmed or AOT publish and the JIT `--seed` step.
- **Filter limits.** ODataLib 9's `FilterLimit` is internal, so the depth limit (`MaxFilterDepth`, 32) is enforced by pre-parsing the `$filter` with a bounded recursion depth (measured factor), and the node limit (`MaxFilterNodeCount`, 200) by the translator counting the nodes it visits; both answer `400`. A third limit, `MaxFilterNavigationCount` (16), counts single-valued navigations and `any`/`all` quantifiers, because each is a join and a chain under the node limit can still exceed a provider's join limit (SQLite allows 64 tables); it answers `400` too. `MaxUrlLength` (4096), `PageSize` (100) and `MaxBodySize` (1 MiB, enforced on `Content-Length`, through the server's own limit where it can be lowered, and while the body is read; `413`) complete `ODataOptions`.
- **Owned references are left out of the EDM**, with one startup warning each (as owned collections already were), instead of becoming complex types as the spec proposed. No task built typed access for owned members and the sample has none; adding an owned descriptor family would have rippled through the translator, the reader, the insert path and the generator. One descriptor type and its generator emission later.
- **Navigations without an ApiModel registration are left out of the EDM** with one warning; otherwise the guard would refuse them at request time (`500`). The generated Core registration normally covers all of them.
- **`EdmModelFactory.Build` takes the schema namespace**; `AddOData<TContext>` passes the context's namespace. `ODataProperty<T>` and `ODataNavigation<TParent>` constrain `T : class`.
- **Typed caller values: `ODataCallerValues<TContext>`.** (Superseded: see the vault note One Descriptor Table Design; `CallerValues<TContext>` and the Core generator replace these.) The host's callback gets `ODataCallerValues<TContext>`; its generic method is `With<TValue>(value)`, and the OData generator emits typed `Add(value)` extension methods for each caller context value type of that context (`values.Add(new Tenant(1))`), mirroring `ApiCaller<TContext>.With` and the generated `For`. The instance generic method is not called `Add` because an instance method always wins over an extension and would shadow the typed overloads, and the receiver is generic per context because typed `Add`s for two contexts on a non-generic receiver are ambiguous (CS0121). The adapter takes the request's user before the callback runs, so a callback cannot change whom the operation runs as.
- **Entities that cannot be created.** For an entity without a usable parameterless constructor the generator passes no factory, and a `POST` to its set answers `400` naming the set ("cannot be created over OData") instead of `500`.
- **The OData package carries the Core generator.** Its dependency on `LittleMonkeyGene.Core` does not exclude analyzers, so a project that references only `LittleMonkeyGene.OData` still gets `AddXApi`; the package check and the consumer project assert this.
- **Entity sets are listed by name** in the service document and the EDM, not in `DbSet` declaration order.
- **The schema is built when the host starts**, as the spec says (an earlier build of the adapter built it on the first request and cached a failure; that no longer bends the design): `AddOData<TContext>` registers a hosted service that builds it, so a descriptor table that does not match `IModel` (a key property without a descriptor, a descriptor of the wrong type) makes host start fail with the message instead of failing requests. The build still needs a context resolved in a fresh scope with no caller context applied (see the scope requirement on `AddOData`); requests use the built schema.
- **EF complex properties are left out of the EDM**, one startup warning each (`Complex property ...` / `Complex collection ...`), like owned types.

## Rules for the In-Process API Design

These come out of running operations in the request's scope (the internal current-scope runner) and belong in the In-Process API Design:

- **Caller context classes must be idempotent.** They run once per operation, and one HTTP request can be several operations: `$count=true` runs the count and the page, a navigation read checks the parent first, a `POST` is the insert and its re-read. A caller context that adds to state instead of setting it breaks. The sample's `TenantContext` only sets the tenant.
- **The request's change tracker belongs to the host.** Without an `IDbContextFactory`, the operations of one request share the request's `DbContext`, and the runner leaves its change tracker alone (an earlier build cleared it before each operation, which silently dropped the host's unsaved work). Reads never track, so they neither leave entities behind nor fix navigations up to entities the context already tracks that this operation's filters hide. An insert refuses a context with pending changes (`InvalidOperationException`), because its `SaveChanges` would write them without their hooks, and a failed insert detaches only what it added and restores the entities tracked before it. With a factory, each operation gets and disposes its own context. A singleton `IDbContextFactory` cannot see a scoped tenant, so the sample registers its context with `AddDbContext`.
- **One caller per request scope.** The first operation in a request scope fixes its caller (runner, user and values); a later operation for another caller throws `InvalidOperationException`, because caller context classes set scoped state and an optional class the later caller does not apply would leave the earlier caller's state (a tenant) in place. The adapter creates one caller per request.
- **An item is inserted as its own registered type.** `InsertAsync<Base>(derived)` throws `ArgumentException` when the runtime type (or a type between it and `Base`) has its own registration, since only `Base`'s hooks would run; dispatching on the runtime type would need runtime generic instantiation.
- **No request-scoped caller reaches host code.** Host code configures values in the callback; the operations run on a caller only the adapter holds, and the translator builds every lambda, so the captured-query question stays closed for adapters.

## Behaviour worth knowing

- **Every `DbUpdateException` on insert maps to `409 Conflict`** (except `DbUpdateConcurrencyException`): a duplicate key, another unique constraint, a foreign key or any other constraint the database enforces. The body is a generic message; the database's detail names the schema and stays in the log. Consequences: an omitted required reference property surfaces as a misleading `409`.
- **A failed read-back after an insert is still `201`.** The insert has committed, so an exception while re-reading the new entity is logged as a warning and answered `201` with `Location` and `OData-EntityId` and no body, as for an entity the caller cannot see. Answering `500` would invite a retry, which for a generated key inserts a duplicate row (only a client-supplied key would get `409`).
- **`DateTime` properties are left out of the EDM**, with the startup warning for a type that has no EDM type. OData has no `Edm.DateTime`; mapping `DateTime` to `Edm.DateTimeOffset` needs a conversion in the writer, the reader and the `$filter` literals, which is later work (see "Deferred"). Use `DateTimeOffset` for properties served over OData.
- **`$filter` limitations.** A literal must have the property's type: promoted literals such as `Stock lt 2.5` on an `int`, or a `Date` against a `DateTimeOffset`, are refused with `400` rather than converted. A bare `bool?` property used as the whole condition (`$filter=Flag`) is refused. Unsupported constructs (arithmetic, unsupported functions, `$expand`, `$orderby` on an expression) answer `400` naming the construct. URL literals always reach EF as parameters.
- **A wrong method is `405`.** `POST` to anything but an entity set (the service document, `$metadata`, an entity by key, a navigation, `$count`) answers `405 Method Not Allowed` with `Allow: GET`; other methods (`PUT`, `PATCH`, `DELETE`) are refused by routing with `405`, as only `GET` and `POST` are mapped.
- **System query option names are case-insensitive**, as ODataLib 9 matches them: `$FILTER=...` filters, and a next link carries it on under its canonical name (`$filter`).
- **`PageSize` is capped at `ODataOptions.MaxPageSize` (10,000)** when `MapOData` validates the options, so `Take(size + 1)` cannot overflow.
- **Missing required caller values fail closed:** a request without `X-Tenant` answers `500` without data, because the tenant context is required.
- **Status codes on navigation:** missing or hidden parent `404`, null or hidden reference target `204`, empty collection `200` with `[]`. Because a filter can hide any target, every reference navigation is `ZeroOrOne` (nullable) in `$metadata`, even over a required foreign key.
- **`float` compares as `double`.** OData promotes `Edm.Single` to `Edm.Double`, so `Rating gt 0.1` with a stored `0.1f` matches and `Rating eq 0.1` does not; the literal is read from its text, because ODataLib has already narrowed it to `float`.
- **Bad values are quoted in part:** an error message repeats at most the first 40 characters of an offending value.
- **EDM name clashes fail at startup:** an entity or enum type named `Container` (the entity container's name) or a generic CLR type (``Box`1``) stops host start with a message instead of failing `$metadata`.
- **Next links** are absolute and built from the request's `Host` header; a deployment behind a proxy must forward the host.
- **Generated keys are refused on insert** (`400` naming the key); a key with a database default or a client-generated `Guid` therefore cannot be set over OData. (Superseded: see the vault note Update and Delete Design; following OData 4.01 §11.4.2, a value a `POST` body gives a generated key is now ignored, not refused, and a non-key property with a database default takes the body's value.)
- **`$metadata` carries `Core.DefaultNamespace` through a text insert.** The operations design annotates the schema with `Org.OData.Core.V1.DefaultNamespace` so a client may call `Name(…)` without the namespace. EdmLib 9 has no annotation target for a schema, so `ODataDocuments` parses the CSDL the writer produced and adds the annotation as the first child of the `Schema` element (an `XElement` insert, done once per document). The `$metadata` tests and the smoke run (trimmed and Native AOT) pin it.

## Deferred

From the spec's non-goals: `PATCH`, `PUT`, `DELETE`; `$expand`; `$batch`, `$compute`, `$search`, `$apply`, ETags, functions and actions, deep insert, delta, key-as-segment URLs, property and `$value` segments; a home-grown EDM-to-OpenAPI converter; making EF run per-request queries under Native AOT; GraphQL; `IConfigureApi` exposure rules; retiring `ApiPipeline.ReadAsync`. CSDL JSON was not added (`$metadata` is XML and ignores `Accept` / `$format`).

`ApiPipeline` was removed on 2026-12-04; the typed route is the only one.

Found during the build:

- **OpenAPI** when a `Microsoft.OpenApi.OData` release supports Edm 9 (pin `Microsoft.OpenApi` past 3.5.1, NU1903).
- **Owned references and EF complex properties as complex types** (see "Where the design bent").
- **Native AOT data path:** EF Core cannot run the adapter's runtime-composed queries; precompiled queries (`--precompile-queries`) cover only queries known at build time and were not tried.
- **`DateTime` as `Edm.DateTimeOffset`:** map it across the EDM, the writer, the reader and the `$filter` literals (today such properties are left out with a warning).
- **Paging edge cases:** `$skip` plus page size near `int.MaxValue` overflows to `500`; `$top=0` still queries; unpaged `$orderby` ties are unordered.
- **Insert edge cases:** an omitted required reference gives `409`; an oversized body answers `413` (`MaxBodySize`, and the server's own limit, which used to surface as `500`); the sample refuses an `X-Tenant` that is not a positive number (`400`), so tenant `0`, which `TenantStamp` and `TenantCheck` read as "not given", cannot be named; no tests yet for a duplicated JSON property or a computed column.
- **Reads:** navigation reads run caller contexts twice (document for host authors); a flags enum value with undefined bits already stored in the database may abort a response mid-write (on input such a value is refused with `400`, as are enum names that are not a single defined member, white space and comma lists for a non-flags enum); the "not exposed" message on a navigation read can mislead.
- **Startup:** calling `AddOData` twice silently keeps the first registration; no test for a callback that throws something other than `InvalidOperationException`.
- **Descriptors:** `ExposedProperties` / `ExposedNavigations` are recomputed per call (cache them if used per request); the Core version pin relies on NuGet's internal `_ProjectReferencesWithVersions`; caller-context discovery runs without the OData package; the emitted "not creatable" comment embeds the reason verbatim.
- **Tests:** no guarded test for `any()` with all children hidden; the in-memory `ShouldTranslateOrRefuse` tests are weak; factory-context disposal in request mode is untested; the package consumer's body check is loose.
- **Compiled model upkeep:** the compiled model must be regenerated after every model change; nothing checks that it is current (only the random `modelId` changes when it is). EF's generated code carries one IL3050 under Native AOT.

## Probe results

Probe project: `samples/Probes/ODataProbes` (throwaway, not in `LittleMonkeyGene.slnx`; removed once its results were recorded here). The verbatim probe warning lists are `docs/spike-1-warnings-trimmed.txt` and `docs/spike-1-warnings-aot.txt`. Machine: macOS arm64, .NET SDK 11.0.100, `-r osx-arm64`. Packages: Microsoft.OData.Core 9.0.0, Microsoft.OData.Edm 9.0.0, Microsoft.OpenApi.OData 3.2.1 (pulls Microsoft.OpenApi 3.5.1), Microsoft.EntityFrameworkCore(.Sqlite/.Design) 11.0.0. All requested versions exist on nuget.org; no substitutions.

### OpenAPI endpoint: dropped

`Microsoft.OpenApi.OData` 3.2.1 does not work against `Microsoft.OData.Edm` 9.0.0. The OpenAPI endpoint is dropped from this spike (see "OpenAPI on Edm 9"). Revisit when a Microsoft.OpenApi.OData release is built against Edm 9.

### OpenAPI on Edm 9

Probe: hand-built `EdmModel` (enum `Color`, entity `Customer` with int key, string, enum and a navigation to `OrderLine`, entity `OrderLine` with composite key `OrderId`+`LineNo`, two entity sets), `model.ConvertToOpenApi(new OpenApiConvertSettings())`, then serialize with `OpenApiDocument.SerializeAsV3(new OpenApiJsonWriter(sw))`.

Result: fails, with a model that has no operations at all.

```
System.MissingMethodException: Method not found: 'Microsoft.OData.Edm.IEdmOperationReturn Microsoft.OData.Edm.ExtensionMethods.GetReturn(Microsoft.OData.Edm.IEdmOperation)'.
   at Microsoft.OpenApi.OData.Edm.ODataPathProvider.RetrieveBoundOperationPaths(OpenApiConvertSettings convertSettings)
   at Microsoft.OpenApi.OData.Edm.ODataPathProvider.GetPaths(IEdmModel model, OpenApiConvertSettings settings)
   at Microsoft.OpenApi.OData.Edm.ODataContext.LoadAllODataPaths()+MoveNext()
   ...
   at Microsoft.OpenApi.OData.EdmModelOpenApiExtensions.ConvertToOpenApi(IEdmModel model, OpenApiConvertSettings settings)
```

Cause: the library binds to Edm 8 API shapes that Edm 9 removed. Native AOT's ILC (which loads all references eagerly) lists every affected method:

- 6 methods "will always throw because: Missing method `Microsoft.OData.Edm.IEdmOperationReturn Microsoft.OData.Edm.ExtensionMethods.GetReturn(IEdmOperation)`": `ODataPathProvider.RetrieveBoundOperationPaths`, `EdmSpatialTypeVisitor.VisitOperation`, `OpenApiResponseGenerator.CreateOperationResponse`, `OpenApiResponseGenerator.CreateResponses`, `EdmOperationOperationHandler.AppendSystemQueryOptions`, `EdmOperationOperationHandler.SetExtensions`.
- `RecordExpressionExtensions.GetDateTime` will always throw: "Failed to load type `Microsoft.OData.Edm.Date` from assembly `Microsoft.OData.Edm`".
- `IEdmExpressionExtensions.Convert` will always throw: "Failed to load type `Microsoft.OData.Edm.TimeOfDay`".

Build-time notes: restore warns `NU1903` (known high severity vulnerability, GHSA-v5pm-xwqc-g5wc) for `Microsoft.OpenApi` 3.5.1 pulled by Microsoft.OpenApi.OData 3.2.1; 3.5.4 exists in the local cache. In Microsoft.OpenApi 3.x `OpenApiDocument.SerializeAsJson` no longer exists; use `SerializeAsV3(IOpenApiWriter)`.

The failure is independent of the publish mode: identical `MissingMethodException` in `dotnet run`, trimmed binary and Native AOT binary.

### OData messages without a service provider

Probe: `WebApplication.CreateSlimBuilder`, `MapGet` handlers that write a two-row feed (`Customers`, properties `Id`, `Name`) with `ODataMessageWriter` + `CreateODataResourceSetWriterAsync` over a hand-written `IODataResponseMessage` backed by `HttpResponse` (sync `GetStream()` logs a marker and returns the body; `GetStreamAsync(CancellationToken)` returns the body).

API shape in ODataLib 9.0.0 (differs from 7/8 samples): there is no `IODataResponseMessageAsync` and no `IContainerProvider`. `IODataResponseMessage` itself has `GetStreamAsync(CancellationToken)`. The message supplies a service provider by also implementing `Microsoft.OData.IServiceCollectionProvider { IServiceProvider ServiceProvider { get; } }`.

Results (`curl`, both identical, HTTP 200, `OData-Version: 4.0`):

```
{"@odata.context":"http://localhost/odata/$metadata#Customers","value":[{"Id":1,"Name":"c1"},{"Id":2,"Name":"c2"}]}
```

- Message with no service provider (does not implement `IServiceCollectionProvider`): works. ODataLib falls back to its own default container.
- Message implementing `IServiceCollectionProvider` with `new ServiceCollection().AddDefaultODataServices().BuildServiceProvider()`: works, same output.
- No synchronous write attempted: the `SYNC GetStream called` marker never printed and no `InvalidOperationException: Synchronous operations are disallowed` occurred, using `await using` on the writer and the `*Async` writer methods only.
- Same behaviour in the trimmed binary and the Native AOT binary (both endpoints return the output above).

Conclusion: a service provider is not required; supplying a shared one is optional (avoids building the default container per message, a performance choice, not a correctness one).

### Trimmed publish

Command: `dotnet publish samples/Probes/ODataProbes -c Release -r osx-arm64 --self-contained -p:PublishTrimmed=true -p:TrimmerSingleWarn=false -p:TreatWarningsAsErrors=false` (osx-arm64 instead of linux-x64). Exit 0, output 36 MB.

Warnings: 455 distinct trim warnings (final publish, compiled model present; an earlier publish without the compiled model gave 459 with the same shape), plus `NU1903` x2. Full deduplicated list, one line per `file(line): message` or `ILLink: message` as the log gives it: `docs/spike-1-warnings-trimmed.txt`. Grouped by the assembly owning the warned method (attribution is by method namespace, so approximate):

| Assembly | Count | Codes |
|---|---|---|
| Microsoft.EntityFrameworkCore | 431 | IL2026 x66, IL2055 x2, IL2060 x105, IL2062 x8, IL2067 x33, IL2069 x7, IL2070 x1, IL2071 x2, IL2072 x123, IL2073 x1, IL2074 x2, IL2075 x18, IL2076 x10, IL2077 x1, IL2081 x3, IL2087 x10, IL2090 x5, IL2091 x12, IL2092 x6, IL2093 x4, IL2111 x12 |
| Microsoft.OData (Core and Edm) | 5 | IL2026 x1 (`UriParserHelper.TryRemoveQuotes`, `JsonSerializer.Deserialize<string>`), IL2070 x3, IL2072 x1 (`Edm.Validation.InterfaceValidator`, `Edm.PlatformHelper`) |
| Microsoft.OpenApi.OData | 2 | IL2026 x2 (`JsonArray.Add` in the two `SetExtensions` methods) |
| ProbeContext (probe code) | 1 | IL2026 (`DbContext()` ctor) |
| EF Core shared internals (`System.SharedTypeExtensions`, `System.Reflection.*Extensions`) | 16 | IL2067 x7, IL2070 x3, IL2072 x3, IL2075 x3 |

Total 431+5+2+1+16 = 455. The compiled model does not remove EF's warnings in a trimmed (non-AOT) build.

Runtime behaviour of the published trimmed binary:

- OData messages (`/noprovider`, `/provider`): work, output identical to JIT.
- OpenAPI: same `MissingMethodException` as JIT (library incompatibility, not trimming).
- EF query (`Where` with captured value, `OrderBy`, `Take`, plus raw-SQL schema and `SaveChanges`): works in the final probe (`QUERY OK: b,c`). In the first probe version the trimmed binary threw `System.MissingMethodException: Constructor on type 'Microsoft.EntityFrameworkCore.ChangeTracking.EntryCurrentValueComparer`1[[System.Int32,...]]' not found.` That version used `Database.EnsureDeleted()/EnsureCreated()` and no compiled model. After the compiled model was added (and EnsureCreated replaced with raw SQL) the same publish settings succeed. So trimmed EF runs only partially by luck of which code paths the app touches; the compiled model is what makes it work, and the warnings stay.

### Native AOT publish

Steps: `dotnet ef dbcontext optimize --project samples/Probes/ODataProbes --nativeaot` generated `CompiledModels/` (ProbeContextModel, ProbeContextModelBuilder, ItemEntityType, ItemUnsafeAccessors, assembly attributes); "NativeAOT support is experimental and can change in the future." Publish: `dotnet publish ... -r osx-arm64 --self-contained -p:PublishAot=true -p:TrimmerSingleWarn=false -p:TreatWarningsAsErrors=false`. The toolchain is present and publish succeeds (exit 0, 33 MB binary, "Generating native code").

Warnings: 610 distinct (`IL2xxx` trim + `IL3050`/`IL3051` AOT) from the final publish; the full list is `docs/spike-1-warnings-aot.txt` (the 8 `will always throw` ILC lines are appended at the end and are not counted in the 610). An earlier AOT publish before the probe was edited gave 621; the table below is recounted from the final log. Grouped by owning assembly (by method namespace, approximate):

| Assembly | Count | Codes |
|---|---|---|
| Microsoft.EntityFrameworkCore | 589 | IL2026 x66, IL2046 x3, IL2055 x2, IL2060 x93, IL2062 x4, IL2067 x16, IL2069 x1, IL2070 x1, IL2071 x2, IL2072 x66, IL2074 x2, IL2075 x17, IL2076 x9, IL2081 x3, IL2087 x5, IL2090 x3, IL2091 x5, IL2092 x2, IL2093 x1, IL2111 x12, IL3050 x271, IL3051 x5 |
| Microsoft.OData (Core and Edm) | 6 | IL2026 x1, IL2070 x3, IL2072 x1, IL3050 x1 (`UriParserHelper.TryRemoveQuotes`, `JsonSerializer.Deserialize<string>`) |
| Microsoft.OpenApi.OData | 4 | IL2026 x2, IL3050 x2 (`JsonArray.Add<string>` in the two `SetExtensions` methods) |
| ProbeContext (probe code) | 2 | IL2026 x1, IL3050 x1 (`DbContext()` ctor) |
| EF Core shared internals / BCL-attributed | 9 | IL2067 x2, IL2070 x3, IL2072 x1, IL2075 x2, IL3050 x1 |

Total 589+6+4+2+9 = 610.

Additionally ILC reports 8 `will always throw` methods, all in Microsoft.OpenApi.OData (the Edm 9 incompatibility listed under "OpenAPI on Edm 9"). No warning of any kind is attributed to the Microsoft.OData message-writing path beyond the single `TryRemoveQuotes` (URI parser) one; the `ODataMessageWriter` JSON writing path is warning-free.

Runtime behaviour of the AOT binary:

- OData messages: both endpoints work, output identical to JIT. This is the AOT-safe part of OData, but only a flat two-property feed was probed (no enums, navigations, `$select`/`$filter` or URI parsing; the URI parser carries the one OData AOT warning).
- OpenAPI: `MissingMethodException: Method not found: 'IEdmOperationReturn ExtensionMethods.GetReturn(IEdmOperation)'` (thrown through `Internal.Runtime.TypeLoaderExceptionHelper`).
- EF with the compiled model: raw SQL schema creation and `SaveChanges` insert work. The runtime-composed query fails exactly as expected:
  `QUERY FAILED at step [runtime-composed query (Where captured value, OrderBy, Take)]: System.InvalidOperationException: Query wasn't precompiled and dynamic code isn't supported with NativeAOT.`
- `Database.EnsureDeleted()/EnsureCreated()` throw `InvalidOperationException: Design-time DbContext operations are not supported when publishing with NativeAOT.` (first AOT run; the probe was then changed to raw SQL).

### Consequences for the adapter

- Drop the OpenAPI endpoint for now (library incompatible with Edm 9, regardless of publish mode).
- `ODataMessageWriter` works without a service provider and without synchronous IO; use async writer APIs only.
- Under Native AOT, EF queries must be precompiled; `dotnet ef dbcontext optimize --nativeaot --precompile-queries` is the likely route but is unverified (not run in this spike). Only one runtime-composed query (`Where` with captured value, `OrderBy`, `Take`) was probed and it failed; other shapes were not tried, so whether the generic OData adapter pipeline can run under AOT is not established beyond that.
- Trimmed (non-AOT) publish works for the probed paths only with a compiled model; EF warnings (~430) remain and cannot be silenced by the adapter.
