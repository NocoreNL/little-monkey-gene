# Spike 1 findings: OData, OpenAPI and AOT probes

Probe project: `samples/Probes/ODataProbes` (throwaway, not in `LittleMonkeyGene.slnx`). Machine: macOS arm64, .NET SDK 11.0.100, `-r osx-arm64`. Packages: Microsoft.OData.Core 9.0.0, Microsoft.OData.Edm 9.0.0, Microsoft.OpenApi.OData 3.2.1 (pulls Microsoft.OpenApi 3.5.1), Microsoft.EntityFrameworkCore(.Sqlite/.Design) 11.0.0. All requested versions exist on nuget.org; no substitutions.

## OpenAPI endpoint: dropped

`Microsoft.OpenApi.OData` 3.2.1 does not work against `Microsoft.OData.Edm` 9.0.0. The OpenAPI endpoint is dropped from this spike (see "OpenAPI on Edm 9"). Revisit when a Microsoft.OpenApi.OData release is built against Edm 9.

## OpenAPI on Edm 9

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

## OData messages without a service provider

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

## Trimmed publish

Command: `dotnet publish samples/Probes/ODataProbes -c Release -r osx-arm64 --self-contained -p:PublishTrimmed=true -p:TrimmerSingleWarn=false -p:TreatWarningsAsErrors=false` (osx-arm64 instead of linux-x64). Exit 0, output 36 MB.

Warnings (distinct, from the first run, before a compiled model existed; 459 total `IL` trim warnings, plus `NU1903` x2). Grouped by the assembly owning the warned method:

| Assembly | Count | Codes |
|---|---|---|
| Microsoft.EntityFrameworkCore | 435 | IL2026 x66, IL2055 x2, IL2060 x106, IL2062 x8, IL2067 x33, IL2069 x7, IL2070 x1, IL2071 x2, IL2072 x125, IL2073 x1, IL2074 x2, IL2075 x19, IL2076 x10, IL2077 x1, IL2081 x3, IL2087 x10, IL2090 x5, IL2091 x12, IL2092 x6, IL2093 x4, IL2111 x12 |
| Microsoft.OData (Core and Edm) | 5 | IL2026 x1 (`UriParserHelper.TryRemoveQuotes`, `JsonSerializer.Deserialize<string>`), IL2070 x3 (`Edm.PlatformHelper.GetNonPublicNestedTypes`, `Edm.Validation.InterfaceValidator` x2), IL2072 x1 (`InterfaceValidator.CreateInterfaceVisitorsMap`, `Activator.CreateInstance`) |
| Microsoft.OpenApi.OData | 2 | IL2026 x2 (`NavigationPropertyPathItemHandler.SetExtensions`, `OperationPathItemHandler.SetExtensions`, `JsonArray.Add`) |
| ProbeContext (probe code) | 1 | IL2026 (`DbContext()` ctor) |
| EF Core shared internals (`System.SharedTypeExtensions`, `System.Reflection.*Extensions`, compiled into EF) | 16 | IL2067 x7, IL2070 x3, IL2072 x3, IL2075 x3 |

A second publish after the compiled model was generated (Step 5) shows 455 distinct warnings with the same shape (EF 431, OData 5, OpenApi.OData 2, probe 1, shared 16); the compiled model does not remove EF's warnings in a trimmed (non-AOT) build.

Runtime behaviour of the published trimmed binary:

- OData messages (`/noprovider`, `/provider`): work, output identical to JIT.
- OpenAPI: same `MissingMethodException` as JIT (library incompatibility, not trimming).
- EF query (`Where` with captured value, `OrderBy`, `Take`, plus raw-SQL schema and `SaveChanges`): works in the final probe (`QUERY OK: b,c`). In the first probe version the trimmed binary threw `System.MissingMethodException: Constructor on type 'Microsoft.EntityFrameworkCore.ChangeTracking.EntryCurrentValueComparer`1[[System.Int32,...]]' not found.` That version used `Database.EnsureDeleted()/EnsureCreated()` and no compiled model. After the compiled model was added (and EnsureCreated replaced with raw SQL) the same publish settings succeed. So trimmed EF runs only partially by luck of which code paths the app touches; the compiled model is what makes it work, and the warnings stay.

## Native AOT publish

Steps: `dotnet ef dbcontext optimize --project samples/Probes/ODataProbes --nativeaot` generated `CompiledModels/` (ProbeContextModel, ProbeContextModelBuilder, ItemEntityType, ItemUnsafeAccessors, assembly attributes); "NativeAOT support is experimental and can change in the future." Publish: `dotnet publish ... -r osx-arm64 --self-contained -p:PublishAot=true -p:TrimmerSingleWarn=false -p:TreatWarningsAsErrors=false`. The toolchain is present and publish succeeds (exit 0, 33 MB binary, "Generating native code").

Warnings: 610 distinct (`IL2xxx` trim + `IL3050`/`IL3051` AOT), grouped by owning assembly:

| Assembly | Count | Codes |
|---|---|---|
| Microsoft.EntityFrameworkCore | 594 | IL2026 x66, IL2046 x3, IL2055 x2, IL2060 x94, IL2062 x4, IL2067 x16, IL2069 x1, IL2070 x1, IL2071 x2, IL2072 x68, IL2074 x2, IL2075 x18, IL2076 x9, IL2081 x3, IL2087 x5, IL2090 x3, IL2091 x5, IL2092 x2, IL2093 x1, IL2111 x12, IL3050 x272, IL3051 x5 |
| Microsoft.OData (Core and Edm) | 6 | IL2026 x1, IL2070 x3, IL2072 x1, IL3050 x1 (`UriParserHelper.TryRemoveQuotes`, `JsonSerializer.Deserialize<string>`) |
| Microsoft.OpenApi.OData | 4 | IL2026 x2, IL3050 x2 (`JsonArray.Add<string>` in the two `SetExtensions` methods) |
| ProbeContext / Program (probe code) | 4 | IL2026 x1, IL3050 x3 (`DbContext()` ctor; `Program` minimal-API lambda dynamic code) |
| EF Core shared internals / BCL-attributed | 13 | IL2067 x4, IL2070 x3, IL2072 x3, IL2075 x2, IL3050 x1 |

Additionally ILC reports 8 `will always throw` methods, all in Microsoft.OpenApi.OData (the Edm 9 incompatibility listed under "OpenAPI on Edm 9"). No warning of any kind is attributed to the Microsoft.OData message-writing path beyond the single `TryRemoveQuotes` (URI parser) one; the `ODataMessageWriter` JSON writing path is warning-free.

Runtime behaviour of the AOT binary:

- OData messages: both endpoints work, output identical to JIT. This is the AOT-safe part of OData.
- OpenAPI: `MissingMethodException: Method not found: 'IEdmOperationReturn ExtensionMethods.GetReturn(IEdmOperation)'` (thrown through `Internal.Runtime.TypeLoaderExceptionHelper`).
- EF with the compiled model: raw SQL schema creation and `SaveChanges` insert work. The runtime-composed query fails exactly as expected:
  `QUERY FAILED at step [runtime-composed query (Where captured value, OrderBy, Take)]: System.InvalidOperationException: Query wasn't precompiled and dynamic code isn't supported with NativeAOT.`
- `Database.EnsureDeleted()/EnsureCreated()` throw `InvalidOperationException: Design-time DbContext operations are not supported when publishing with NativeAOT.` (first AOT run; the probe was then changed to raw SQL).

## Consequences for the adapter

- Drop the OpenAPI endpoint for now (library incompatible with Edm 9, regardless of publish mode).
- `ODataMessageWriter` works without a service provider and without synchronous IO; use async writer APIs only.
- Under Native AOT, queries must be precompiled (`dotnet ef dbcontext optimize --nativeaot --precompile-queries`) or composed in a way EF can precompile; runtime-composed `IQueryable` pipelines (the generic OData adapter shape) will not run.
- Trimmed (non-AOT) publish works for the probed paths only with a compiled model; EF warnings (~430) remain and cannot be silenced by the adapter.
