# OData Adapter (Spike 1) Implementation Plan

> **As built (see `docs/spike-1-findings.md`):** `ODataCallerValues` became `ODataCallerValues<TContext>`, with the generic `With<TValue>(value)` and generated typed `Add(value)` overloads per caller context value type; the OpenAPI document and `Microsoft.OpenApi.OData` were dropped.

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Expose every entity set of a marked `DbContext` as OData (reads with `$filter`, `$orderby`, `$top`, `$skip`, `$count`, `$select`, key lookup, one navigation; `POST`), with `$metadata`, the service document and an OpenAPI document, all running through the typed in-process API, and find out what trimming and Native AOT do to it.

**Architecture:** A new package `LittleMonkeyGene.OData` parses URLs with `ODataUriParser` against an EDM model built from EF Core's `IModel`, translates the semantic tree onto `ApiQuery<T>` (so the guard rewriter, filters and authorization apply), and writes responses with the async `ODataMessageWriter`. A source generator in that package emits, per marked context, a table of closed generic descriptors (`ODataEntitySet<T>`, `ODataProperty<T, TValue>`, navigations) built from compiler-written lambdas; every generic instantiation the runtime needs is therefore closed in user code, and no reflection runs on the request path. Operations run in the request's DI scope through an internal current-scope variant of the Core operation runner.

**Tech Stack:** .NET 11 / C# 15, ASP.NET Core 11 endpoint routing, EF Core 11 (SQLite in tests), `Microsoft.OData.Core` / `Microsoft.OData.Edm` 9.0.0, `Microsoft.OpenApi.OData` 3.2.1, Roslyn incremental generator (netstandard2.0), xUnit v3 with AwesomeAssertions, `Microsoft.AspNetCore.Mvc.Testing` for HTTP tests.

**Spec:** `/Users/jws/Library/Mobile Documents/iCloud~md~obsidian/Documents/little-monkey-gene-vault/OData Adapter Design.md` (approved 2026-12-04). Read it first; this plan argues from it. Background: `In-Process API Design.md` and `Hook Pipeline Design.md` in the same folder, `docs/spike-3-findings.md`, `docs/in-process-api-findings.md`.

## Global Constraints

- Work on branch `feature/odata-adapter`, not on `main`.
- Package versions (add to `Directory.Packages.props`): `Microsoft.OData.Core` 9.0.0, `Microsoft.OData.Edm` 9.0.0, `Microsoft.OpenApi.OData` 3.2.1, `Microsoft.AspNetCore.Mvc.Testing` 11.0.0, `Microsoft.EntityFrameworkCore.Design` 11.0.0. Tool `dotnet-ef` 11.0.0 in `.config/dotnet-tools.json` with `rollForward: false`.
- All public types are in namespace `LittleMonkeyGene`, whatever folder they sit in (existing convention). Generated code uses `global::`-qualified names, as `Emitter.cs` does.
- No `MakeGenericMethod`, `MakeGenericType`, `Activator`, `Type.GetProperty`/`GetField`/`GetMethod`, `Expression.Compile`, or untyped `Expression.Lambda(body, params)` in `LittleMonkeyGene.OData` or `LittleMonkeyGene.Core`. Closed `MethodInfo`s come from C# expression templates inside generic classes (the `KeyOrdering` pattern); lambdas are built with `Expression.Lambda<TDelegate>` where `TDelegate` is closed.
- URL literals reach EF as parameters: a literal is the body of a compiler-written `Expression<Func<TValue>> e = () => value`, never `Expression.Constant(value)`.
- `LittleMonkeyGene.Core` and `LittleMonkeyGene.OData` set `IsAotCompatible=true` and build with 0 warnings under `TreatWarningsAsErrors`.
- Every public member in `src` has a real XML summary (CS1591 fails the build). StyleCop as configured in `.editorconfig`.
- Tests use xUnit v3 and AwesomeAssertions (`.Should()`), never xUnit's `Assert`.
- Status mapping (spec table): `Forbidden` → 403, or `ChallengeAsync` when the user is not authenticated; `NotFound` → 404; `Invalid` → 400; `Conflict` and any `DbUpdateException` other than `DbUpdateConcurrencyException` → 409; unsupported construct, parse error, `$top`/`$skip` overflow → 400 naming the construct; `ODataUnrecognizedPathException` → 404; non-OData-JSON body → 415; missing required caller context value, guard `NotSupportedException`, EF translation `InvalidOperationException` → 500, logged. Error bodies are OData error payloads via `WriteErrorAsync`; a 409 never contains database text.
- Defaults: server page size 100; maximum URL length 4096; `ODataUriParserSettings.MaximumExpansionDepth`-style limits: filter depth 32, node count 200 (option names in Task 4).
- Synchronous I/O is never used: only the async OData reader/writer APIs over async message adapters.
- Run one test class with `dotnet test --project <test project> --filter-class "*ClassName"`; run everything with `dotnet test`.

## Out of scope

`PATCH`/`PUT`/`DELETE`, `$expand`, `$batch`, `$compute`, `$search`, `$apply`, ETags, functions and actions, deep insert, delta, key-as-segment, property and `$value` segments, EDM inheritance, GraphQL, `IConfigureApi`, retiring `ApiPipeline.ReadAsync`, a home-grown OpenAPI converter, making EF run per-request queries under Native AOT.

## Review Focus

1. **A `$filter` literal whose type differs from the property** (`Price gt 5` on a `double`, `Id eq 1L`, `Status eq 'Active'` on an enum, `TenantId eq null` on an `int`) must translate or give a named 400, never a 500 or an `InvalidOperationException` from `Expression.MakeBinary`. Tests in Task 5.
2. **String keys with escaped characters** (`Suppliers('A%2FB')`, `Suppliers('O''Brien')`) must reach the right row; the catch-all route must not decode or split them. Test in Task 6.
3. **`$skip` past the end, `$top=0`, and `$top` larger than the page size** must give an empty page, an empty page with count, and a capped page with a next link respectively. Tests in Task 7.
4. **A POST body with extra unknown properties, `null` for a non-nullable property, or a wrong JSON type** must give 400 naming the property, not 500. Test in Task 8.
5. **A request whose tenant header is present but malformed** (`X-Tenant: abc`) must give a 400 from the sample's callback, not 500, and never fall through to "no tenant" with rows of every tenant. Test in Task 6.

---

## File structure

| File | Responsibility |
|---|---|
| `samples/Probes/ODataProbes/*` | Throwaway probes (Task 1); not in the solution; deleted in Task 10 after findings are written |
| `src/LittleMonkeyGene.Core/InProcess/OperationRunner.cs` | Add the current-scope mode |
| `src/LittleMonkeyGene.Core/InProcess/RequestCallers.cs` | Internal factory of request-scoped `ApiCaller<TContext>` for adapters |
| `src/LittleMonkeyGene.OData/LittleMonkeyGene.OData.csproj` | New package; packs `LittleMonkeyGene.OData.Generators.dll` under `analyzers/dotnet/cs` |
| `src/LittleMonkeyGene.OData/Descriptors/*.cs` | Public descriptors the generated table instantiates: `ODataEntitySet<T>`, `ODataProperty<T, TValue>`, `ODataReference<TParent, TChild>`, `ODataCollection<TParent, TChild>` and their non-generic bases |
| `src/LittleMonkeyGene.OData/Edm/EdmModelFactory.cs` | Builds the `IEdmModel` from `IModel` and the descriptors; warnings for left-out entities and properties |
| `src/LittleMonkeyGene.OData/Query/FilterTranslator.cs`, `Query/Literals.cs`, `Query/QueryMethods.cs` | `$filter` semantic tree → `Expression<Func<T, bool>>`; literal parameters; closed method templates |
| `src/LittleMonkeyGene.OData/Http/*.cs` | Message adapters, request handler, response and error writers, `ODataCallerValues`, options |
| `src/LittleMonkeyGene.OData/ODataServiceCollectionExtensions.cs`, `ODataEndpointRouteBuilderExtensions.cs` | `AddOData<TContext>`, `MapOData<TContext>`, `MapODataOpenApi<TContext>` |
| `src/LittleMonkeyGene.OData.Generators/*` | Generator emitting `Add{Context}OData` and typed `Add` overloads; links shared model-reading files from `LittleMonkeyGene.Generators` |
| `samples/LittleMonkeyGene.Samples.Shop/*` | Sample host: model, hooks, tenant callback, test authentication, compiled model for AOT |
| `tests/LittleMonkeyGene.OData.Tests/*` | Unit tests (EDM, translator, descriptors), HTTP tests over the sample, generator tests, smoke scenarios |
| `build/check-package.sh` | Takes the package kind; checks the OData package too |
| `.github/workflows/ci.yml` | Pack and check the OData package; `publish-trimmed` and `publish-aot` jobs |
| `docs/spike-1-findings.md` | Findings |

---

### Task 1: Probes (throwaway)

Answers the spec's three questions cheaply before the adapter is built. No tests; the output is the first version of `docs/spike-1-findings.md`.

**Files:**
- Create: `samples/Probes/ODataProbes/ODataProbes.csproj`, `samples/Probes/ODataProbes/Program.cs` (not added to `LittleMonkeyGene.slnx`)
- Create: `docs/spike-1-findings.md`
- Modify: `Directory.Packages.props`, `.config/dotnet-tools.json`

**Interfaces:**
- Produces: findings sections "OpenAPI on Edm 9", "OData messages without a service provider", "Trimmed publish", "Native AOT publish". Later tasks read them; Task 10 and Task 11 change shape if a probe fails (see their notes).

- [ ] **Step 1: Branch and packages.** `git switch -c feature/odata-adapter`; add the Global Constraints package versions and the `dotnet-ef` tool.
- [ ] **Step 2: OpenAPI probe.** In `Program.cs`, build an `EdmModel` by hand (two entity types, a navigation, an enum, a composite key), call `Microsoft.OpenApi.OData.EdmModelOpenApiExtensions.ConvertToOpenApi(model, new OpenApiConvertSettings())` and serialize to JSON. Run: `dotnet run --project samples/Probes/ODataProbes -- openapi`. Record: runs or the exact exception (type, missing member).
- [ ] **Step 3: Message probe.** A minimal `WebApplication` with one `MapGet` that writes a two-row feed with `ODataMessageWriter` over a hand-written `IODataResponseMessageAsync` on `HttpResponse`, first with no `IServiceProvider` on the message, then with one built from `new ServiceCollection().AddDefaultODataServices()`. Run it and `curl` the endpoint. Record which works, and whether any synchronous write is attempted (Kestrel throws `InvalidOperationException: Synchronous operations are disallowed`).
- [ ] **Step 4: Trimmed publish probe.** Add to the probe an EF context over SQLite with one runtime-composed query (`Where` with a captured value, `OrderBy`, `Take`). Run: `dotnet publish samples/Probes/ODataProbes -c Release -r linux-x64 --self-contained -p:PublishTrimmed=true -p:TrimmerSingleWarn=false -p:TreatWarningsAsErrors=false`. Record every warning code per assembly, and whether the published binary serves Steps 2–3 and the query.
- [ ] **Step 5: Native AOT probe.** Generate a compiled model: `dotnet ef dbcontext optimize --project samples/Probes/ODataProbes --nativeaot`. Publish with `-p:PublishAot=true` (same flags otherwise; on macOS use `-r osx-arm64`). Record warnings per assembly, and what the runtime-composed query does (expected: EF's "Query wasn't precompiled and dynamic code isn't supported with NativeAOT").
- [ ] **Step 6: Write findings** in `docs/spike-1-findings.md` under the four headings, with the warning lists verbatim. If the OpenAPI probe failed, add "OpenAPI endpoint: dropped" at the top.
- [ ] **Step 7: Commit** `git add -A samples/Probes docs/spike-1-findings.md Directory.Packages.props .config/dotnet-tools.json && git commit -m "spike: OData, OpenAPI and AOT probes"`

---

### Task 2: Current-scope operation runner in Core

**Files:**
- Modify: `src/LittleMonkeyGene.Core/InProcess/OperationRunner.cs`
- Create: `src/LittleMonkeyGene.Core/InProcess/RequestCallers.cs`
- Modify: `src/LittleMonkeyGene.Core/LittleMonkeyGene.Core.csproj` (add `<InternalsVisibleTo Include="LittleMonkeyGene.OData" />` and `<InternalsVisibleTo Include="LittleMonkeyGene.OData.Tests" />`)
- Test: `tests/LittleMonkeyGene.Core.Tests/RequestScopeTests.cs`

**Interfaces:**
- Produces:
  - `internal static class RequestCallers` with `internal static ApiCaller<TContext> Create<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(IServiceProvider requestServices, ApiModel model, ClaimsPrincipal user, IReadOnlyList<(Type Type, object Value)> values) where TContext : DbContext`.
  - `OperationRunner<TContext>` gains a second constructor `internal OperationRunner(IServiceProvider requestServices, ApiModel model)`; in that mode `RunAsync` uses `requestServices` instead of creating a scope, does not dispose it, resolves caller context classes and the `DbContext` from it, and, when the `DbContext` comes from the scope (no `IDbContextFactory<TContext>`), calls `db.ChangeTracker.Clear()` before the operation.

- [ ] **Step 1: Write the failing tests** in `RequestScopeTests` (use the existing `Sales` test model and its tenant caller context):
  - `Caller_context_state_is_visible_in_the_request_scope`: create a scope, resolve its `CurrentTenant`-like service, run `RequestCallers.Create<SalesContext>(scope.ServiceProvider, model, user, [(typeof(Tenant), new Tenant(1))]).Query<Order>().ToListAsync()`; assert only tenant 1 rows, and that the scope's tenant service now holds 1 (`.Should().Be(1)`).
  - `Operations_share_the_request_context_and_start_with_an_empty_tracker`: two operations through one request caller; after the first, `context.ChangeTracker.Entries().Should().BeEmpty()` at the start of the second (observe through a test `ICallerContext` that records `ChangeTracker.Entries().Count()` when applied — it runs before the query).
  - `With_a_factory_each_operation_gets_its_own_context`: register `AddDbContextFactory`, assert two operations see different `DbContext` instances (record `ContextId` from a caller context class).
  - `The_request_scope_is_not_disposed`: after an operation, resolving a service from the scope does not throw `ObjectDisposedException`.
  - `In_process_callers_still_use_a_new_scope`: `IApi<SalesContext>.For(user)` operation does not change the outer scope's tenant service.
- [ ] **Step 2: Run** `dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*RequestScopeTests"`. Expected: FAIL, `RequestCallers` does not exist.
- [ ] **Step 3: Implement** the constructor, the mode switch in `RunAsync` and `RequestCallers.Create`. `ApiCaller` keeps its internal constructor; `RequestCallers` passes the new runner.
- [ ] **Step 4: Run** the class, then `dotnet test`. Expected: all pass, 0 warnings.
- [ ] **Step 5: Commit** `git commit -am "core: current-scope operation runner for protocol adapters"` (add the new files).

---

### Task 3: OData package, descriptors and the EDM model

**Files:**
- Create: `src/LittleMonkeyGene.OData/LittleMonkeyGene.OData.csproj` (`net11.0`, `IsAotCompatible`, `FrameworkReference Microsoft.AspNetCore.App`, packages OData.Core, OData.Edm, OpenApi.OData; `ProjectReference` to Core). The packed nuspec must declare the Core dependency as an exact version, `version="[x.y.z]"` with the same MinVer version; the MSBuild mechanism is the implementer's choice, and `build/check-package.sh` enforces the outcome in Task 10.
- Create: `src/LittleMonkeyGene.OData/Descriptors/ODataEntitySet.cs`, `ODataProperty.cs`, `ODataNavigation.cs`
- Create: `src/LittleMonkeyGene.OData/Edm/EdmModelFactory.cs`, `src/LittleMonkeyGene.OData/Edm/EdmTypes.cs`
- Modify: `LittleMonkeyGene.slnx` (add both new `src` projects and the test project)
- Create: `tests/LittleMonkeyGene.OData.Tests/LittleMonkeyGene.OData.Tests.csproj` (like `LittleMonkeyGene.Core.Tests`, plus SQLite, `Microsoft.AspNetCore.Mvc.Testing`, reference to the sample from Task 6 added then)
- Test: `tests/LittleMonkeyGene.OData.Tests/EdmModelFactoryTests.cs`, `tests/LittleMonkeyGene.OData.Tests/Models/*.cs` (small test contexts with hand-written descriptor tables)

**Interfaces:**
- Produces (public, XML-documented; the generator in Task 9 emits calls to exactly these):
  - `public abstract class ODataEntitySet` — `string Name`, `Type ClrType`.
  - `public sealed class ODataEntitySet<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T> : ODataEntitySet where T : class` — ctor `(string name, Func<T> create, IReadOnlyList<ODataProperty<T>> properties, IReadOnlyList<ODataNavigation<T>> navigations)`.
  - `public abstract class ODataProperty<T>` — `string Name`, `Type ValueType`, `bool CanWrite`. Internal abstract members used by later tasks: `Expression Access(Expression instance)` (template body with the parameter replaced), `Expression Literal(object? value)` (parameterised, converted to `ValueType`; throws `ODataTranslationException` on a bad value), `ApiQuery<TRoot> Order<TRoot>(ApiQuery<TRoot> query, LambdaExpression path, bool descending, bool then) where TRoot : class` (`path` is `TRoot → T` or identity; builds `Expression<Func<TRoot, TValue>>` and calls `OrderBy`/`OrderByDescending`/`ThenBy`/`ThenByDescending<TValue>`), `object? Get(T item)`, `void Set(T item, object? value)`.
  - `public sealed class ODataProperty<T, TValue> : ODataProperty<T>` — ctor `(string name, Expression<Func<T, TValue>> template, Func<T, TValue> get, Action<T, TValue>? set)`.
  - `public abstract class ODataNavigation<TParent>` — `string Name`, `Type TargetType`, `bool IsCollection`.
  - `public sealed class ODataReference<TParent, [DynamicallyAccessedMembers(Trimming.EntityMembers)] TChild> : ODataNavigation<TParent>` — ctor `(string name, Expression<Func<TParent, TChild?>> template)`.
  - `public sealed class ODataCollection<TParent, [DynamicallyAccessedMembers(Trimming.EntityMembers)] TChild> : ODataNavigation<TParent>` — ctor `(string name, Expression<Func<TParent, IEnumerable<TChild>>> template)`.
  - `internal sealed class EdmModelFactory` — `internal static ODataSchema Build(IModel model, IReadOnlyList<ODataEntitySet> sets, ILogger logger)`; `internal sealed class ODataSchema` holds `IEdmModel Model`, `ODataEntitySet? FindSet(IEdmEntitySet set)`, `ODataEntitySet? FindSet(Type clrType)`, `IReadOnlyList<string> Warnings`.
- `Trimming` is Core's internal annotation class; the OData project sees it through `InternalsVisibleTo` (Task 2).

Rules for `EdmModelFactory.Build` (from the spec, "The EDM model"):
- Namespace of the EDM schema: the context's CLR namespace, or `Default`. Container name `Container`.
- `IModel` decides keys (single and composite), owned references (complex types), ignored properties; descriptors supply access. A mapped property without a descriptor (shadow) → left out, one warning. A key property without a descriptor → `InvalidOperationException` naming entity and property.
- Supported primitive CLR types (and their nullables): `string`, `bool`, `byte`, `short`, `int`, `long`, `float`, `double`, `decimal`, `Guid`, `DateTimeOffset`, `DateOnly`, `TimeOnly`, `TimeSpan`, `byte[]`, and enums. An enum becomes an EDM enum type; its members come from `Enum.GetNames(enumType)` and `Enum.GetValuesAsUnderlyingType(enumType)` (both AOT-safe; not `Enum.GetValues(Type)`, which requires dynamic code), with `enumType` = `Nullable.GetUnderlyingType(TValue) ?? TValue`. Any other type → property left out, one warning.
- Keyless entity types, derived types without their own set, `OwnsMany` → left out, one warning each.

- [ ] **Step 1: Write the failing tests** in `EdmModelFactoryTests` (test models in `Models/`, each with a hand-written descriptor table, as the generator will write it):
  - `Builds_sets_keys_properties_and_navigation_bindings` — `Categories`/`Products`: `model.FindDeclaredEntitySet("Products")` not null; key `Id`; `Price` is `Edm.Double` non-nullable; `Name` is `Edm.String`; navigation `Category` single, `Products` collection, bound to the other set.
  - `Composite_key_from_fluent_configuration` — `StockLevel` with `HasKey(s => new { s.ProductId, s.Warehouse })`: EDM key is `ProductId`, `Warehouse` in that order.
  - `Enum_becomes_an_edm_enum_type` — `ProductStatus { Active, Retired }`: `Edm.EnumType` with both members.
  - `Owned_reference_becomes_a_complex_type`.
  - `Shadow_property_is_left_out_with_a_warning` — `Warnings.Should().ContainSingle().Which.Should().Contain("ShadowNote")`.
  - `Keyless_entity_is_left_out_with_a_warning`, `Owned_collection_is_left_out_with_a_warning`, `Unsupported_property_type_is_left_out_with_a_warning` (a `System.Uri` property with a value converter).
  - `Key_without_descriptor_fails` — `act.Should().Throw<InvalidOperationException>().WithMessage("*Widget*Code*")`.
  - `Ignored_property_is_not_in_the_model` — property with `Ignore` in `OnModelCreating` has a descriptor, but is absent from EDM, and no warning.
- [ ] **Step 2: Run** `dotnet test --project tests/LittleMonkeyGene.OData.Tests --filter-class "*EdmModelFactoryTests"`. Expected: FAIL (types missing).
- [ ] **Step 3: Implement** the descriptors and `EdmModelFactory` (`Microsoft.OData.Edm.EdmModel`, `EdmEntityType`, `EdmEntityContainer`, `AddNavigationTarget`). Read `IModel` via `GetEntityTypes()` indexed by `ClrType` (never `FindEntityType(Type)`, IL2072).
- [ ] **Step 4: Run** the class and `dotnet build -c Release`. Expected: PASS, 0 warnings.
- [ ] **Step 5: Commit** `git commit -m "odata: package, descriptors and EDM model from IModel"` (add new files).

---

### Task 4: Request pipeline skeleton: routing, caller, service document, `$metadata`, errors

**Files:**
- Create: `src/LittleMonkeyGene.OData/Http/HttpResponseMessage.cs` (`IODataResponseMessageAsync` over `HttpResponse`), `Http/HttpRequestMessage.cs` (`IODataRequestMessageAsync` over `HttpRequest`), `Http/ODataCallerValues.cs`, `Http/ODataOptions.cs`, `Http/ODataRequestHandler.cs`, `Http/ODataErrors.cs`, `Http/ODataTranslationException.cs`
- Create: `src/LittleMonkeyGene.OData/ODataServiceCollectionExtensions.cs`, `src/LittleMonkeyGene.OData/ODataEndpointRouteBuilderExtensions.cs`
- Test: `tests/LittleMonkeyGene.OData.Tests/Http/SkeletonTests.cs` (a minimal `WebApplication` on `TestServer` over a test context with a hand-written descriptor table; the sample arrives in Task 6)

**Interfaces:**
- Consumes: Task 2 `RequestCallers.Create`; Task 3 descriptors, `EdmModelFactory.Build`, `ODataSchema`.
- Produces:
  - `public static IServiceCollection AddOData<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(this IServiceCollection services, Func<IReadOnlyList<ODataEntitySet>> sets) where TContext : DbContext` — registers a singleton `ODataService<TContext>` (internal) that builds the `ODataSchema` once, on first use, from a `TContext` resolved in a fresh scope with no caller context applied.
  - `public static RouteGroupBuilder MapOData<TContext>(this IEndpointRouteBuilder endpoints, string prefix, Action<ODataCallerValues>? values = null, Action<ODataOptions>? configure = null) where TContext : DbContext` — maps `GET` and `POST` on `{**path}` in a group at `prefix`.
  - `public sealed class ODataCallerValues` — `HttpContext Http { get; }`, `ODataCallerValues Add<TValue>(TValue value) where TValue : notnull` (same rules as `ApiCaller.With`: no `ClaimsPrincipal`, no duplicate type → `InvalidOperationException`), internal `IReadOnlyList<(Type Type, object Value)> Values`.
  - `public sealed class ODataOptions` — `int PageSize = 100`, `int MaxUrlLength = 4096`, `int MaxFilterDepth = 32`, `int MaxFilterNodeCount = 200`.
  - `internal sealed class ODataTranslationException(string message) : Exception` — anything thrown as this becomes 400 with its message.
  - `internal static class ODataErrors` — `Task WriteAsync(HttpContext http, int status, string code, string message)` (OData error payload, async writer) and `Task WriteProblemAsync(HttpContext http, Problem problem)` (status mapping per Global Constraints, `ChallengeAsync` for unauthenticated `Forbidden`).
  - `internal sealed class ODataRequestHandler<TContext>` — `Task HandleAsync(HttpContext http)`: URL length check (414 is not in the spec; use 400), parse with `ODataUriParser(schema.Model, serviceRoot, relativeUri)` and the limits, build the caller (`RequestCallers.Create` with `http.RequestServices`, `http.User`, callback values), dispatch on the last path segment kind to read/count/insert handlers (Tasks 6–8), map exceptions per Global Constraints.

- [ ] **Step 1: Write the failing tests** in `SkeletonTests`:
  - `Service_document_lists_every_set` — `GET /odata` → 200, JSON `value[*].name` = `["Categories","Products"]`, `@odata.context` ends with `/odata/$metadata`.
  - `Metadata_is_csdl_xml` — `GET /odata/$metadata` → 200, `application/xml`, body contains `<EntitySet Name="Products"`.
  - `Unknown_set_is_404_with_odata_error` — `GET /odata/Nope` → 404, JSON `error.code` not empty.
  - `Unsupported_segment_is_400_naming_it` — `GET /odata/Products/$ref` (or a property segment `Products(1)/Name`) → 400, `error.message` contains the segment.
  - `Url_over_the_limit_is_400` — 5000-character `$filter` → 400.
  - `Filter_over_the_depth_limit_is_400` — 40 nested parentheses → 400.
  - `Missing_required_caller_value_is_500_and_logged` — test model with a required `ICallerContext<Tenant>` and no callback → 500; a captured log entry at `Error`.
  - `Callback_values_reach_caller_context_classes` — callback `v => v.Add(new Tenant(2))` → the tenant service in the request scope holds 2 after the request.
  - `Callback_cannot_pass_a_principal` — `v.Add(new ClaimsPrincipal())` → `InvalidOperationException` (unit test on `ODataCallerValues`).
  - `MapOData_returns_a_group_that_accepts_authorization` — `.RequireAuthorization()` plus no user → 401 on `$metadata`.
- [ ] **Step 2: Run** `dotnet test --project tests/LittleMonkeyGene.OData.Tests --filter-class "*SkeletonTests"`. Expected: FAIL.
- [ ] **Step 3: Implement** the files above. Whether the message needs an `IServiceProvider` follows Task 1's finding; if one is needed, build it once in `ODataService<TContext>` with the library's default OData services and set it on the message adapters.
- [ ] **Step 4: Run** the class; expected PASS. Run `dotnet build -c Release`; 0 warnings.
- [ ] **Step 5: Commit** `git commit -m "odata: routing, caller values, service document, metadata and errors"`.

---

### Task 5: `$filter` translator

**Files:**
- Create: `src/LittleMonkeyGene.OData/Query/FilterTranslator.cs`, `Query/Literals.cs`, `Query/QueryMethods.cs`
- Test: `tests/LittleMonkeyGene.OData.Tests/Query/FilterTranslatorTests.cs`

**Interfaces:**
- Consumes: Task 3 descriptors (`Access`, `Literal`), `ODataSchema`; Task 4 `ODataTranslationException`.
- Produces:
  - `internal static class FilterTranslator` — `internal static Expression<Func<T, bool>> Translate<T>(FilterClause filter, ODataEntitySet<T> set, ODataSchema schema) where T : class`.
  - `internal static class Literals` — `internal static Expression Of<TValue>(TValue value)` returning the body of `() => value` (a member read on a closure constant); and `internal static Expression ForPrimitive(object? value, IEdmPrimitiveTypeReference type)` — a `switch` over the closed set of primitive types in Task 3 (and nullables), calling `Of<int>`, `Of<string>`, … ; anything else throws `ODataTranslationException`.
  - `internal static class QueryMethods` — closed `MethodInfo`s from templates: `string.Contains(string)`, `StartsWith(string)`, `EndsWith(string)`, `ToLower()`, `ToUpper()`, `string.Compare(string, string)`. `ODataCollection<TParent, TChild>` gets internal `Expression Any(Expression source, Func<ParameterExpression, Expression>? body)` and `All(...)` using `Enumerable.Any<TChild>`/`All<TChild>` methods taken from templates inside the closed generic class, and `Expression.Lambda<Func<TChild, bool>>`.

Translation rules (spec "Expressions" and "Reading" step 5):
- Supported nodes: `BinaryOperatorNode` (`eq ne gt ge lt le and or`), `UnaryOperatorNode` (`not`), `ConstantNode` (incl. `null`), `ConvertNode`, `SingleValuePropertyAccessNode`, `SingleNavigationNode`, `SingleValueFunctionCallNode` for `contains startswith endswith tolower toupper length`, `AnyNode`, `AllNode`, `NonResourceRangeVariableReferenceNode`/`ResourceRangeVariableReferenceNode` for `$it` and lambda variables.
- A literal compared with a property is parameterised with the property's own `Literal` (so enums and nullables get the property's type); otherwise with `Literals.ForPrimitive`.
- `gt ge lt le` on strings → `string.Compare(a, b) op 0`. Enum ordering comparisons → `Convert` both sides to the underlying type. Mixed nullable/non-nullable → `Convert` the non-nullable side to the nullable type.
- Anything else → `ODataTranslationException("$filter: <kind> is not supported")` naming the node kind or function.

- [ ] **Step 1: Write the failing tests** (parse with `ODataUriParser` against a test schema, translate, then run the lambda against an in-memory `IQueryable` *and* assert shape):
  - `Comparison_on_double_with_int_literal` — `Price gt 5` → rows with price > 5; the literal side is a `MemberExpression` on a `ConstantExpression` (parameterised).
  - `Literals_are_parameters_in_sql` — over SQLite, `Name eq 'Saw'` run through `ApiQuery<Product>.Where(...)`; `ToQueryString()` on the underlying query (or a logged command) contains `@` parameter and not `'Saw'`.
  - `And_or_not_and_parentheses`, `Null_comparison_on_nullable`, `Int_property_eq_null_is_false_not_error`.
  - `String_functions` — `contains(Name,'a')`, `startswith`, `endswith`, `tolower(Name) eq 'saw'`, `toupper`, `length(Name) gt 3`.
  - `String_ordering_comparison` — `Name gt 'M'`.
  - `Enum_equality_and_ordering` — `Status eq LittleMonkeyGene.Tests.ProductStatus'Retired'` and `Status gt ...`.
  - `Navigation_path` — `Category/Name eq 'Tools'`.
  - `Any_and_all` — on `Categories`: `Products/any(p: p.Price gt 25)`, `Products/all(p: p.Discontinued eq false)`.
  - `Unsupported_function_is_named` — `year(Created) eq 2026` → `ODataTranslationException` with message containing `year`.
  - `Unsupported_node_is_named` — `$filter=Name in ('a','b')` → exception containing `In`.
  - (Review Focus 1) `Long_literal_against_int_key`, `Enum_by_string_literal`, `Null_against_non_nullable` — translate or throw `ODataTranslationException`; never another exception type.
- [ ] **Step 2: Run** `--filter-class "*FilterTranslatorTests"`. Expected: FAIL.
- [ ] **Step 3: Implement.** Build with `Expression.MakeBinary` on matched types after the conversions above; wrap the body as `Expression.Lambda<Func<T, bool>>(body, parameter)`.
- [ ] **Step 4: Run**; PASS; `dotnet build -c Release` 0 warnings.
- [ ] **Step 5: Commit** `git commit -m "odata: \$filter translator with parameterised literals"`.

---

### Task 6: Sample host and reads (set, key, navigation, `$filter`, `$orderby`, `$select`)

**Files:**
- Create: `samples/LittleMonkeyGene.Samples.Shop/LittleMonkeyGene.Samples.Shop.csproj` (`Microsoft.NET.Sdk.Web`, `IsPackable=false`, references Core and OData as projects, the Core generator as analyzer, and — until Task 9 — no OData generator), `Program.cs`, `Shop.cs`, `Hooks.cs`, `HeaderAuthentication.cs`, `ShopDescriptors.cs` (hand-written table, deleted in Task 9)
- Create: `src/LittleMonkeyGene.OData/Http/ReadHandler.cs`, `Http/ResourceWriter.cs`
- Modify: `LittleMonkeyGene.slnx` (add the sample under `/samples/`)
- Test: `tests/LittleMonkeyGene.OData.Tests/Http/ShopFactory.cs` (`WebApplicationFactory<Program>` with a per-test SQLite in-memory connection and seed), `Http/ReadTests.cs`

**Interfaces:**
- Consumes: Tasks 2–5.
- Produces:
  - Sample model (`LittleMonkeyGene.Samples.Shop` namespace): `Category { int Id; string Name; List<Product> Products }`, `Product : ITenantOwned { int Id; string Name; double Price; bool Discontinued; ProductStatus Status; int TenantId; int CategoryId; Category Category }`, `Supplier { string Code (key); string Name }`, `StockLevel { int ProductId; string Warehouse; int Quantity }` with `HasKey(s => new { s.ProductId, s.Warehouse })`. `[ApiContext] partial class ShopContext`.
  - Hooks: `TenantFilter : IFilter<ITenantOwned>`; `ProductAuthorizer : IAuthorize<Product>` denying unauthenticated users for every `Operation` (`HookResult.Reject(ProblemKind.Forbidden, ...)`); `RetiredHiddenFilter : IFilter<Product>` hiding `Status == ProductStatus.Retired` (all Task 6 seed rows are `Active`); `PriceValidator : IValidate<Product>` rejecting negative prices; `TenantContext : ICallerContext<Tenant>` setting scoped `CurrentTenant`.
  - Test authentication: scheme `Header`, user name from `X-User`; no header → anonymous principal.
  - `Program.cs`: `MapOData<ShopContext>("odata", v => { if (v.Http.Request.Headers.TryGetValue("X-Tenant", out var t)) v.Add(new Tenant(int.TryParse(t, out var id) ? id : throw new ODataBadRequestException("X-Tenant must be a number."))); })` — `public sealed class ODataBadRequestException(string message) : Exception` is added to the OData package's public API, so callbacks can refuse a request with 400 (Review Focus 5). `public partial class Program;` for the factory.
  - `internal static class ReadHandler` — `Task ReadSetAsync<T>`, `ReadKeyAsync<T>`, `ReadNavigationAsync<TParent>` (signatures left to the implementer; all generic in reference types only).
  - `internal static class ResourceWriter` — writes a feed or a single resource with `@odata.context`, honouring `$select` (selected properties plus key).

Read rules (spec "Reading" steps 3, 4, 6, 9, 10):
- Key lookup: `Where` with `Access(key) == Literal(value)` per key part, combined with `AndAlso`.
- Navigation: first `AnyAsync` on the keyed parent (missing → 404), then `Select`/`SelectMany` via the descriptor template. Single-valued with no row → 204. Collection with no rows → 200 `value: []`.
- `$orderby`: for each item, find the `ODataProperty` (directly, or through one `ODataReference` for `Category/Name`) and call `Order(query, path, descending, then)`. Do not append the key (Core does).
- `$select`: write only selected properties plus key properties.

- [ ] **Step 1: Write the failing tests** in `ReadTests` (seed: tenants 1 and 2; categories Tools, Garden; products Hammer(1, 10.0), Saw(1, 20.0, discontinued), Drill(2, 30.0); suppliers `A/B`, `O'Brien`; stock levels (1,'North',5),(1,'South',0)). Every request sends `X-User: alice`, `X-Tenant: 1` unless stated:
  - `Reads_a_set_filtered_by_tenant` — `GET /odata/Products` → names `Hammer`, `Saw` only.
  - `Key_lookup` — `Products(1)` → 200 `Hammer`; `Products(3)` (tenant 2) → 404.
  - `Composite_key` — `StockLevels(ProductId=1,Warehouse='North')` → `Quantity` 5.
  - (Review Focus 2) `String_keys_with_escapes` — `Suppliers('A%2FB')` → 200 name of `A/B`; `Suppliers('O''Brien')` → 200.
  - `Collection_navigation` — `Categories(1)/Products` → tenant-1 products only; `Categories(2)/Products` (no products) → 200 `[]`; `Categories(99)/Products` → 404.
  - `Reference_navigation` — `Products(1)/Category` → `Tools`; `Products(3)/Category` → 404 (parent hidden).
  - `Filter_through_navigation_cannot_match_hidden_rows` — tenant 2's product is in `Tools`: `Categories?$filter=Products/any(p: p.Name eq 'Drill')` with tenant 1 → empty.
  - `Orderby_int_double_string_and_navigation` — `$orderby=Price desc` → Saw, Hammer; `$orderby=Name` → Hammer, Saw; `$orderby=Category/Name,Id`.
  - `Select_shapes_the_response` — `Products?$select=Name` → objects with `Id` and `Name` only (plus annotations).
  - `Anonymous_read_of_products_is_challenged` — no `X-User` → 401.
  - `Read_authorizer_denies_navigation_target` — anonymous `Categories(1)/Products` → 401.
  - `Unsupported_filter_is_400_named`.
  - (Review Focus 5) `Malformed_tenant_header_is_400` — `X-Tenant: abc` → 400.
- [ ] **Step 2: Run** `--filter-class "*ReadTests"`. Expected: FAIL.
- [ ] **Step 3: Implement** `ReadHandler`, `ResourceWriter`, `ODataBadRequestException` handling in `ODataRequestHandler`, and the sample.
- [ ] **Step 4: Run** the class and `dotnet test`; PASS; 0 warnings.
- [ ] **Step 5: Commit** `git commit -m "odata: reads, sample shop host"`.

---

### Task 7: Paging and `$count`

**Files:**
- Modify: `src/LittleMonkeyGene.OData/Http/ReadHandler.cs`, `Http/ResourceWriter.cs`
- Test: `tests/LittleMonkeyGene.OData.Tests/Http/PagingTests.cs`

**Interfaces:**
- Consumes: Task 4 `ODataOptions.PageSize`; Task 6 handlers.
- Produces: `$top`/`$skip`/`$count` support and `@odata.nextLink`, `@odata.count`; `GET {set}/$count` as `text/plain`.

Rules (spec "Reading" steps 7, 8): `$top`/`$skip` beyond `int.MaxValue` → 400. Fetch `min(top, pageSize) + 1` rows; if more than the page remains and the client's `$top` is not exhausted, emit a next link that keeps `$filter`, `$orderby`, `$select`, `$count`, sets `$skip` to `skip + pageSize`, and sets `$top` to the remaining client `$top` (omitted when the client gave none). `$count=true` runs `CountAsync` without skip/top as a separate operation.

- [ ] **Step 1: Write the failing tests** (on top of the Task 6 seed, add tenant-1 products so tenant 1 sees exactly 250; options `PageSize = 100`):
  - `First_page_has_next_link` — `Products` → 100 items, next link with `$skip=100`.
  - `Following_next_links_reaches_the_end_without_an_empty_page` — follow links: pages of 100, 100, 50; the last page has no next link.
  - `Exactly_full_last_page_has_no_next_link` — 200 products total → second page has no link.
  - `Next_link_keeps_query_options` — `$filter=Price gt 0&$orderby=Name&$select=Name&$count=true` → link contains all four.
  - `Client_top_larger_than_page` (Review Focus 3) — `$top=150` → 100 items, link with `$top=50`; following it gives 50 and no link.
  - `Top_zero_with_count` (Review Focus 3) — `$top=0&$count=true` → `value: []`, `@odata.count` = total.
  - `Skip_past_end` (Review Focus 3) — `$skip=10000` → `[]`, no link.
  - `Count_ignores_paging` — `$top=5&$count=true` → `@odata.count` = total visible.
  - `Count_segment_is_plain_text` — `Products/$count` → `text/plain`, body = total visible for tenant 1.
  - `Top_overflow_is_400` — `$top=3000000000`.
- [ ] **Step 2: Run** `--filter-class "*PagingTests"`; FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run**; PASS.
- [ ] **Step 5: Commit** `git commit -m "odata: paging, next links and \$count"`.

---

### Task 8: `POST`

**Files:**
- Create: `src/LittleMonkeyGene.OData/Http/InsertHandler.cs`, `Http/ResourceReader.cs`
- Modify: `samples/LittleMonkeyGene.Samples.Shop/Hooks.cs` (add `TenantStamp : IBeforeInsert<Product>` setting `TenantId` from `CurrentTenant` when it is 0, and `TenantCheck : IValidate<Product>` rejecting `Invalid` when `TenantId` is non-zero and differs)
- Test: `tests/LittleMonkeyGene.OData.Tests/Http/InsertTests.cs`

**Interfaces:**
- Consumes: Task 3 `ODataEntitySet<T>` (create, `Set`, `CanWrite`), `IModel` property metadata; Task 6 `ResourceWriter`; Task 2 caller.
- Produces: `internal static class InsertHandler` — `Task InsertAsync<T>(...)` (reference-type generic only).

Rules (spec "Inserting"): body must be `application/json` (OData JSON) else 415; read with `CreateODataResourceReaderAsync`; refuse nested resources and `@odata.bind` (400); refuse a client value for an `IProperty` whose `ValueGenerated` includes `OnAdd` or that has computed SQL (400 naming it); unknown property, wrong type or `null` for non-nullable → 400 naming it; call `caller.InsertAsync(item)`; on success re-read by key through `Query<T>()`: found → 201 with body (`#Set/$entity` context), `Location` and `OData-EntityId`; not visible → 201 with headers and no body. `Prefer: return=minimal` → 204 with `Location`, `OData-EntityId`, `Preference-Applied: return=minimal`. `DbUpdateException` (not concurrency) → 409 generic message, logged.

- [ ] **Step 1: Write the failing tests:**
  - `Creates_and_returns_201_with_location` — `POST /odata/Products {"Name":"Chisel","Price":5,"CategoryId":1}` → 201, `Location` ends with `/odata/Products(<new id>)`, body `TenantId` = 1.
  - `Validation_hook_rejects_with_400` — `"Price":-1` → 400 from the sample's `PriceValidator`.
  - `Generated_key_is_refused` — body with `"Id":42` → 400 containing `Id`.
  - `Other_tenant_is_refused` — `"TenantId":2` → 400; no row inserted.
  - `Duplicate_key_is_409` — `POST /odata/Suppliers {"Code":"A/B","Name":"x"}` → 409, body does not contain `UNIQUE` or `constraint`.
  - `Response_is_re_read_through_filters` — posting a product with `"Status":"Retired"` (hidden by `RetiredHiddenFilter`) → 201, `Location`, empty body; the row exists in the database.
  - `Return_minimal_is_204` — `Prefer: return=minimal` → 204 with the three headers.
  - `Non_json_body_is_415` — `text/plain`.
  - `Navigation_in_body_is_400` — `"Category":{"Name":"x"}` and `"Category@odata.bind":"Categories(1)"`.
  - (Review Focus 4) `Bad_bodies_are_400_naming_the_property` — unknown property `"Colour"`, `"Price":"abc"`, `"Name":null`.
  - `Anonymous_insert_is_challenged` — no `X-User` → 401 from `ProductAuthorizer`; no row inserted.
- [ ] **Step 2: Run** `--filter-class "*InsertTests"`; FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run**; PASS; `dotnet test` all green.
- [ ] **Step 5: Commit** `git commit -m "odata: POST through the insert pipeline"`.

---

### Task 9: OData generator

**Files:**
- Create: `src/LittleMonkeyGene.OData.Generators/LittleMonkeyGene.OData.Generators.csproj` (netstandard2.0, like `LittleMonkeyGene.Generators.csproj`; links `../LittleMonkeyGene.Generators/{SymbolExtensions,EquatableArray,IsExternalInit,KnownNames}.cs` and the `Models` it needs as `<Compile Include=... Link=...>`)
- Create: `src/LittleMonkeyGene.OData.Generators/ODataGenerator.cs`, `ODataEmitter.cs`, `Models/ODataPropertyModel.cs`
- Modify: `src/LittleMonkeyGene.OData/LittleMonkeyGene.OData.csproj` (project reference to the generator with `ReferenceOutputAssembly="false"` and an `AddGeneratorToPackage` target like Core's)
- Modify: `samples/LittleMonkeyGene.Samples.Shop` (reference the OData generator as analyzer; delete `ShopDescriptors.cs`; `Program.cs` calls `AddShopContextOData()`)
- Test: `tests/LittleMonkeyGene.Generators.Tests/ODataGeneratorTests.cs` (reuse `GeneratorHarness`; add a reference to the OData generator project)

**Interfaces:**
- Consumes: Task 3 descriptor constructors (exact signatures there); Task 4 `AddOData<TContext>`, `ODataCallerValues.Add<TValue>`.
- Produces, per `[ApiContext]` class `X` in namespace `N`, file `N.XOData.g.cs` with `public static partial class XOData` (accessibility follows the context, as `XApi` does) containing:
  - `public static IServiceCollection AddXOData(this IServiceCollection services)` → `AddOData<X>(services, static () => [ new ODataEntitySet<E>("Set", static () => new E(), [ ...properties ], [ ...navigations ]), ... ])`.
  - per public instance property with a public getter, of any type except entity types and entity collections: `new ODataProperty<E, TValue>("Name", static e => e.Name, static e => e.Name, <setter or null>)`; setter `static (e, v) => e.Name = v` only if the setter is public and not `init`.
  - per navigation the Core generator already finds (`NavigationModel`): `ODataReference<E, C>` or `ODataCollection<E, C>` with `static e => e.Nav`.
  - per value type of a non-optional or optional caller context class other than `ClaimsPrincipal`: `public static ODataCallerValues Add(this ODataCallerValues values, V value) => values.Add<V>(value);`.
  - Emitted only when the compilation contains type `LittleMonkeyGene.ODataEntitySet\`1`.

- [ ] **Step 1: Write the failing tests** in `ODataGeneratorTests`:
  - `Emits_nothing_without_the_odata_package` — harness compilation without the OData assembly → no `*OData.g.cs`.
  - `Emits_the_table_for_the_harness_model` — with the OData assembly referenced: compiles with no diagnostics; generated source contains `new global::LittleMonkeyGene.ODataProperty<global::Shop.Product, double>("Price"` and `ODataCollection<global::Shop.Category, global::Shop.Product>("Products"`.
  - `Read_only_and_init_properties_get_no_setter`.
  - `Emits_typed_Add_for_caller_context_values` — `Add(this global::LittleMonkeyGene.ODataCallerValues values, global::Shop.Tenant value)`.
  - `Snapshot_of_one_entity` — compare the emitted text for `Category` with an expected string in the test (update deliberately when the emitter changes).
- [ ] **Step 2: Run** `dotnet test --project tests/LittleMonkeyGene.Generators.Tests --filter-class "*ODataGeneratorTests"`; FAIL.
- [ ] **Step 3: Implement** the generator; switch the sample to the generated table; delete `ShopDescriptors.cs`.
- [ ] **Step 4: Run** `dotnet test` (all projects; the sample's HTTP tests now run on the generated table). PASS, 0 warnings.
- [ ] **Step 5: Commit** `git commit -m "odata: generator for the descriptor table and caller value overloads"`.

---

### Task 10: OpenAPI endpoint, packaging and the consumer

**Files:**
- Create: `src/LittleMonkeyGene.OData/OpenApi/ODataOpenApi.cs`
- Modify: `src/LittleMonkeyGene.OData/ODataEndpointRouteBuilderExtensions.cs` (add `MapODataOpenApi`)
- Modify: `samples/LittleMonkeyGene.Samples.Shop/Program.cs`
- Modify: `build/check-package.sh` (second argument `core|odata`; for `odata` require `lib/net11.0/LittleMonkeyGene.OData.dll`, `.xml`, `analyzers/dotnet/cs/LittleMonkeyGene.OData.Generators.dll`, README, MIT, repository commit, and a nuspec dependency `id="LittleMonkeyGene.Core" version="[<version>]"`)
- Modify: `.github/workflows/ci.yml` (check both packages; consumer run unchanged in shape)
- Modify: `tests/PackageConsumer/PackageConsumer.csproj`, `Program.cs` (reference `LittleMonkeyGene.OData`; build a `WebApplication`, `MapOData`, request `$metadata` in-process via `TestServer`-free `HttpClient` against `app.Urls` on a random port, exit non-zero on failure)
- Modify: `docs/api/LittleMonkeyGene.Docs.docsproj` (include the OData assembly the way Core is included), `.github/workflows/docs.yml` (build `src/LittleMonkeyGene.OData` too)
- Delete: `samples/Probes/`
- Test: `tests/LittleMonkeyGene.OData.Tests/Http/OpenApiTests.cs`

**Interfaces:**
- Produces: `public static RouteHandlerBuilder MapODataOpenApi<TContext>(this IEndpointRouteBuilder endpoints, string pattern) where TContext : DbContext` — converts `ODataSchema.Model` with `OpenApiConvertSettings` restricted to reads and `POST` (no `PATCH`/`DELETE`, no `$expand`), serves OpenAPI 3.x JSON, written asynchronously.

**If Task 1 recorded "OpenAPI endpoint: dropped":** skip `ODataOpenApi.cs` and `MapODataOpenApi`; keep `OpenApiTests` with one test marked `[Fact(Skip = "Microsoft.OpenApi.OData 3.2.1 fails on Edm 9: see docs/spike-1-findings.md")]`.

- [ ] **Step 1: Write the failing tests** in `OpenApiTests`:
  - `Serves_an_openapi_document` — `GET /odata/openapi.json` → 200, JSON `openapi` starts with `3.`, `paths` has `/Products` and `/Products({Id})`.
  - `Has_no_patch_or_delete` — no `patch`/`delete` operations anywhere in `paths`.
  - `Requires_authorization_when_asked` — sample maps it with `.RequireAuthorization()` → anonymous 401.
- [ ] **Step 2: Run** `--filter-class "*OpenApiTests"`; FAIL.
- [ ] **Step 3: Implement** the endpoint; update package checks, CI, consumer, docs project; delete the probes.
- [ ] **Step 4: Verify:** `dotnet test` PASS; `dotnet pack -c Release -o artifacts/unsigned` then `build/check-package.sh artifacts/unsigned/LittleMonkeyGene.Core.<v>.nupkg core` and `... LittleMonkeyGene.OData.<v>.nupkg odata` both exit 0; `dotnet run --project tests/PackageConsumer -c Release -p:LittleMonkeyGeneVersion=<v>` exits 0; `dotnet build docs/api/LittleMonkeyGene.Docs.docsproj -c Release` lists OData pages.
- [ ] **Step 5: Commit** `git commit -m "odata: OpenAPI endpoint, packaging, consumer and docs"`.

---

### Task 11: Publish jobs and smoke scenarios

**Files:**
- Create: `tests/LittleMonkeyGene.OData.Tests/Smoke/SmokeScenarios.cs` (abstract class with an `HttpClient Client` and a `bool DataQueriesSupported` property, holding the spec's smoke list as `[Fact]`s), `Smoke/InProcessSmokeTests.cs` (runs the scenarios on `ShopFactory`), `Smoke/PublishedSmokeTests.cs` (runs them against `ODATA_SMOKE_URL`; every test skipped when the variable is unset; reads `ODATA_SMOKE_AOT=1` to set `DataQueriesSupported = false`)
- Modify: `samples/LittleMonkeyGene.Samples.Shop/LittleMonkeyGene.Samples.Shop.csproj` (`<TrimmerSingleWarn>false</TrimmerSingleWarn>`; `<WarningsNotAsErrors>` with the third-party codes from Task 1's findings, one line per code with a comment naming the assembly; compiled model folder `CompiledModels/` from `dotnet ef dbcontext optimize --nativeaot`, used only when `$(PublishAot)` is `true` via a `NATIVE_AOT` constant)
- Modify: `samples/LittleMonkeyGene.Samples.Shop/Program.cs` (`--urls` honoured; `--seed <path>` creates and seeds a SQLite file; `#if NATIVE_AOT` `options.UseModel(ShopContextModel.Instance)`)
- Modify: `.github/workflows/ci.yml` — jobs `publish-trimmed` and `publish-aot` (both `ubuntu-latest`, `needs: build`, permissions `contents: read`):
  - publish (`-r linux-x64 --self-contained -p:PublishTrimmed=true`, resp. `-p:PublishAot=true`), fail if the publish log has warnings whose source is a `LittleMonkeyGene.*` assembly (the `WarningsNotAsErrors` list keeps third-party ones as warnings, so `TreatWarningsAsErrors` does this);
  - start the binary with `--seed`, wait for `/odata/$metadata`, run `dotnet test --project tests/LittleMonkeyGene.OData.Tests --filter-class "*PublishedSmokeTests"` with `ODATA_SMOKE_URL` (and `ODATA_SMOKE_AOT=1` in the AOT job).
- Modify: `docs/spike-1-findings.md`

**Interfaces:**
- Consumes: everything above.
- Produces: the two CI jobs; the final findings.

Smoke list (spec "Trimming and AOT"): service document; `$metadata`; a set; a key; a composite key; a navigation incl. 404 and 204; `$filter` with a string function, a navigation path and `any`; `$orderby` on `int`, `double`, `string`; paging to the end; `$count`; `$select`; `POST` incl. the tenant rule; tenant filter through the callback; OpenAPI (skipped if dropped). When `DataQueriesSupported` is false, the data scenarios are replaced by one scenario asserting that `GET /odata/Products` returns 500; the CI job prints the binary's console output, and the findings quote EF's message from it. If EF 11 behaves differently (runs interpreted, or fails at startup), record that in the findings and change this one assertion to match what was observed.

- [ ] **Step 1: Write the scenarios** and run `--filter-class "*InProcessSmokeTests"`. Expected: PASS (behaviour exists since Tasks 6–10).
- [ ] **Step 2: Trimmed publish locally:** `dotnet publish samples/LittleMonkeyGene.Samples.Shop -c Release -r <rid> --self-contained -p:PublishTrimmed=true -o artifacts/shop-trimmed`. Expected: succeeds; only baseline third-party warnings. Start it with `--seed /tmp/shop.db --urls http://127.0.0.1:5199`, then `ODATA_SMOKE_URL=http://127.0.0.1:5199 dotnet test --project tests/LittleMonkeyGene.OData.Tests --filter-class "*PublishedSmokeTests"`. Expected: PASS. Any failure is a trimming bug in our code: fix it (annotation or descriptor change), never suppress.
- [ ] **Step 3: AOT publish locally** with `-p:PublishAot=true -o artifacts/shop-aot`; run the same with `ODATA_SMOKE_AOT=1`. Expected: metadata, service document and OpenAPI pass; data scenarios show EF's refusal.
- [ ] **Step 4: Add the CI jobs**; push the branch and confirm both jobs green on the pull request.
- [ ] **Step 5: Complete `docs/spike-1-findings.md`:** answers to the three questions; warning baselines per assembly; what bent in the design; deferred items (from the spec's non-goals and anything found); the change-tracker and idempotent-caller-context rules for `In-Process API Design`; that every `DbUpdateException` maps to 409.
- [ ] **Step 6: Commit** `git commit -m "ci: trimmed and AOT publish of the OData sample with smoke tests; spike 1 findings"`.

---

## After the plan

Update the vault: `OData Adapter Design.md` gets an "Implementation status" section and `status: built`; `Architecture and Feasibility Study.md` marks spike 1 done with a pointer to `docs/spike-1-findings.md`; `Introduction.md` engineering-standards table is unchanged unless CI changed a standard.
