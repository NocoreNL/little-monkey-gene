# Multiple Contexts, Plan 1: Declaration and One Model per Context Implementation Plan (issue #83)

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Three things, the first two steps of the design's build order:
- A context can be declared on an optional API class, `[ApiContext<TContext>]`, so that a data model assembly that does not reference LittleMonkeyGene can be served. `[ApiContext]` on the context stays a first-class form; both forms produce the same generated names.
- Each context gets its own model. `ApiModel` is no longer registered unkeyed; a closed generic `ContextModel<TContext>` holds it, and the five places that resolve the model resolve that. The refusal of a second context goes away.
- The two adapter details that break with two contexts are fixed: the GraphQL schema name, and the OData EDM namespace, which becomes `ODataOptions.Namespace`.

**Architecture:**
- **Declaration.** Core gains `ApiContextAttribute<TContext>` (generic, `where TContext : DbContext`). The generator finds it with a second `ForAttributeWithMetadataName("LittleMonkeyGene.ApiContextAttribute`1", …)` and reads the context from the attribute's type argument, which may come from metadata. One generator helper, `ContextDeclarations`, tells every analyzer and the generator which context a type declares, in either form, and owns the one rule for which declarations get generated code (the "drop rule"): the generator and every analyzer that reads contexts use it, so they skip exactly the same declarations. The API class only declares; nothing creates it. When it implements `IConfigureApi<TContext>`, generated code calls `ApiConfiguration.Run<TContext, TApi>`. Generated code goes to the API class's namespace, with the names it has in 0.1.0. A new rule, LMG042, refuses two declarations of one context (in this compilation, or an API class for a context that carries `[ApiContext]` in its referenced assembly), `[ApiContext<T>]` on a record or on a `DbContext`, a non-public context or entity in the API-class form, and a generated class whose name another type already takes. LMG037 extends to an API class that configures another context, and to a context that still implements `IConfigureApi<itself>` while an API class declares it.
- **One model per context.** `ContextModel<TContext>` is a public generator-only type, like `EntityTable<TContext>`, that holds the `ApiModel`. `AddApiModel<TContext>` registers it with `TryAddSingleton`. `ApiModelBuilder.For<TContext>()` records the context type in the model, and `ContextModel<TContext>` refuses a model built for another context, or for none. Downstream of the five resolutions nothing changes: the model is carried by reference.
- **Tests.** A test helper, `AddTestModel<TContext>`, in `tests/LittleMonkeyGene.Testing`, replaces the hand-registered unkeyed `ApiModel` in 48 test files, and the shared `SalesModel` helper builds for `SalesContext`. The helper registers with `AddSingleton`, so the last registration wins, as a host that replaces a generated model expects. The migration runs in two commits, so that every commit is green: first the helper registers both forms and every test moves to it, then the resolutions switch and the unkeyed form goes.
- **Tiered projects.** `samples/LittleMonkeyGene.Samples.Tiered.Data` holds a context and its entities and references only EF Core. `samples/LittleMonkeyGene.Samples.Tiered.Api` declares `[ApiContext<InventoryContext>]` on `InventoryApi`. A new test project, `tests/LittleMonkeyGene.Tiered.Tests`, serves them through OData, GraphQL and the in-process API. All three set `IsPackable=false`, because CI packs, signs and publishes every packable project of the solution, and CI now checks that it packs exactly the three library packages.

**Tech Stack:** .NET 11, EF Core 11, Roslyn 5.12 incremental generator and analyzers (netstandard2.0), Hot Chocolate 16, Microsoft.OData.Core 9, xUnit v3 on Microsoft.Testing.Platform, AwesomeAssertions.

**Spec:** the vault note *Multiple Contexts Design* (`~/Library/Mobile Documents/iCloud~md~obsidian/Documents/little-monkey-gene-vault/Multiple Contexts Design.md`), sections 0, 1 and 5, and build order steps 1 and 2. GitHub issue #83 (`gh issue view 83 -R NocoreNL/little-monkey-gene`). "C" means `src/LittleMonkeyGene.Core/`, "G" `src/LittleMonkeyGene.Generators/`, "O" `src/LittleMonkeyGene.OData/`, "Q" `src/LittleMonkeyGene.GraphQL/`; "CT", "GT", "OT" and "QT" are the matching test projects under `tests/`. Line numbers were read at main 95299eb.

Facts the plan relies on, checked at 95299eb:
- **Generic attributes and `ForAttributeWithMetadataName` work on Roslyn 5.12.** A probe (a scratch generator against `Microsoft.CodeAnalysis.CSharp` 5.12.0) found `[ApiContext<Data.ShopContext>]` and `[ApiContextAttribute<Data.ShopContext>]` through the metadata name `LittleMonkeyGene.ApiContextAttribute`1`, with `Attributes[0].AttributeClass.TypeArguments[0]` resolving to the context in a referenced assembly (`Locations` all in metadata). The non-generic name `LittleMonkeyGene.ApiContextAttribute` does not match the generic attribute, and vice versa, so the two forms need two providers. The same result under `LanguageVersion.CSharp10` parse options: the generator still sees the attribute, while the compiler reports CS8936 ("Feature 'generic attributes' is not available in C# 10.0. Please use language version 11.0 or greater.").
- **LangVersion.** The repository sets `<LangVersion>latest</LangVersion>` (`Directory.Build.props`:3). A consumer on `net11.0` defaults to a C# version above 11, so the generic form compiles. A consumer that pins `LangVersion` below 11 can still use `[ApiContext]`; only the generic form needs C# 11. Core itself only declares the generic attribute, which compiles at any consumer version.
- **The model is resolved unkeyed in exactly five places:** C `InProcess/InProcessApiServiceCollectionExtensions.cs:36`, C `Validation/ContextBootstrap{TContext}.cs:74`, C `InProcess/ApiStartup.cs:37`, O `ODataServiceCollectionExtensions.cs:101`, Q `GraphQLApiServiceCollectionExtensions.cs:159`. It is registered in C `Model/ApiModelServiceCollectionExtensions.cs:33-57`, guarded by the internal `ApiModelOwner` (C `Model/ApiModelOwner.cs:8`).
- **The generated `BuildModel` starts with `new ApiModelBuilder()`** (G `Emitter.cs:219`), pinned byte for byte by GT `EmitterSnapshotTests.cs:229`. `Add{Base}Api` calls `AddApiModel<TContext>(services, static () => BuildModel())` (G `Emitter.cs:194`).
- **Contexts are found in three places in the generator:** the `contexts` provider (G `ApiGenerator.cs:27-32`), the `hasMarkedContext` provider that decides whether to emit the hooks listing (G `ApiGenerator.cs:95-103`), and `CoreTypes.IsApiContext` (G `CoreTypes.cs:47-48`), which `EntityHierarchy.Build` (G `EntityHierarchy.cs:100`), `ConfigureApiAnalyzer.CollectContext` (G `Analyzers/ConfigureApiAnalyzer.cs:68`), `HookClassAnalyzer.AnalyzeType` (G `Analyzers/HookClassAnalyzer.cs:95`), `RestierNameAnalyzer` (G `Analyzers/RestierNameAnalyzer.cs:37`), `CallerChainAnalyzer.AnalyzeInvocation` (G `Analyzers/CallerChainAnalyzer.cs:116-120`) and `ProjectWithoutContextAnalyzer` (G `Analyzers/ProjectWithoutContextAnalyzer.cs:38-44`) call.
- **`SymbolExtensions.ConfiguresApi`** (G `SymbolExtensions.cs:184-205`) accepts only `IConfigureApi<T>` where `T` is the implementing type itself. `ApiConfiguration.Run<TContext>` (C `Configuration/ApiConfiguration.cs:24-26`) is constrained `where TContext : DbContext, IConfigureApi<TContext>`.
- **`ContextReader.Read`** (G `ContextReader.cs:24-49`) reads entities, navigations and properties through symbols and `compilation.IsSymbolAccessibleWithin(…, compilation.Assembly)`, so it works on a context from metadata. The generated namespace and hint name come from `ContextModel.Namespace` (G `Emitter.cs:159-161`, `:266`; G `AdapterEmitter.cs:43`, `:85`, `:93`, `:104-110`; G `ApiGenerator.cs:82`).
- **The diagnostic catalogue test reads only `AnalyzerReleases.Shipped.md`** (GT `DiagnosticCatalogueTests.cs:23-28`, `:46-62`, embedded by GT `LittleMonkeyGene.Generators.Tests.csproj`) and requires every descriptor to be in it. `AnalyzerReleases.Unshipped.md` has an empty table. A rule added there fails `Every_shipped_rule_has_exactly_one_descriptor_and_every_descriptor_is_shipped` until the test reads both files.
- **The GraphQL schema name** is `typeof(TContext).Name` (Q `Execution/GraphQLService{TContext}.cs:64`), used at Q `GraphQLApiServiceCollectionExtensions.cs:141`, Q `GraphQLApiEndpointRouteBuilderExtensions.cs:63` and Q `Execution/GraphQLSchemaStartup{TContext}.cs:30`.
- **The OData EDM namespace** is `typeof(TContext).Namespace` (O `Http/ODataService.cs:84`), handed to `EdmModelFactory.Build` (O `Edm/EdmModelFactory.cs:72-82`; `Default` when null). The schema is built once per `ODataService<TContext>` (O `Http/ODataService.cs:24`, `:49`, `:72`) at host start by `ODataSchemaStartup<TContext>` (O `Http/ODataSchemaStartup.cs:22`). Options are per endpoint: `MapOData` builds and validates them (O `ODataEndpointRouteBuilderExtensions.cs:57-62`), and one context may be mapped twice with different options (OT `Http/SalesHost.cs:153-156`, the `odata2` endpoint). The OpenAPI cache is already per endpoint (O `Http/ODataRequestHandler.cs:41`, `:61-62`).
- **CI floor:** `.github/workflows/ci.yml:190-200` names a total of 3655 and sets `--minimum-expected-tests 3645`.
- **CI packs every packable project.** `.github/workflows/ci.yml:104` runs `dotnet pack -c Release --no-build -o artifacts/unsigned` on the solution; later jobs sign every `*.nupkg` there (`:406-407`) and push them to GitHub Packages and, on release, nuget.org (`:451`, `:656`, `:665`). Only the three libraries are checked (`:136-143`, `build/check-package.sh`). A class library is packable by default; both samples set `<IsPackable>false</IsPackable>` (`samples/LittleMonkeyGene.Samples.Shop/…Shop.csproj:5`, `samples/LittleMonkeyGene.Samples.Tenancy/…Tenancy.csproj:10`), as do all test projects. The Tenancy sample, a class library like the tiered pair, also sets `<IsAotCompatible>true</IsAotCompatible>` (`:11`), which turns on the trim and AOT analyzers for its generated code. `IncludeSymbols` (`Directory.Build.props:24-25`) applies to `src/` projects only, so `*.snupkg` files sit beside the three `*.nupkg`.
- **Internal members across assemblies.** A compilation imports the public and protected members of a referenced assembly, and also its internal members when that assembly grants `InternalsVisibleTo` to the compilation's assembly. A `protected` property whose type is internal is CS0053 in the data assembly, so a non-public entity type can only be seen from another assembly through `InternalsVisibleTo`. Without it, `[ApiContext<T>]` naming an internal context is CS0122.
- **Attribute type arguments are checked by the compiler.** `[ApiContext<string>]` is CS0311 (the `DbContext` constraint), and `[ApiContext<Missing>]` is CS0246, with `TypeArguments[0]` an `IErrorTypeSymbol` (`TypeKind.Error`). The generator still sees both attributes and must not read either as a context.
- **Records.** Both generator pipelines and `ProjectWithoutContextAnalyzer` read class declarations only (G `ApiGenerator.cs:29`, `:97`; G `Analyzers/ProjectWithoutContextAnalyzer.cs:38-39`, `IsRecord: false`). A record cannot derive from `DbContext` (CS8864), so `[ApiContext]` never meets one, but `[ApiContext<T>]` on a `record class` compiles and would be ignored without a word.
- **The test harness.** `GeneratorHarness` compiles every source as assembly `Sample` (GT `GeneratorHarness.cs:393-398`). `RunWithReferences` (`:151-152`) takes references; `RunOData` (`:179-180`) and `RunGraphQL` (`:193-205`) do not.
- **`ODataOptions`** is `public sealed class ODataOptions` (O `Http/ODataOptions.cs:9`), not `partial`; `Validate` is at `:215-232`. A `[GeneratedRegex]` member needs the class to be `partial`.
- **`IConfigureApi<TContext>`** documents its type parameter as "The database context itself." (C `Configuration/IConfigureApi.cs:10`).
- **The API reference names a page after a type's name without its arity.** DotNetDocs 2.0.1 (`docs/api/LittleMonkeyGene.Docs.docsproj`) writes one `api-reference/LittleMonkeyGene/{Name}.mdx` per name, so a generic and a non-generic type of one name share a page and one of them is lost: the generated `ApiConfiguration.mdx` holds only `ApiConfiguration<TContext>`, and the static `ApiConfiguration` has no page. Its SDK props (`~/.nuget/packages/dotnetdocs.sdk/2.0.1/Sdk/Sdk.props`) offer `NamespaceMode`, `MintlifyNavigationMode` and paths, and no file naming option. `.github/workflows/docs.yml:62` requires `ApiContextAttribute.mdx`, which `ApiContextAttribute<TContext>` would now compete for. The reference is generated, not committed (`.gitignore:9`).
- **Hosts that register a model themselves.** Besides `services.AddSingleton(new ApiModelBuilder()…)`, tests register a helper's result (`SalesModel.Build(…)`, CT `Sales/SalesModel.cs:16` builds with `new ApiModelBuilder()`), a local (`AddSingleton(model)`), or a call that spans lines; and three resolve the unkeyed model (`GetRequiredService<ApiModel>`). QT `Http/BootstrapTests.cs:42-45` replaces the generated model with `RemoveAll<ApiModel>()` and `AddSingleton(invalid)`. Every host that registers `SalesModel.Build(…)` serves `SalesContext`.

## Conflicts with the design

1. **A schema per context meets a namespace per endpoint.** The design puts `ODataOptions.Namespace` on the endpoint, and says `MapOData<TContext>` is "per context already". The EDM schema, though, is built once per context (`ODataService<TContext>`), and one context can be mapped at two prefixes with different options (OT `Http/SalesHost.cs:156`). So two endpoints of one context with different namespaces need two schemas. Task 8 keeps the design and builds one schema per distinct namespace in `ODataService<TContext>`, sharing the validated model and the entity sets.
2. **Non-public `DbSet` properties are invisible in the API-class form, unless the data assembly grants `InternalsVisibleTo` to the API assembly.** The design now says so. A compilation imports only public and protected members of a referenced assembly, plus internal ones when the assembly grants it `InternalsVisibleTo`; so an `internal` `DbSet` property of a context in another assembly is not seen and not exposed, unless that grant exists, and then it is exposed as in the attribute-on-context form. A `private` one is never seen. Task 2 pins both cases, and the XML docs of `ApiContextAttribute<TContext>` state the rule with the caveat; plan 3 documents it. LMG042 cannot name a set the generator never sees.
3. **More hand-registered models than the design counts.** The design names "about 32 test files". A search at 95299eb finds 48 that register an `ApiModel` themselves or resolve it unkeyed, plus the shared helper `Sales/SalesModel.cs` (listed in Task 5); hosts that register a helper's result, a local, or a call over several lines were not in the first count.
4. **A type argument that is not a `DbContext` gets no LMG042.** The design refuses `[ApiContext<T>]` "whose argument is not a `DbContext` (or does not resolve)". The compiler already does (CS0311, CS0246), so the generator only drops such a declaration and LMG042 adds nothing on top (plan's call: one error per fault). Likewise a non-public context of another assembly without `InternalsVisibleTo` is CS0122 and gets no LMG042. Task 4 pins the compiler errors and the absence of generated code.

## Global Constraints

- Branch `feature/multiple-contexts-1-declaration-and-model` from `main` at or after 95299eb. One pull request for this plan.
- Warnings are errors and StyleCop applies. Every new or changed `src` member has XML documentation, internal ones included. `dotnet build -c Release` ends with 0 warnings after every task.
- Public types that only generated code uses (`ContextModel<TContext>`, `ApiModelBuilder.For<TContext>`, `ApiConfiguration.Run<TContext, TApi>`) get `[EditorBrowsable(EditorBrowsableState.Never)]` and the remark used on `EntityTable<TContext>`: "For code the source generator writes; not a supported API, and it can change in any release. The generator ships with the library, so the code it writes always matches this version." `ApiContextAttribute<TContext>` and `ODataOptions.Namespace` are supported public API with full docs.
- `[ApiContext]` on the context is a first-class form and stays so: it is not marked `[Obsolete]`, and no doc calls it legacy.
- The generator must not need a Roslyn newer than 5.12 (`Directory.Packages.props`, `Microsoft.CodeAnalysis.CSharp` 5.12.0), and stays netstandard2.0.
- DI-agnostic: no keyed services, no `IKeyedServiceProvider`. Closed generics only. The Autofac tests (QT `Containers/AutofacTests.cs`) stay green.
- Settings go on per-endpoint or per-schema options, never on `builder.Services`.
- Tests use xUnit v3 and AwesomeAssertions, never `Assert`. Tests that belong together are grouped under a comment, never a `#region`. Messages are pinned with their exact text. Run one class with `dotnet test --project tests/<Project> --filter-class "*<ClassName>"`, everything with `dotnet test -c Release` from the repository root.
- New analyzer rules go in G `AnalyzerReleases.Unshipped.md`. The guides are plan 3's: this plan does not edit `docs/api/guides/` or `CHANGELOG.md`.
- The CI floor changes once, in Task 10, from the real full run: total − 10, and the comment above it names the total.
- Commit messages follow the repository's recent style (`feat(core): …`, `feat(generators): …`, `fix(graphql): …`, `test: …`) and end with the line `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. Never stage `.DS_Store`.

## Review Focus

1. **A one-context application changes nothing it can see.** The Shop sample's generated `ShopContextApi.g.cs` differs from 0.1.0 only in `BuildModel`'s first line (`ApiModelBuilder.For<…>()`). Names, namespace, accessibility, `$metadata` (EDM namespace `LittleMonkeyGene.Samples.Shop`) and the GraphQL schema's types and fields are unchanged. Pinned by the snapshot test (Task 6) and the existing OData and GraphQL suites. One thing does change: the Hot Chocolate schema *name* now includes the context's namespace (`ShopContext` → `LittleMonkeyGene__Samples__Shop__ShopContext`), so that same-named contexts in two namespaces get a schema each; a host that extended the schema or resolved its executor by name must use the new name. Plan 3 lists it in the CHANGELOG as breaking.
2. **Two declarations never both generate.** A context with `[ApiContext]` and an API class naming it (in one compilation, or with the context's `[ApiContext]` in a referenced assembly), or two API classes for one context, gets LMG042 at each declaration in this compilation and no generated code at all, so the compiler reports no CS0101 or CS0111 noise on top. Generation is pinned in Task 2, the diagnostics in Task 4.
3. **A model built for the wrong context fails at startup, not on a request.** `ContextModel<TContext>` throws from its constructor, which runs when a hosted service or `Validate{Base}Api()` first resolves it. Pinned in Task 6 with the exact message.
4. **Analyzers see the API-class form as a marked context everywhere they look.** LMG034 must not fire for an internal hook in the API project; LMG001 must not fire for a hook on an entity of a context declared by an API class; the API project must not emit a `LittleMonkeyGeneHooks` listing. Pinned in Tasks 2 and 3.
5. **Two endpoints of one context, two namespaces.** `$metadata` of each names its own namespace; the model is validated once and the startup warnings are logged once. Pinned in Task 8.
6. **The generator and the analyzers skip the same declarations.** `ContextDeclarations` holds the drop rule; `ContextReader`, the generator's merge and `EntityHierarchy` all use it. A dropped declaration (declared twice, on a record or a `DbContext`, a type argument that is no context, not public, a name clash, generic, not nameable) never feeds LMG001, LMG033 or any other per-context rule. Pinned in Tasks 2 to 4.
7. **Nothing new is packed or published.** The tiered projects set `IsPackable=false`, and CI fails when `artifacts/unsigned` holds any `*.nupkg` other than the three libraries'. Task 10.

## File Structure

| File | Change | Responsibility after this plan |
|---|---|---|
| C `ApiContextAttribute.cs` | Modify | Both attribute forms: `ApiContextAttribute` and `ApiContextAttribute<TContext>` |
| C `Configuration/ApiConfiguration.cs` | Modify | Gains `Run<TContext, TApi>` |
| C `Configuration/IConfigureApi.cs` | Modify | Docs: implemented by the context or by its API class |
| C `Model/ContextModel{TContext}.cs` | Create | Holds the `ApiModel` of one context; refuses another context's model |
| C `Model/ApiModel.cs`, `Model/ApiModelBuilder.cs` | Modify | The model records `ContextType`; `ApiModelBuilder.For<TContext>()` |
| C `Model/ApiModelServiceCollectionExtensions.cs` | Modify | Registers `ContextModel<TContext>`; no refusal |
| C `Model/ApiModelOwner.cs` | Delete | — |
| C `InProcess/InProcessApiServiceCollectionExtensions.cs`, `InProcess/ApiStartup.cs`, `Validation/ContextBootstrap{TContext}.cs` | Modify | Resolve `ContextModel<TContext>` |
| C `GeneratedNames.cs` | Modify | Gains `Qualified(Type)` for the GraphQL schema name |
| O `ODataServiceCollectionExtensions.cs`, `Http/ODataService.cs`, `Http/ODataOptions.cs` (becomes `partial`), `Http/ODataRequestHandler.cs`, `ODataEndpointRouteBuilderExtensions.cs` | Modify | `ContextModel<TContext>`; a schema per EDM namespace; `ODataOptions.Namespace` and its validation |
| Q `GraphQLApiServiceCollectionExtensions.cs`, `Execution/GraphQLService{TContext}.cs` | Modify | `ContextModel<TContext>`; schema name from `GeneratedNames.Qualified` |
| G `KnownNames.cs` | Modify | `ApiContextAttributeOfT = "LittleMonkeyGene.ApiContextAttribute`1"` |
| G `ContextDeclarations.cs` | Create | Which context a type declares, in either form; the declarations of a compilation; the drop rule (which declarations get generated code) |
| G `ApiGenerator.cs`, `ContextReader.cs`, `Models/ContextModel.cs`, `Models/AdapterContextModel.cs`, `Emitter.cs`, `SymbolExtensions.cs`, `CoreTypes.cs`, `EntityHierarchy.cs` | Modify | Both forms; the declaration's namespace; `IConfigureApi` on the API class |
| G `Analyzers/ContextDeclarationAnalyzer.cs` | Create | LMG042 |
| G `Analyzers/ConfigureApiAnalyzer.cs`, `HookClassAnalyzer.cs`, `RestierNameAnalyzer.cs`, `CallerChainAnalyzer.cs`, `ProjectWithoutContextAnalyzer.cs`, `DiagnosticDescriptors.cs`, `AnalyzerReleases.Unshipped.md` | Modify | The API-class form; LMG037 extended; LMG042 |
| `tests/LittleMonkeyGene.Testing/TestModelServiceCollectionExtensions.cs` | Create | `AddTestModel<TContext>` |
| GT `GeneratorHarness.cs` | Modify | `RunWithBothAdaptersAndReferences` |
| 48 test files and CT `Sales/SalesModel.cs` (Task 5) | Modify | Use `AddTestModel<TContext>`; `SalesModel` builds for `SalesContext` |
| `samples/LittleMonkeyGene.Samples.Tiered.Data/`, `samples/LittleMonkeyGene.Samples.Tiered.Api/`, `tests/LittleMonkeyGene.Tiered.Tests/` | Create | The tiered form, served and tested; none packable |
| `LittleMonkeyGene.slnx`, `.github/workflows/ci.yml` | Modify | The three new projects; the test total; the check that exactly the three library packages are packed |

---

### Task 1: `ApiContextAttribute<TContext>` and `ApiConfiguration.Run<TContext, TApi>` (Core)

**Files:**
- Modify: C `ApiContextAttribute.cs` (whole file, 7 lines), C `Configuration/ApiConfiguration.cs:16-27`, C `Configuration/IConfigureApi.cs:5-10` (docs only).
- Test: CT `ApiContextAttributeTests.cs` (new), CT `ConfiguredApiTests.cs` (one new test beside the existing `Run` tests; find them with `grep -n "ApiConfiguration.Run" tests/LittleMonkeyGene.Core.Tests/ConfiguredApiTests.cs`).

**Interfaces:**
- `public sealed class ApiContextAttribute<TContext> : Attribute where TContext : DbContext;` with `[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]`. Declared in the same file as `ApiContextAttribute` (StyleCop SA1402 allows a generic and a non-generic type of one name in one file only with a suppression; if SA1402 or SA1649 objects, put it in C `ApiContextAttribute{TContext}.cs`, the repository's convention for generic file names).
- XML doc of `ApiContextAttribute`: "Marks a database context whose entity sets are exposed through the API and for which hook wiring is generated. Put it on the context itself; to declare the API without touching the assembly of the context, use `ApiContextAttribute{TContext}` on a class of your own instead. A context is declared once, in one of the two forms." No word of preference between the forms.
- XML doc of `ApiContextAttribute<TContext>`: declares `TContext` from a class of the API project, the "API class", which may be `static` and is never created, and which is a class, not a record; it may implement `IConfigureApi<TContext>`, and then the context must not (LMG037); the generated classes keep the names they have with `[ApiContext]` on the context (`{Context}Api`, `Add{Context}Api`, …) and go to the API class's namespace; the context and the entity types of its `DbSet` properties must be `public`; a non-public `DbSet` property of a context in another assembly is not seen and not exposed, unless the data assembly grants `InternalsVisibleTo` to the API assembly; needs C# 11 or later.
- **Both pages stand alone.** DotNetDocs writes one reference page per type name, so only one of the two attributes gets `ApiContextAttribute.mdx` (Facts). Each type's `<remarks>` therefore describes both forms in two short paragraphs, "On the context" and "On an API class", with a `<see cref>` to the other type, so that whichever page survives documents both (plan's call; Task 10 checks the page).
- XML doc of `IConfigureApi<TContext>`: the summary gains "Implement it on the context marked `[ApiContext]`, or on the API class that declares the context with `ApiContextAttribute{TContext}`; only that one is called." The type parameter becomes "The database context whose API surface this shapes."
- `public static void Run<TContext, TApi>(ApiConfigurationRecord record) where TContext : DbContext where TApi : IConfigureApi<TContext> => TApi.ConfigureApi(new ApiConfiguration<TContext>(record));`, `[EditorBrowsable(Never)]`, documented as the counterpart of `Run<TContext>` for an API class.

- [x] **Step 1: Failing tests.**
  - CT `ApiContextAttributeTests`:
    - `The_generic_form_takes_one_class_and_is_not_inherited`: `typeof(ApiContextAttribute<>).GetCustomAttribute<AttributeUsageAttribute>()` has `ValidOn == AttributeTargets.Class`, `Inherited == false`, `AllowMultiple == false`.
    - `The_generic_form_takes_a_DbContext_only`: `typeof(ApiContextAttribute<>).GetGenericArguments()[0].GetGenericParameterConstraints()` equals `[typeof(DbContext)]`.
    - `The_attribute_on_the_context_is_not_obsolete`: neither `typeof(ApiContextAttribute)` nor `typeof(ApiContextAttribute<>)` carries `ObsoleteAttribute`. This pins the owner's decision to keep both forms.
  - CT `ConfiguredApiTests`: `Run_with_an_api_class_calls_its_ConfigureApi`. A private nested `sealed class SalesApi : IConfigureApi<SalesContext>` hides one set, using the same `Hide` call as the test's existing configured context. `ApiConfiguration.Run<SalesContext, SalesApi>(record)` fills the record with that set, exactly as `Run<TContext>` does for the context.
  - Run: `dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*ApiContextAttributeTests"`, then `--filter-class "*ConfiguredApiTests"`. Expect a build failure (the types do not exist).
- [x] **Step 2: Implement** both members and the three doc changes as specified. Build: `dotnet build -c Release`. Expect 0 warnings.
- [x] **Step 3: Run** both classes. Expect PASS.
- [x] **Step 4: Commit** `feat(core): ApiContextAttribute<TContext> for an API class, and ApiConfiguration.Run for it (#83)`.

### Task 2: The generator finds and wires the API-class form

**Files:**
- Create: G `ContextDeclarations.cs`.
- Modify:
  - G `KnownNames.cs:11` (add `ApiContextAttributeOfT`).
  - G `CoreTypes.cs:42-48`: `IsApiContext` keeps its meaning (the non-generic attribute on the type, read from source or metadata). Callers that mean "declares a context" move to `ContextDeclarations` in Task 3.
  - G `Models/ContextModel.cs`: new members (below).
  - G `ContextReader.cs:24-49`: a `declaration` parameter; returns null for a declaration the drop rule refuses.
  - G `SymbolExtensions.cs:184-205`: `ConfiguresApi(this INamedTypeSymbol type, INamedTypeSymbol context, out IMethodSymbol? implementation)`, with the current one-argument overload calling it with `context: type`.
  - G `ApiGenerator.cs:27-32` (the second provider and the merge), `:76-83` (unchanged shape), `:95-103` (`hasMarkedContext` counts both forms).
  - G `Emitter.cs:230-235` (the `Run` call).
  - G `Models/AdapterContextModel.cs:21-22` (`Of` takes the declaration's namespace and accessibility, which `ContextModel` now carries).
  - GT `GeneratorHarness.cs`: after `RunWithBothAdapters` (`:208-213`), `internal static GeneratorRun RunWithBothAdaptersAndReferences(IEnumerable<MetadataReference> references, params string[] sources) => Run([new ApiGenerator()], null, Compile(sources).AddReferences(MetadataReference.CreateFromFile(ODataAssembly), MetadataReference.CreateFromFile(GraphQLAssembly)).AddReferences(references));`, documented like its neighbours. `RunOData` and `RunGraphQL` stay as they are.
- Test: GT `ApiGeneratorTests.cs` (a new group of tests after the existing multi-context ones, under the comment `// The API-class form`), GT `HooksAttributeTests.cs` (one test), GT `ODataGeneratorTests.cs` (one test, covering both adapters).

**Interfaces:**
- `internal static class ContextDeclarations`:
  - `internal static INamedTypeSymbol? DeclaredContext(INamedTypeSymbol type)`: the type itself when it carries `[ApiContext]`; the type argument when it carries `[ApiContext<T>]` and `T` is an `INamedTypeSymbol` whose `TypeKind` is not `Error`; otherwise null. When a type carries both, the generic form wins here and the drop rule refuses it. Attributes are matched by `AttributeClass.OriginalDefinition` in the core namespace with the names `ApiContextAttribute` and arity 0 or 1, through `CoreTypes.IsCore`.
  - `internal static bool IsDeclaration(INamedTypeSymbol type)`: a class or a record class that carries either attribute and is not open generic, whatever its faults. This is "the project has a declaration" for the hooks listing, LMG018, LMG030 and LMG034: a broken declaration still makes the project a context project, as a generic `[ApiContext]` context does today.
  - `internal static DeclarationFault Fault(INamedTypeSymbol declaration, Compilation compilation)`: the per-declaration part of the drop rule, as an internal enum, in this order: `BothForms` (the class carries `[ApiContext]` and `[ApiContext<T>]`); `NoContext` (`[ApiContext<T>]` whose argument is an error type or does not derive from `DbContext`, through `SymbolExtensions.DerivesFrom(KnownNames.DbContext)`; the compiler reports CS0246 or CS0311); `Record` (`[ApiContext<T>]` on a record class); `IsDbContext` (`[ApiContext<T>]` on a class that derives from `DbContext`); `Generic` and `NotNameable` (the declaration, and in the first form the context, fails `ModelReader.GetsGeneratedCode` or `Wiring.CanName`; LMG011 and LMG019); `DeclaredInReference` (the API-class form names a context of another assembly that carries `[ApiContext]` there, `CoreTypes.IsApiContext(context)` on the metadata symbol); `ContextNotPublic` and `EntityNotPublic` (the API-class form names a context of another assembly that is not public everywhere, or one of whose exposed entity types is not; for a context the API assembly cannot access at all the compiler reports CS0122); `None`.
  - `internal static string ContextKey(INamedTypeSymbol context)` => `context.FullName()`, and `internal static ImmutableArray<string> GeneratedNames(INamedTypeSymbol declaration, INamedTypeSymbol context)`: the fully qualified names of `{Base}Api`, `{Base}OData` and `{Base}GraphQL` in the declaration's namespace. The generator's merge and `Generated` compare these same strings.
  - `internal static ImmutableArray<(INamedTypeSymbol Declaration, INamedTypeSymbol Context)> For(Compilation compilation)`: every declaration in `SourceTypes.All(compilation)` with its context, faults included.
  - `internal static ImmutableArray<(INamedTypeSymbol Declaration, INamedTypeSymbol Context)> Generated(Compilation compilation)`: those of `For` that get generated code: `Fault == None`, the only declaration of their `ContextKey`, and none of whose `GeneratedNames` equals another declaration's or the declaration's own fully qualified name. Cached per compilation in a `ConditionalWeakTable`, as `EntityHierarchy` is. Its doc says it is the analyzers' copy of the generator's merge, so the two must change together.
- `ContextModel` (G `Models/ContextModel.cs`) gains, keeping positional order for the existing ones:
  - `string? DeclaredBy`: the fully qualified name of the API class, or null for `[ApiContext]` on the context;
  - `string? ConfiguredBy`: the fully qualified name of the type whose `ConfigureApi` the model calls (the context, or the API class), or null. It replaces `bool ConfiguresApi`; `Emitter.AppendTail` writes `Run<{Type}>` when `ConfiguredBy == Type` and `Run<{Type}, {ConfiguredBy}>` otherwise.
  - `Namespace` keeps its name but now means "the namespace of the generated code": the context's namespace for `[ApiContext]`, the API class's for `[ApiContext<T>]`. Its doc says so.
  - `IsPublic` becomes "the generated classes are public": the context is public everywhere and, in the API-class form, so is the API class (plan's call).
- `ContextReader.Read(INamedTypeSymbol context, INamedTypeSymbol declaration, Compilation compilation)`: returns null when `ContextDeclarations.Fault(declaration, compilation) != None`. A `static` API class is fine. `GeneratedBaseName` stays the context's.
- `ApiGenerator.Initialize`:
  - `var onContext = ForAttributeWithMetadataName(KnownNames.ApiContextAttribute, node is ClassDeclarationSyntax, (a, _) => Declared(a.TargetSymbol, a.TargetSymbol))`.
  - `var onApiClass = ForAttributeWithMetadataName(KnownNames.ApiContextAttributeOfT, node is ClassDeclarationSyntax or RecordDeclarationSyntax, (a, _) => a.Attributes[0].AttributeClass?.TypeArguments[0] is INamedTypeSymbol { TypeKind: not TypeKind.Error } context ? Declared(context, a.TargetSymbol) : null)`. Records are read so that they reach the drop rule and LMG042; they never yield a model.
  - Both yield a small equatable record, `Declared(string ContextKey, EquatableArray<string> GeneratedNames, string DeclarationName, ContextModel? Model)`, with no symbols or locations, so that the merge can count declarations per context and stay cached. `Model` is null for a declaration with a fault.
  - `contexts = onContext.Collect().Combine(onApiClass.Collect()).SelectMany(…)`: group by `ContextKey`; keep a group of exactly one whose `Model` is not null; then drop every declaration one of whose `GeneratedNames` equals another kept declaration's, or its own `DeclarationName`. This is the same rule as `ContextDeclarations.Generated`, on the same strings (plan's call: one rule decides what is generated, and LMG042 and the analyzers mirror it).
  - The rest of the pipeline consumes `contexts` unchanged. `AdapterContextModelStep` keeps its tracking name.
  - `hasMarkedContext` (`:95-103`) becomes the union of both providers (the generic one with the record predicate too), with `!IsOpenGeneric()` checked on the declaration, so an API project lists nothing, as `ContextDeclarations.IsDeclaration` says.

- [x] **Step 1: Failing generator tests** (GT `ApiGeneratorTests`, the new group). Each builds the data model with `BuildLibrary("Data", generate: false, [], DataSource)`; `DataSource` declares `namespace Contoso.Data { public class Item { public int Id { get; set; } public string Name { get; set; } = ""; } public class Warehouse { … List<Item> Items … } public class InventoryContext : DbContext { public DbSet<Item> Items => Set<Item>(); public DbSet<Warehouse> Warehouses => Set<Warehouse>(); internal DbSet<Secret> Secrets => Set<Secret>(); } public class Secret { public int Id { get; set; } } }`. Then `RunWithReferences([library.Reference], ApiSource)`:
  - `An_api_class_declares_a_context_of_another_assembly`: `ApiSource` is `namespace Contoso.Api { [ApiContext<Contoso.Data.InventoryContext>] public static class InventoryApi { } }`. Exactly one generated `*Api.g.cs`, with hint name `Contoso.Api.InventoryContextApi.g.cs`. It contains `namespace Contoso.Api`, `public static partial class InventoryContextApi`, `AddInventoryContextApi(this`, `ValidateInventoryContextApi(this`, `builder.Sets(Sets());`, and set entries for `Items` and `Warehouses`. The output compilation has no errors.
  - `A_non_public_DbSet_of_a_context_in_another_assembly_is_not_exposed`: the same run has no `Secrets` entry. The test's comment cites the metadata import rule.
  - `An_internal_DbSet_is_exposed_when_the_data_assembly_grants_InternalsVisibleTo`: `DataSource` plus `[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Sample")]` (the harness compiles the API project as `Sample`, GT `GeneratorHarness.cs:394-395`). The generated file has a `Secrets` entry and the output compilation has no errors.
  - `The_names_do_not_change_when_the_attribute_moves`: the same context declared in-source with `[ApiContext]` (in namespace `Contoso.Data`) and in the API-class form produce `BuildModel` bodies that are identical after removing the namespace line; the class name and the three method names are the same.
  - `An_api_class_that_configures_the_api_is_called`: `ApiSource` is a `public sealed class InventoryApi : IConfigureApi<Contoso.Data.InventoryContext>` whose `ConfigureApi` hides `Warehouses`. The generated `BuildModel` contains `builder.Configure(static record => global::LittleMonkeyGene.ApiConfiguration.Run<global::Contoso.Data.InventoryContext, global::Contoso.Api.InventoryApi>(record));`. Loading the output (`GeneratorHarness.Load(run, library)`) and invoking `BuildModel` gives a model without the `Warehouses` set.
  - `An_internal_api_class_makes_the_generated_classes_internal`: `internal static class InventoryApi` gives `internal static partial class InventoryContextApi`.
  - `A_context_declared_in_source_by_an_api_class_works_too`: context and API class in the same compilation, in namespaces `Shop.Data` and `Shop.Api`; the generated class is in `Shop.Api`.
  - `A_hook_in_the_api_project_is_wired_for_the_declared_context`: an `internal sealed class ItemCheck : IValidate<Contoso.Data.Item>` in the API source; `EntityBlock(generated, "Items")` contains `.Validate<global::Contoso.Api.ItemCheck>()`.
  - Generation is suppressed, each asserting no `*Api.g.cs` for the affected context while an unaffected third context in the same compilation (`Other.Data.ThirdContext` with `[ApiContext]`) still gets its file:
    - `A_context_declared_twice_gets_no_generated_code`: `[ApiContext]` on an in-source `ShopContext` plus `[ApiContext<ShopContext>] public static class ShopApi`; and, as a second case, two API classes for one context.
    - `A_context_with_ApiContext_in_its_own_assembly_gets_no_code_from_an_api_class`: the data library (built with `generate: true` and a reference to Core) marks `InventoryContext` with `[ApiContext]`; `[ApiContext<Contoso.Data.InventoryContext>] public static class InventoryApi` in the API source generates nothing.
    - `A_name_clash_gets_no_generated_code`: `[ApiContext<ShopContext>] public static class ShopContextApi` in the context's namespace; `[ApiContext<ShopContext>] public static class ShopContextOData` likewise; two contexts named `ShopContext` in `A` and `B` declared by API classes in one namespace `Api`.
    - `An_api_class_that_is_a_record_gets_no_generated_code`: `[ApiContext<Contoso.Data.InventoryContext>] public sealed record InventoryApi;`.
    - `An_api_class_on_a_context_gets_no_generated_code`: `[ApiContext<ShopContext>]` on `ShopContext` itself.
    - `An_api_class_naming_no_context_gets_no_generated_code` (theory): `[ApiContext<string>]` and `[ApiContext<Missing>]`; the output compilation reports CS0311 and CS0246 respectively (asserted by id), the generator throws nothing and writes no `*Api.g.cs`.
- [x] **Step 2: Failing listing and adapter tests.**
  - GT `HooksAttributeTests`: `A_project_with_an_api_class_lists_nothing`: the API source above plus a public hook; no `LittleMonkeyGeneHooks` attribute source is generated (`HooksAttributeEmitter.HintName` absent). A second case with the record API class: nothing listed either.
  - GT `ODataGeneratorTests`: `The_adapter_registrations_of_an_api_class_are_in_its_namespace`: `RunWithBothAdaptersAndReferences([library.Reference], ApiSource)` gives `Contoso.Api.InventoryContextOData.g.cs` whose body calls `global::Contoso.Api.InventoryContextApi.AddInventoryContextApi(services)`, and `Contoso.Api.InventoryContextGraphQL.g.cs` with the same call.
  - Run: `dotnet test --project tests/LittleMonkeyGene.Generators.Tests --filter-class "*ApiGeneratorTests"` and the two other classes. Expect FAIL: no output for the generic form.
- [x] **Step 3: Implement** as in Interfaces. Keep `ContextReader.Read`'s single-pass reading; pass the declaration only for the namespace, `IsPublic`, `DeclaredBy`, `ConfiguredBy` and the drop rule. `ConfiguredBy` is the declaration when `declaration.ConfiguresApi(context, out _)`, else the context when `context.ConfiguresApi(out _)` and the declaration is the context, else null (a context that still implements `IConfigureApi<itself>` under an API class is not called: LMG037, Task 3).
- [x] **Step 4: Run** the three classes, then the whole Generators project: `dotnet test --project tests/LittleMonkeyGene.Generators.Tests`. Expect PASS, `EmitterSnapshotTests` included (the snapshot changes only in Task 6). The existing multi-context generator tests (`ApiGeneratorTests` around lines 521, 804, 1155 and 1245; `OperationGeneratorTests`, the ShopContext/ZooContext split) stay green.
- [x] **Step 5: Commit** `feat(generators): [ApiContext<TContext>] on an API class declares a context of another assembly (#83)`.

### Task 3: The analyzers see the API-class form

**Files:**
- Modify:
  - G `EntityHierarchy.cs:93-118`: `Build` takes its contexts from `ContextDeclarations.Generated(compilation)`, so entities of a context declared by an API class count for LMG001, LMG009, LMG025, LMG028, LMG036 and LMG038, and a dropped declaration counts for none.
  - G `Analyzers/ProjectWithoutContextAnalyzer.cs:38-44`: `hasMarkedContext` is set for a type that `ContextDeclarations.IsDeclaration` (class or record class), replacing the `IsRecord: false` and `IsApiContext` test. The comment says why a record counts: it is a declaration LMG042 refuses, and a second warning on every internal hook would only add noise.
  - G `Analyzers/CallerChainAnalyzer.cs:114-121`: `reachedApi` holds when `ContextDeclarations.Generated(context.Compilation).Any(d => SymbolEqualityComparer.Default.Equals(d.Context, marked))`, in place of "same assembly and `IsApiContext`". The comment says that the context may live in another assembly when an API class declares it.
  - G `Analyzers/ConfigureApiAnalyzer.cs:64-88` (`CollectContext`) and `:125-131` (`ReportNavigations`): collect `(Declaration, Context)` pairs from `ContextDeclarations.Generated`; LMG033 reads `ConfigureApi` from `ConfiguredBy` (the declaration if it implements `IConfigureApi<Context>`, else the context in the first form) and reports at `Declaration.Locations[0]`. LMG037 (below).
  - G `Analyzers/RestierNameAnalyzer.cs:33-40`: LMG008 also reports a convention method on an API class (`ContextDeclarations.IsDeclaration(method.ContainingType)`), the place a RESTier API class's methods would move to (plan's call).
  - G `Analyzers/HookClassAnalyzer.cs:95-106`: LMG011 and LMG019 also apply to an API class (generic, or not nameable), with the attribute the class carries in the message (below).
  - G `Analyzers/DiagnosticDescriptors.cs`: the messages of LMG011 (`:93-99`), LMG018 (`:149-156`), LMG019 (`:158-164`), LMG030 (`:248-254`), LMG034 (`:282-289`) and LMG037 (`:313-320`), and LMG037's description (`:354-356`).
- Test: GT `AnalyzerTests.cs`, GT `ReferencedHooksTests.cs`.

**Interfaces:**
- **LMG037, extended.** Title unchanged ("ConfigureApi implemented for another context"); the release file's row does not change. The message format becomes `"{0}"`, worded by a new `DiagnosticDescriptors.ConfigureApiFault(…)` beside `DbContextAdvice`, with two texts:
  - A declaration that implements `IConfigureApi<X>` with `X` not the declared context, reported at the declaration for every such `X`: `"'{declaration}' declares the API of '{context}' but implements IConfigureApi<{X}>; implement IConfigureApi<{context}> so its ConfigureApi applies"`. For `[ApiContext]` on the context, `{declaration}` and `{context}` are both the context's name, so the 0.1.0 text "'ShopContext' is marked [ApiContext] but implements IConfigureApi<Base>; implement IConfigureApi<ShopContext> so its ConfigureApi applies" changes (plan's call: one wording for both forms; the message text is not part of the release file; the existing LMG037 tests are updated to it).
  - In the API-class form, a context that implements `IConfigureApi<itself>` (read from `AllInterfaces` of the context symbol, from source or metadata), reported at the API class, also when the API class implements its own: `"'{context}' implements IConfigureApi<{context}>, but '{declaration}' declares its API, so that ConfigureApi is not called and what it hides would be exposed; implement IConfigureApi<{context}> on '{declaration}' and remove it from '{context}'"`.
  - Only declarations in `ContextDeclarations.Generated` are checked; a dropped one gets LMG042 (or LMG011, LMG019) only.
  - The description gains: "In the API-class form, the API class must implement it for the context its attribute names, and the context must not implement it for itself: only the API class's is called."
- **LMG011 and LMG019** keep their titles; their messages take the attribute as a second argument, so that the 0.1.0 text is unchanged for the first form: `"'{0}' is marked with {1} but is generic; no API wiring is generated for it"` and `"'{0}' is marked with {1} but is private, protected or file-local, or nested in such a type; no API wiring is generated for it"`, where `{1}` is `[ApiContext]` or `[ApiContext<InventoryContext>]` (the context's simple name).
- **LMG018, LMG030 and LMG034** keep their titles; "a project without a marked context" becomes "a project that declares no context", because an API project declares a context it does not contain:
  - LMG018: `"'{0}' is in a project that declares no context but is a caller context for '{1}', which is not public; the context's project cannot register it"`.
  - LMG030: `"'{0}' is not registered: this project declares no context, with [ApiContext] or [ApiContext<TContext>]; move it to the project that declares one"`.
  - LMG034: `"'{0}' is in a project that declares no context but is not public, has no public constructor, or names a type that is not public; the context's project cannot register it"`.
  - LMG001 and LMG025 keep "marked context" in their texts (plan's call: plan 3's analyzer guide says that a marked context means a context declared in either form; rewording them would churn many pinned tests for no gain in meaning).

- [x] **Step 1: Failing analyzer tests** (GT `AnalyzerTests`, with `AnalyzeWithReferences([library.Reference], …)` and the Task 2 data library):
  - `An_internal_hook_in_a_project_with_an_api_class_gets_no_LMG034` (with `internal sealed class ItemCheck : IValidate<Contoso.Data.Item>`): no LMG034.
  - `An_internal_hook_in_a_project_with_a_record_api_class_gets_LMG042_only`: the record declaration of Task 2 plus the internal hook: LMG042, and no LMG034, LMG001 or LMG030.
  - `A_hook_on_an_entity_of_a_context_declared_by_an_api_class_gets_no_LMG001`.
  - `A_hook_on_a_type_that_is_no_entity_of_it_still_gets_LMG001` (`IValidate<string>`): the message, exact.
  - `A_hook_for_a_context_declared_twice_is_not_compared_with_it`: the double declaration of Task 2 and `IValidate<Contoso.Data.Item>`: no LMG001 for the hook (the hierarchy has no context), only LMG042.
  - `An_api_class_configuring_another_context_gets_LMG037`: `[ApiContext<InventoryContext>] public sealed class InventoryApi : IConfigureApi<OtherContext>` gives exactly `"'InventoryApi' declares the API of 'InventoryContext' but implements IConfigureApi<OtherContext>; implement IConfigureApi<InventoryContext> so its ConfigureApi applies"`.
  - `A_context_still_configuring_itself_under_an_api_class_gets_LMG037` (theory over two placements): the context implements `IConfigureApi<InventoryContext>` (a) in a referenced data library built with a reference to Core and `generate: false`, (b) in the same compilation; `[ApiContext<InventoryContext>] public static class InventoryApi` gets exactly `"'InventoryContext' implements IConfigureApi<InventoryContext>, but 'InventoryApi' declares its API, so that ConfigureApi is not called and what it hides would be exposed; implement IConfigureApi<InventoryContext> on 'InventoryApi' and remove it from 'InventoryContext'"`, at `InventoryApi`. A third case where `InventoryApi` also implements `IConfigureApi<InventoryContext>` gets the same diagnostic.
  - `LMG033_reads_ConfigureApi_of_the_api_class`: a navigation to a type without a set, hidden in the API class's `ConfigureApi`, gives no LMG033; without the `Hide`, LMG033 at the API class.
  - `A_generic_api_class_gets_LMG011` and `A_private_nested_api_class_gets_LMG019`: `"'InventoryApi' is marked with [ApiContext<InventoryContext>] but is generic; no API wiring is generated for it"` and the LMG019 counterpart, exact.
  - `A_convention_method_on_an_api_class_gets_LMG008`.
  - `A_caller_chain_against_a_context_declared_by_an_api_class_gets_LMG017`: a required caller context class in the API project and `api.For(user).Query<Item>().ToListAsync()` without the value gives LMG017.
  - Update the existing LMG037, LMG018, LMG030 and LMG034 rows to the new messages (find them with `grep -n "ConfigureApiForAnotherContext\|LMG037\|LMG018\|LMG030\|LMG034\|without a marked context\|is marked \[ApiContext\] but" tests/LittleMonkeyGene.Generators.Tests/*.cs`). The LMG011 and LMG019 rows keep their text.
  - Run: `dotnet test --project tests/LittleMonkeyGene.Generators.Tests --filter-class "*AnalyzerTests"`. Expect FAIL.
- [x] **Step 2: Implement** the changes listed under Files. In `EntityHierarchy`, keep the cache and the tuple shape of `Contexts` (plan 2 replaces it).
- [x] **Step 3: Run** `AnalyzerTests`, `ReferencedHooksTests`, `EntityHierarchyTests`, then the whole project. Expect PASS.
- [x] **Step 4: Commit** `feat(generators): the analyzers read a context declared by an API class; LMG037 covers the API class (#83)`.

### Task 4: LMG042, and the catalogue reads the unshipped release

**Files:**
- Create: G `Analyzers/ContextDeclarationAnalyzer.cs`.
- Modify: G `Analyzers/DiagnosticDescriptors.cs` (new descriptor after LMG039, `:334-341`), G `AnalyzerReleases.Unshipped.md`, GT `LittleMonkeyGene.Generators.Tests.csproj` (embed the unshipped file), GT `DiagnosticCatalogueTests.cs:23-62`.
- Test: GT `AnalyzerTests.cs` (a new group of tests under the comment `// LMG042`). Generation is already pinned by Task 2.

**Interfaces:**
- **LMG042**, Error, category `LittleMonkeyGene`, title `Context declared twice, or not public to an API class`, message format `"{0}"`, worded by `DiagnosticDescriptors.DeclarationFault(…)` as `DbContextAdvice` words LMG007. `customTags: WellKnownDiagnosticTags.CompilationEnd` (the duplicate check needs the whole compilation). It reports exactly the faults of `ContextDeclarations` that no other diagnostic covers (`Generic` and `NotNameable` are LMG011 and LMG019; `NoContext` is CS0311 or CS0246; an inaccessible context is CS0122). The cases and their exact messages:
  - Two declarations of one context in this compilation, reported at each: `"'{context}' is declared more than once: by {declarations}; declare a context once, with [ApiContext] on the context or [ApiContext<{context}>] on one class"`, where `{declarations}` lists `'Name'` of each declaring class in full-name order, joined by `, `.
  - A class that carries both `[ApiContext]` and `[ApiContext<T>]` (`BothForms`): the same message (the class declares twice).
  - `DeclaredInReference`, at the API class: `"'{context}' is marked [ApiContext] in assembly '{assembly}', which declares it there; remove [ApiContext<{context}>] from '{class}', or [ApiContext] from the context"`.
  - `Record`: `"'{class}' is a record; declare the context with [ApiContext<{context}>] on a class"`.
  - `IsDbContext`: `"'{class}' is a database context; put [ApiContext] on it, or [ApiContext<{T}>] on a class that is not a context"` (plan's call: a context as its own API class is the first form written the long way, and it would make "the API class's namespace" ambiguous).
  - `ContextNotPublic` (reachable only through `InternalsVisibleTo`): `"'{context}' in assembly '{assembly}' is not public; a context declared by an API class in another assembly must be public, as must its entity types; make it public, or put [ApiContext] on the context in its own project"`.
  - `EntityNotPublic`, once per entity type: `"'{entity}' of '{context}' is not public; a context declared by an API class in another assembly exposes public entity types only; make it public"`.
  - The generated class would take a name already taken: `"The generated class '{name}' of '{context}' would have the name of '{other}'; rename '{other}' or move the declaration to another namespace"`, where `{name}` is the clashing one of `{Base}Api`, `{Base}OData` and `{Base}GraphQL` and `{other}` is the API class itself or the other declaration's context.
- `ContextDeclarationAnalyzer`: `ConfigureGeneratedCodeAnalysis(Analyze | ReportDiagnostics)` with the comment that refers to `HookClassAnalyzer`, as the other analyzers do. A compilation start action reads `ContextDeclarations.For(compilation)` and `Fault` for each in the compilation end action, groups by `ContextKey` and by `GeneratedNames`, and reports. The single-declaration checks run there too, so that each declaration is reported once.
- `AnalyzerReleases.Unshipped.md`: the row `LMG042 | LittleMonkeyGene | Error | Context declared twice, or not public to an API class`.
- `DiagnosticCatalogueTests`: reads `AnalyzerReleases.Shipped.md` and `AnalyzerReleases.Unshipped.md` (embedded as `AnalyzerReleases.Unshipped.md`), refuses an id that is in both, and checks every descriptor against the union. The test names become `Every_released_rule_has_exactly_one_descriptor_and_every_descriptor_is_released` and `Descriptor_matches_the_release_files`, and the class doc names both files.

- [x] **Step 1: Failing tests.**
  - GT `AnalyzerTests`, group LMG042, one test per message above, each asserting the exact text and the location (the declaring class's identifier). Include: `[ApiContext]` on `ShopContext` plus `[ApiContext<ShopContext>] class ShopApi`; two API classes; one class with both attributes; a context marked `[ApiContext]` in a referenced library (built with `generate: true`) and an API class naming it; a record API class; `[ApiContext<ShopContext>]` on `ShopContext`; an `internal` context in a referenced library that grants `InternalsVisibleTo("Sample")`; an `internal` entity type exposed through an `internal DbSet` property of a public context in such a library; `[ApiContext<ShopContext>] public static class ShopContextApi` in the context's namespace and `… class ShopContextGraphQL` (the generated name clash); two contexts named `ShopContext` in `A` and `B` declared by API classes in one namespace `Api`.
  - `Compiler_errors_are_not_repeated_as_LMG042` (theory): `[ApiContext<string>]` (CS0311), `[ApiContext<Missing>]` (CS0246), and an `internal` context in a referenced library without `InternalsVisibleTo` (CS0122): the compilation reports the compiler error, and the analyzers report no LMG042, LMG001 or LMG034.
  - GT `DiagnosticCatalogueTests`: no new test; it fails until Step 2 because LMG042 is not in the shipped file.
  - Run the two classes. Expect FAIL.
- [x] **Step 2: Implement** the descriptor, the analyzer, the release row, the csproj embed and the catalogue change.
- [x] **Step 3: Run** the two classes, `ApiGeneratorTests`, then the whole Generators project. Expect PASS.
- [x] **Step 4: Commit** `feat(generators): LMG042 refuses a context declared twice or not public to its API class (#83)`.

### Task 5: `ContextModel<TContext>`, `ApiModelBuilder.For<TContext>()` and the test helper; tests move to it

This task adds the new types and moves every test to the helper while the five resolutions still read the unkeyed `ApiModel`. The helper registers both forms for this one commit, so the suite stays green.

**Files:**
- Create: C `Model/ContextModel{TContext}.cs`, `tests/LittleMonkeyGene.Testing/TestModelServiceCollectionExtensions.cs`.
- Modify: C `Model/ApiModel.cs:27-60` (ctor parameter, property), C `Model/ApiModelBuilder.cs:16-27` (field, factory) and `:413-450` (`Build` passes the type).
- Migrate (48 test files and one helper, found at 95299eb as described below; the line is the registration or resolution):
  - CT (34): `ApiModelRegistrationTests.cs` (only its `Empty` helper here, which builds with `ApiModelBuilder.For<ShopContext>()`; the semantics tests change in Task 6), `AutoIncludeTests.cs` (:128), `ConcurrencyTests.cs` (:292), `ConfiguredApiTests.cs` (:715), `ConfiguredHierarchyTests.cs` (:112, the `GeneratorShaped(…)` helper builds for `KennelContext`), `DerivedFilterTests.cs` (:54), `DerivedReadAuthorizationTests.cs` (:123, the `Model(…)` helper builds for `ZooContext`), `GuardOrderingTests.cs` (:246), `GuardOwnedTests.cs` (:24), `HiddenPropertyGuardTests.cs` (:349), `HiddenPropertyReadTests.cs` (:226), `HiddenPropertyWriteTests.cs` (:513; resolutions at :234, :351, :382, :409), `InProcess/ApiStartupTests.cs` (:46), `InProcessApiTests.cs` (:434), `InProcessHopTests.cs` (:229), `InProcessInsertTests.cs` (:23, :207), `InProcessKeylessTests.cs` (:26), `InProcessUpdateDeleteTests.cs` (:32, :153, :355; resolution at :297), `NestedOptionTests.cs` (:274, :383), `Operations/ActionApiWriteTests.cs` (:135), `Operations/ActionRetryTests.cs` (:151), `Operations/ActionTests.cs` (:711, :785; resolution at :256), `Operations/ComposableFunctionTests.cs` (:292), `Operations/FunctionTests.cs` (:136, :282, :672), `Operations/HiddenPropertyOperationTests.cs` (:212), `ProjectionTests.cs` (:458), `QuerySourceTests.cs` (:342), `ReadFilterTests.cs` (:135, :222), `RequestScopeTests.cs` (:256; resolutions at :59, :226), `Sets/EntityDescriptorTests.cs` (:227), `Sets/EntitySetFacadeTests.cs` (:75, :85), `TokenProjectionTests.cs` (:200), `TransactionProtocolTests.cs` (:239), `Validation/ContextBootstrapTests.cs` (:126).
  - CT helper: `Sales/SalesModel.cs:16` builds with `ApiModelBuilder.For<SalesContext>()` (rule below). `GuardGrammarTests.cs` and `GuardPredicateTests.cs` use `SalesModel.Build()` without a container and need no edit.
  - QT (8): `Http/BootstrapTests.cs` (:42-45, `RemoveAll<ApiModel>` and `AddSingleton(invalid)`), `Http/GraphQLTestHost.cs` (:118), `Http/LedgerHost.cs` (:103), `Http/ManyToManyTests.cs` (:127), `Http/RegistrationTests.cs` (:84), `Http/ResolverOrderTests.cs` (:220), `Http/ScalarTests.cs` (:369), `Http/StartupValidationTests.cs` (:110, :168).
  - OT (6): `Http/DerivedBindingTests.cs` (:276), `Http/LedgerHost.cs` (:71), `Http/ODataTestHost.cs` (:169), `Http/SalesHost.cs` (:138), `Http/StartupValidationTests.cs` (:113, :168), `Query/FilterDatabase.cs` (:70).
  - How they were found, and how to recheck before starting: list the hosts with `grep -rlE --include='*.cs' "AddInProcessApi|ContextBootstrap<|AddOData<|AddGraphQLApi<|RequestCallers.Create<" tests`, the resolutions with `grep -rnE --include='*.cs' "GetRequiredService<ApiModel>|GetService<ApiModel>|RemoveAll<ApiModel>" tests`, and the registrations with `grep -rnE --include='*.cs' "AddSingleton\(" tests`, reading each hit of a host file and the line after a bare `AddSingleton(`, because a registration may pass a helper's result (`SalesModel.Build(…)`, `Configured()`), a local (`model`, `apiModel.Build()`) or a call over several lines. Leave out `Generators.Tests`, EndToEnd and Parity (they use generated code only), and the registrations of recorders, tables and clocks. `OT Http/SkeletonTests.cs:506` maps an endpoint without resolving the model and needs no edit. The full run in Task 6 is the arbiter: any host it finds without a `ContextModel<TContext>` is migrated too and named in the report.
- Test: CT `ContextModelTests.cs` (new).

**Interfaces:**
- `ApiModelBuilder`:
  - `internal Type? ContextType { get; private init; }`.
  - `public static ApiModelBuilder For<TContext>() where TContext : DbContext => new() { ContextType = typeof(TContext) };`, `[EditorBrowsable(Never)]`, with the generator-only remark. The parameterless constructor stays, for tests that hand a model straight to `Api<TContext>`, `ContextBootstrap<TContext>` or `RequestCallers.Create`.
  - `Build()` passes `ContextType` to the model.
- `ApiModel`: `internal Type? ContextType { get; }`, documented as "the database context the model was built for, as the generated `BuildModel` records it; `null` for a model built without one, which only tests do". The internal constructor gains `Type? contextType = null` as its last parameter.
- `ContextModel<TContext>` in C `Model/`:
  ```csharp
  [EditorBrowsable(EditorBrowsableState.Never)]
  public sealed class ContextModel<TContext>
      where TContext : DbContext
  {
      public ContextModel(ApiModel model);   // throws InvalidOperationException, see below
      internal ApiModel Model { get; }
  }
  ```
  - The constructor throws `ArgumentNullException` for null, and `InvalidOperationException` when `model.ContextType != typeof(TContext)`, with exactly `"The API model was built for {built}; it cannot serve {context}."`, where `{built}` is `model.ContextType.Name` or `no context` and `{context}` is `typeof(TContext).Name`.
  - Class doc: the model of one context, registered by the generated `Add{Context}Api` through `AddApiModel<TContext>`; generic in the context so that the models of two contexts do not collide, as `EntityTable<TContext>` is; the generator-only remark.
- Test helper, `namespace LittleMonkeyGene.Testing`:
  ```csharp
  public static class TestModelServiceCollectionExtensions
  {
      // Registers the model of TContext, built from ApiModelBuilder.For<TContext>() by build.
      public static IServiceCollection AddTestModel<TContext>(this IServiceCollection services, Func<ApiModelBuilder, ApiModelBuilder> build)
          where TContext : DbContext;
      // Registers a model built with ApiModelBuilder.For<TContext>(), for a test that also uses the model itself.
      public static IServiceCollection AddTestModel<TContext>(this IServiceCollection services, ApiModel model)
          where TContext : DbContext;
  }
  ```
  - Both overloads register with `services.AddSingleton(new ContextModel<TContext>(model))`, not `TryAdd`: the last registration wins when the provider resolves one service, so a test model added after the generated `Add{Context}Api()` replaces the generated model, and one added before it wins too, because `AddApiModel` uses `TryAddSingleton` (Task 6). QT `Http/BootstrapTests.cs:42-45` relies on this: it replaces the generated model with an invalid one. With `TryAdd` the generated model would win there and the Task 5 commit would not be green. The class doc states the rule.
  - For this task only, both overloads also register `model` itself as `ApiModel`, with `services.AddSingleton(model)` for the same reason (a `// TRANSITIONAL: removed in the next commit` comment marks it). Task 6 removes it.
- **Migration rule** for each file:
  - `services.AddSingleton(new ApiModelBuilder()…Build())` becomes `services.AddTestModel<TContext>(b => b…)`.
  - `var model = new ApiModelBuilder()…Build(); … services.AddSingleton(model)` becomes `var model = ApiModelBuilder.For<TContext>()…Build(); … services.AddTestModel<TContext>(model)`.
  - A helper that returns a built model (`Configured()`, `ValidModel`, `GeneratorShaped(…)`, `Model(…)`) builds it with `ApiModelBuilder.For<TContext>()` of the context its hosts serve.
  - **`SalesModel`** (CT `Sales/SalesModel.cs:16`): `new ApiModelBuilder()` becomes `ApiModelBuilder.For<SalesContext>()`, since every host that registers it serves `SalesContext` (RequestScopeTests, ConfiguredApiTests, GuardOwnedTests, InProcessApiTests, InProcessHopTests, InProcessInsertTests, NestedOptionTests, ProjectionTests, ActionApiWriteTests, ReadFilterTests). `services.AddSingleton(SalesModel.Build(…))` becomes `services.AddTestModel<SalesContext>(SalesModel.Build(…))`. Callers that use the model without a container are unaffected: they never read `ContextType`.
  - `GetRequiredService<ApiModel>()` in a test becomes `GetRequiredService<ContextModel<TContext>>().Model` (the test projects see internals of Core through the existing `InternalsVisibleTo` for CT, OT and QT).
  - QT `Http/BootstrapTests.cs:42-45`: `invalid` is built with `ApiModelBuilder.For<ShopContext>()`, `s.RemoveAll<ApiModel>()` becomes `s.RemoveAll<ContextModel<ShopContext>>()`, and `s.AddSingleton(invalid)` becomes `s.AddTestModel<ShopContext>(invalid)`. Its test asserts the same failure (`*Category.Wares is not a navigation in the model.*`). In this task the generated `AddShopContextApi()` still registers the unkeyed model with `TryAdd`, and the helper's transitional `AddSingleton(invalid)` comes after it, so `invalid` wins; in Task 6 the same holds for `ContextModel<ShopContext>`.
  - `TContext` is the context the host registers with `AddInProcessApi`, `AddOData`, `AddGraphQLApi` or `ContextBootstrap<T>.TryAdd`.

- [x] **Step 1: Failing tests** (CT `ContextModelTests`):
  - `A_model_built_for_its_context_is_held`: `new ContextModel<ShopContext>(ApiModelBuilder.For<ShopContext>().Build()).Model` is that model.
  - `A_model_built_for_another_context_is_refused`: `ApiModelBuilder.For<SalesContext>()` → `"The API model was built for SalesContext; it cannot serve ShopContext."`.
  - `A_model_built_without_a_context_is_refused`: `new ApiModelBuilder().Build()` → `"The API model was built for no context; it cannot serve ShopContext."`.
  - `For_records_the_context`: `ApiModelBuilder.For<ShopContext>().Build().ContextType` is `typeof(ShopContext)`.
  - `The_test_helper_lets_the_last_registration_win`: `AddTestModel<ShopContext>(first)` then `AddTestModel<ShopContext>(second)`; `GetRequiredService<ContextModel<ShopContext>>().Model` is `second` (and, for this commit, `GetRequiredService<ApiModel>()` is `second` too; Task 6 drops that assertion with the transitional registration).
  - (`ShopContext` and `SalesContext` are CT's `LittleMonkeyGene.Core.Tests.Shop` and `.Sales` contexts, as `ApiModelRegistrationTests` uses them.)
  - Run: `dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*ContextModelTests"`. Expect a build failure.
- [x] **Step 2: Implement** `For`, `ContextType`, `ContextModel<TContext>` and the helper (transitional).
- [x] **Step 3: Run** `ContextModelTests`. Expect PASS.
- [x] **Step 4: Migrate** the 48 files and `SalesModel` by the rule above. After each project: `dotnet test --project tests/LittleMonkeyGene.Core.Tests`, `… OData.Tests`, `… GraphQL.Tests`. Expect PASS and the same count per project as before the migration (note them before you start).
- [x] **Step 5: Commit** `test: hand-built models go through AddTestModel<TContext> (#83)`.

### Task 6: The five resolutions read `ContextModel<TContext>`; the refusal goes

**Files:**
- Modify:
  - C `Model/ApiModelServiceCollectionExtensions.cs:8-57`: the class doc ("Registers the model of a context…"), the method doc (no `<exception>`), and the body.
  - C `InProcess/InProcessApiServiceCollectionExtensions.cs:20-41` (doc mentions `ContextModel<TContext>`; `:36`), C `Validation/ContextBootstrap{TContext}.cs:72-76`, C `InProcess/ApiStartup.cs:33-38`, O `ODataServiceCollectionExtensions.cs:101`, Q `GraphQLApiServiceCollectionExtensions.cs:159`: `sp.GetRequiredService<ContextModel<TContext>>().Model`.
  - G `Emitter.cs:219`: `var builder = {{SourceText.Core}}.ApiModelBuilder.For<{{context.Type}}>();`.
  - GT `EmitterSnapshotTests.cs:229`: the same line in the snapshot.
  - `tests/LittleMonkeyGene.Testing/TestModelServiceCollectionExtensions.cs`: drop the transitional `ApiModel` registration; CT `ContextModelTests.The_test_helper_lets_the_last_registration_win` drops its `ApiModel` assertion.
- Delete: C `Model/ApiModelOwner.cs`.
- Test: CT `ApiModelRegistrationTests.cs:9-54` (rewrite the four registration tests), CT `InProcess/ApiStartupTests.cs`, EndToEnd `StartupValidationTests.cs` (one test).

**Interfaces:**
- `AddApiModel<TContext>(this IServiceCollection services, Func<ApiModel> build)`: null checks, then `services.TryAddSingleton(_ => new ContextModel<TContext>(build()))`, return. A second call for the same context changes nothing; a call for another context adds that context's model. Its doc says both, and that the model must have been built for `TContext`.

- [x] **Step 1: Failing tests.**
  - CT `ApiModelRegistrationTests`, replacing `Second_context_is_refused_with_both_names`, `A_model_the_host_registered_itself_is_left_alone` and `A_model_the_host_registers_afterwards_wins`. `Same_context_twice_keeps_the_first_model` (`:21-30`) stays, with `first` built by `ApiModelBuilder.For<ShopContext>()` (its `new ApiModelBuilder().Build()` would now throw "built for no context" when resolved) and the assertion reading `GetRequiredService<ContextModel<ShopContext>>().Model`; `Empty` already builds for `ShopContext` since Task 5. The class's later hook-order tests hand their models straight to services and do not change. The new tests:
    - `Two_contexts_get_a_model_each`: `AddApiModel<ShopContext>(() => shop)` and `AddApiModel<SalesContext>(() => sales)`; the provider gives `shop` for `ContextModel<ShopContext>` and `sales` for `ContextModel<SalesContext>`.
    - `A_model_built_for_another_context_fails_when_resolved`: `AddApiModel<ShopContext>(() => ApiModelBuilder.For<SalesContext>().Build())`; `GetRequiredService<ContextModel<ShopContext>>()` throws `InvalidOperationException` with `"The API model was built for SalesContext; it cannot serve ShopContext."`.
    - `An_ApiModel_the_host_registers_itself_is_not_used`: `AddSingleton(own)` before and after `AddApiModel<ShopContext>(() => generated)`; `ContextModel<ShopContext>.Model` is `generated`. This pins the design's "dropped" decision.
  - CT `InProcess/ApiStartupTests`: `Validate_without_a_bootstrap_reads_the_context_model`: a provider with `AddTestModel<ShopContext>(…)` and no `AddInProcessApi` validates through the fallback at C `ApiStartup.cs:35-37`.
  - EndToEnd `StartupValidationTests`: `The_generated_model_records_its_context`: `new ContextModel<ShopContext>(ShopContextApi.BuildModel())` does not throw. (EndToEnd has no access to Core's internals, so it cannot read `ContextType`; the constructor's check stands in for it.)
  - Run the three classes. Expect FAIL (the resolutions still read the unkeyed model; the generated builder has no context).
- [x] **Step 2: Implement** the registration, the five resolutions, the emitter line and its snapshot, the helper, and delete `ApiModelOwner`.
- [x] **Step 3: Run** the three classes, then the full suite: `dotnet test -c Release`. Expect PASS. A failure "No service for type 'LittleMonkeyGene.ContextModel`1[…]'" is a host the searches missed: migrate it by Task 5's rule, and list it in the report.
- [x] **Step 4: Commit** `feat(core): one model per context through ContextModel<TContext>; a second context is no longer refused (#83)`.

### Task 7: The GraphQL schema name names the context with its namespace

**Files:**
- Modify: C `GeneratedNames.cs:6-24` (new method), Q `Execution/GraphQLService{TContext}.cs:61-64`.
- Test: CT `GeneratedNamesTests.cs` (new, or the existing class if `grep -rln "GeneratedNames" tests/LittleMonkeyGene.Core.Tests` finds one), QT `Http/SchemaNameTests.cs` (new), with two contexts in QT `Models/SameNamedContexts.cs` (new).

**Interfaces:**
- `internal static string Qualified(Type context)` in `GeneratedNames`: `context.Namespace is { Length: > 0 } ns ? ns + "." + Of(context) : Of(context)`. Doc: the name generated code gives a context, with its namespace; unique per context within an application, because two contexts with the same base name in one namespace would already clash in generated code.
- `GraphQLService<TContext>.SchemaName => GeneratedNames.Qualified(typeof(TContext))`; its doc says why (two same-named contexts in two namespaces, or nested `A.Db` and `B.Db`, would otherwise share one Hot Chocolate schema).

- [x] **Step 1: Probe the name.** Hot Chocolate keys named schemas by a string. Before writing the test, check that `services.AddGraphQLServer("A.B.Db")` followed by `MapGraphQL("/x", "A.B.Db")` starts and answers `{ __typename }` (a scratch test in QT, deleted after). If Hot Chocolate refuses a dotted schema name, use `Of(context)` prefixed by the namespace with `.` replaced by `__` (a double underscore, which no C# namespace segment produces from a dot) and record that in the report (plan's call, only if the probe fails).
- [x] **Step 2: Failing tests.**
  - CT `GeneratedNamesTests`: `Qualified` of a top-level context, a nested context (`Outer_Db` with its namespace) and a context in the global namespace (`GlobalDb`, declared in the test file outside any namespace).
  - QT `Models/SameNamedContexts.cs`: `namespace LittleMonkeyGene.GraphQL.Tests.Models.First { public sealed class Db(DbContextOptions<Db> o) : DbContext(o) { public DbSet<Widget> Widgets => Set<Widget>(); } }` and the same in `.Second` with `DbSet<Gadget> Gadgets` (`Widget` from `LittleMonkeyGene.Testing.Models`; `Gadget` a new two-property entity in the same file).
  - QT `SchemaNameTests.Two_contexts_with_one_name_serve_their_own_schemas`: one `WebApplication` on `TestServer` with both contexts on SQLite, `AddTestModel<First.Db>(…)`, `AddTestModel<Second.Db>(…)`, the internal `AddGraphQLApi<First.Db>(() => entries)` and `AddGraphQLApi<Second.Db>(…)`, mapped at `/first` and `/second`. `__type(name: "Query") { fields { name } }` lists `widgets` and not `gadgets` at `/first`, and the reverse at `/second`. Today both paths answer the merged first schema, so the test fails.
  - Run: `dotnet test --project tests/LittleMonkeyGene.GraphQL.Tests --filter-class "*SchemaNameTests"`. Expect FAIL.
- [x] **Step 3: Implement**, run the two classes and the whole GraphQL project. Expect PASS.
- [x] **Step 4: Commit** `fix(graphql): the schema name includes the context's namespace, so same-named contexts get their own schema (#83)`.

### Task 8: `ODataOptions.Namespace`

**Files:**
- Modify:
  - O `Http/ODataOptions.cs`: the class becomes `public sealed partial class ODataOptions` (`:9`) for the `[GeneratedRegex]`; the property (after `MaxBodySize`, `:179`), and `Validate` (`:215-232`).
  - O `Http/ODataService.cs:20-90`: a schema per namespace.
  - O `Http/ODataSchemaStartup.cs:22`: builds every namespace announced so far.
  - O `Http/ODataRequestHandler.cs:246`: `_service.GetSchemaAsync(_namespace)`, with `_namespace` taken from the options in the constructor (`:55-62`).
  - O `ODataEndpointRouteBuilderExtensions.cs:57-62`: after `options.Validate()`, `service.Announce(options.Namespace)`.
- Test: OT `Http/NamespaceOptionTests.cs` (new), OT `Http/SalesHost.cs` (already takes `secondEndpoint`; no change expected).

**Interfaces:**
- `public string? Namespace { get; set; }`. Doc: the EDM namespace of the endpoint's `$metadata`, which also qualifies `@odata.type`, type casts, qualified operation calls, OpenAPI schema names and the proxies a client generates; the default, `null`, is the context's CLR namespace (`Default` for a context in the global namespace), as in 0.1.0; it never follows an API class's namespace, so moving `[ApiContext]` to an API class does not change the contract; set it when two contexts share a CLR namespace, or to keep an internal namespace out of the public contract. Remarks: what is refused, exactly as below.
- `Validate` (plan's call on the rules, following OData CSDL 4.01 §5, "Namespace"):
  - A value that is not one or more simple identifiers separated by dots throws `ArgumentException` (`paramName: nameof(Namespace)`) with `"The namespace '{value}' is not valid: an EDM namespace is one or more identifiers separated by dots, such as 'Contoso.Shop'."`. A simple identifier is a letter or `_` followed by letters, digits, `_`, combining marks or connector punctuation (`[\p{L}\p{Nl}_][\p{L}\p{Nl}\p{Nd}\p{Mn}\p{Mc}\p{Pc}\p{Cf}]*`), at most 128 characters; the whole namespace at most 511. Checked with a `GeneratedRegex`.
  - A reserved namespace throws `ArgumentException` with `"The namespace '{value}' is reserved by OData."`: `Edm`, `odata`, `System`, `Transient` (CSDL's reserved namespaces) and `Org.OData` or anything under it (`Org.OData.Core.V1`), compared case-insensitively (plan's call: a namespace that differs from a reserved one only in case confuses clients).
  - `null` passes. The empty string is not valid (it is not `null`).
  - The default (the CLR namespace) is not checked: it is what 0.1.0 published.
- `ODataService<TContext>`:
  - `private readonly ConcurrentDictionary<string, Lazy<Task<ODataSchema>>> _schemas` keyed by the effective namespace, `Namespace ?? typeof(TContext).Namespace ?? "Default"`.
  - `private readonly Lazy<IReadOnlyList<EntitySet>> _builtSets`, so that the sets are built once for all namespaces.
  - `internal void Announce(string? edmNamespace)`: adds the key with its lazy build if absent (no build yet).
  - `internal Task<ODataSchema> GetSchemaAsync(string? edmNamespace = null)`: adds if absent and returns the lazy task.
  - `internal Task BuildAnnouncedAsync()`: announces the default, then awaits every announced build; `ODataSchemaStartup.StartAsync` calls it.
  - `Build(string edmNamespace)` passes it to `EdmModelFactory.Build`. Only the first build logs the factory's warnings; later builds pass `NullLogger.Instance`, because the warnings depend on the model alone (plan's call: one context, one set of warnings).
  - The model is still validated once: `_bootstrap.ValidatedModel` is cached by the bootstrap.

- [x] **Step 1: Failing tests** (OT `NamespaceOptionTests`; the host is `SalesHost` with its `options` and `secondEndpoint` callbacks, OT `Http/SalesHost.cs:73-90`, `:153-156`):
  - `The_default_namespace_is_the_context_namespace`: `$metadata` has `<Schema Namespace="{typeof(SalesContext).Namespace}"`. Pins 0.1.0.
  - `An_endpoint_takes_its_own_namespace`: `options: o => o.Namespace = "Contoso.Sales"`; `$metadata` has `Namespace="Contoso.Sales"` and `@odata.type` of a derived entity (the host's `Gizmo` hierarchy, if `DerivedBindingTests` has a derived type; otherwise the `@odata.context` of an entity read) reads `#Contoso.Sales.…`.
  - `Two_endpoints_of_one_context_publish_their_own_namespaces`: `odata` with `Contoso.Sales`, `odata2` with `Contoso.Orders`; each `$metadata` names its own, and `$openapi` of each has schema names under its own namespace.
  - `The_model_is_validated_and_logged_once_for_two_namespaces`: the host's `LogCollector` holds each startup warning once.
  - `Invalid_namespaces_are_refused_by_MapOData` (theory): `""`, `"1Shop"`, `"Shop..Sales"`, `".Shop"`, `"Shop."`, `"Shop Sales"`, `"Shop-Sales"`, a 129-character segment → the "not valid" message; `"Edm"`, `"edm"`, `"odata"`, `"System"`, `"Transient"`, `"Org.OData"`, `"org.odata.Core.V1"` → the "reserved" message. Asserted on `MapOData` with `ArgumentException` and the exact text, before the host starts, as the other option tests do.
  - `Valid_namespaces_are_taken` (theory): `"Shop"`, `"Contoso.Shop"`, `"_Internal.V2"`, `"Ünïcode.Shop"`, `"Organisation.OData"` (not under `Org.OData`).
  - Run: `dotnet test --project tests/LittleMonkeyGene.OData.Tests --filter-class "*NamespaceOptionTests"`. Expect a build failure (no `Namespace`).
- [x] **Step 2: Implement** the option, its validation, the per-namespace schemas, `Announce`, `BuildAnnouncedAsync` and the handler change.
- [x] **Step 3: Run** `NamespaceOptionTests`, `SkeletonTests`, `StartupValidationTests`, then the whole OData project. Expect PASS.
- [x] **Step 4: Commit** `feat(odata): ODataOptions.Namespace sets the EDM namespace per endpoint (#83)`.

### Task 9: The tiered sample pair and its tests

**Files:**
- Create:
  - `samples/LittleMonkeyGene.Samples.Tiered.Data/LittleMonkeyGene.Samples.Tiered.Data.csproj`, `Inventory.cs`.
  - `samples/LittleMonkeyGene.Samples.Tiered.Api/LittleMonkeyGene.Samples.Tiered.Api.csproj`, `InventoryApi.cs`, `Hooks.cs`.
  - `tests/LittleMonkeyGene.Tiered.Tests/LittleMonkeyGene.Tiered.Tests.csproj`, `TieredHost.cs`, `TieredTests.cs`.
- Modify: `LittleMonkeyGene.slnx` (the two samples under `/samples/`, the test project under `/tests/`).

**Interfaces:**
- **Data** (`net11.0` class library, `IsPackable=false`, `IsAotCompatible=true`): references `Microsoft.EntityFrameworkCore` only, no LittleMonkeyGene project and no analyzer. A comment in the csproj says why: the data model of a tiered design does not depend on the API library. `namespace LittleMonkeyGene.Samples.Tiered.Data`: `public class Warehouse { Id, Name, List<Item> Items }`, `public class Item { Id, Name, int Quantity, int WarehouseId, Warehouse Warehouse }`, `public class AuditRecord { Id, string Text }`, and `public class InventoryContext(DbContextOptions<InventoryContext> options) : DbContext(options)` with `Warehouses`, `Items` and `AuditRecords`.
- **Api** (`net11.0` class library, `IsPackable=false`, `IsAotCompatible=true`, as the Tenancy sample sets them, so that the trim and AOT analyzers cover the generated `InventoryContextApi`, `InventoryContextOData` and `InventoryContextGraphQL`): references the Data project, Core, OData, GraphQL, and the generator as an analyzer (`OutputItemType="Analyzer" ReferenceOutputAssembly="false" PrivateAssets="all"`, as the Shop sample does). `namespace LittleMonkeyGene.Samples.Tiered.Api`:
  - `[ApiContext<InventoryContext>] public sealed class InventoryApi : IConfigureApi<InventoryContext> { public static void ConfigureApi(ApiConfiguration<InventoryContext> api) => api.Hide(db => db.AuditRecords); }`, with a doc comment that this is the tiered form.
  - `internal sealed class QuantityCheck : IValidate<Item>` refusing a negative quantity with the message `"The quantity of an item cannot be negative."` (use the exact validation-result API the Shop sample's `TenantCheck` uses).
- **Tests** (`net11.0` exe, `IsPackable=false`, as Parity.Tests): references the Api sample, `tests/LittleMonkeyGene.Testing.Hosting` (for `GraphQLClient`) and `tests/LittleMonkeyGene.Testing`; packages as Parity.Tests plus `Microsoft.AspNetCore.Mvc.Testing` only if `TestServer` is not already reachable through Testing.Hosting.
  - `TieredHost` (internal, `IAsyncDisposable`): a `WebApplication` on `TestServer`, `TestDatabase` from `LittleMonkeyGene.Testing` (so the provider matrix covers it), `AddDbContext<InventoryContext>`, `AddInventoryContextOData()`, `AddInventoryContextGraphQL()`, `MapOData<InventoryContext>("odata")`, `MapGraphQLApi<InventoryContext>("graphql")`, a header authentication like the Shop sample's (or `ClaimsPrincipal` set by a test middleware), and two seeded warehouses with three items.
  - `TieredTests`:
    - `The_data_model_references_nothing_of_LittleMonkeyGene`: `typeof(InventoryContext).Assembly.GetReferencedAssemblies()` has no name starting with `LittleMonkeyGene`.
    - `The_generated_classes_have_the_names_of_the_context_in_the_api_namespace`: `typeof(InventoryContextApi).Namespace` is `LittleMonkeyGene.Samples.Tiered.Api`; `typeof(InventoryContextApi)` has public static methods `AddInventoryContextApi`, `ValidateInventoryContextApi` and `BuildModel`; `InventoryContextOData.AddInventoryContextOData` and `InventoryContextGraphQL.AddInventoryContextGraphQL` exist.
    - `OData_reads_items`, `GraphQL_reads_items`, `InProcess_reads_items`: the same three item ids, ordered by id, from `GET /odata/Items?$orderby=Id`, `{ items(order: { id: ASC }) { nodes { id } } }` and `IApi<InventoryContext>.For(user).Query<Item>().OrderBy(i => i.Id)`.
    - `The_hidden_set_is_hidden_everywhere`: `AuditRecords` is absent from `$metadata`, from the GraphQL `Query` fields, and `Query<AuditRecord>()` answers `NotFound`.
    - `The_hook_of_the_api_project_runs`: an OData `POST /odata/Items` with `Quantity: -1` answers `400` with the exact message; the in-process insert answers the same problem.
    - `The_EDM_namespace_is_the_data_model_namespace_unless_set`: `$metadata` names `LittleMonkeyGene.Samples.Tiered.Data`, the context's namespace and not the API class's.

- [x] **Step 1: Create** the three projects and add them to `LittleMonkeyGene.slnx`. Each csproj sets `<IsPackable>false</IsPackable>` explicitly, with the comment "CI packs every packable project of the solution and publishes what it packs." Build: `dotnet build -c Release`. Expect 0 warnings and a generated `InventoryContextApi` (with `EmitCompilerGeneratedFiles` set temporarily, or by the test in Step 2).
- [x] **Step 2: Write** `TieredTests` and run: `dotnet test --project tests/LittleMonkeyGene.Tiered.Tests`. Expect PASS. A failure here is a gap in Tasks 2–8: fix it there, with a generator or adapter test that pins it, and name it in the report.
- [x] **Step 3: Provider matrix.** Run the class with `LMG_TEST_PROVIDER=postgres` and `LMG_TEST_PROVIDER=sqlserver` locally if Podman or Docker is available (the README's "Running the tests against SQL Server and PostgreSQL"); CI runs it in `test-provider` either way, since `dotnet test` from the root runs every module of the solution.
- [x] **Step 4: Commit** `test: a tiered data model served through [ApiContext<TContext>] on an API class (#83)`.

### Task 10: The CI total and the pull request

**Files:**
- Modify: `.github/workflows/ci.yml:136-143` (the package check), `:190-200` (the floor).

- [x] **Step 1: Full run.** `dotnet build -c Release` (0 warnings), then `dotnet test -c Release --no-build --results-directory TestResults`. Note the total across modules. Every test passes.
- [x] **Step 2: CI total.** Set the comment's total to the new total and `--minimum-expected-tests` to total − 10.
- [x] **Step 3: Only the libraries are packed.** Locally: `rm -rf /tmp/lmg-pack && dotnet pack -c Release --no-build -o /tmp/lmg-pack && ls /tmp/lmg-pack/*.nupkg`. Expect exactly `LittleMonkeyGene.Core.*.nupkg`, `LittleMonkeyGene.GraphQL.*.nupkg` and `LittleMonkeyGene.OData.*.nupkg`. Then add to the "Check package layout" step of `.github/workflows/ci.yml` (`:136-143`), after the three `check-package.sh` lines:
  ```bash
  # Only the three libraries are packed: a sample or test project that is packable would be signed and published.
  expected="LittleMonkeyGene.Core.${VERSION}.nupkg LittleMonkeyGene.GraphQL.${VERSION}.nupkg LittleMonkeyGene.OData.${VERSION}.nupkg"
  actual="$(cd artifacts/unsigned && ls -1 -- *.nupkg | LC_ALL=C sort | tr '\n' ' ' | sed 's/ $//')"
  if [ "$actual" != "$expected" ]; then echo "Unexpected packages in artifacts/unsigned: $actual"; exit 1; fi
  ```
  (`*.nupkg` does not match the `*.snupkg` symbol packages.) Check it locally by running the same lines against `/tmp/lmg-pack` with `VERSION` set to the packed version.
- [x] **Step 4: The API reference.** `dotnet build src/LittleMonkeyGene.Core -c Release && dotnet build src/LittleMonkeyGene.OData -c Release && dotnet build src/LittleMonkeyGene.GraphQL -c Release && dotnet build docs/api/LittleMonkeyGene.Docs.docsproj -c Release` (as `.github/workflows/docs.yml:50-57` does), then:
  - `test -f docs/api/api-reference/LittleMonkeyGene/ApiContextAttribute.mdx` (the page `docs.yml:62` requires) and read its "Syntax" block: note which of the two attributes it shows. Its summary and remarks must describe both forms (Task 1's "Both pages stand alone"); if they do not, fix the XML docs.
  - Check that `ContextModel.mdx` exists and that `ODataOptions.mdx` lists `Namespace`.
  - Look for a DotNetDocs setting that keeps the arity in file names (the SDK's `Sdk/Sdk.props` and readme of the version in `docs/api/LittleMonkeyGene.Docs.docsproj`). If one exists, set it in the docsproj, check that `docs.yml:62` and the guides' `/api-reference/` links still resolve (`build/check-guides.sh`), and record it in the report. If none exists (as at 95299eb), leave the reference as it is: the self-contained docs are the mitigation. Record it in the pull request as a known limitation and hand it to plan 3, and name in the report that raising it with DotNetDocs upstream is the owner's call.
  - Do not commit anything under `docs/api/api-reference/` or `docs/api/docs.json` (both ignored, `.gitignore:9-11`).
- [x] **Step 5: Generated output of the samples.** Build the Shop sample with `-p:EmitCompilerGeneratedFiles=true` and diff `ShopContextApi.g.cs` against main's: the only difference is `ApiModelBuilder.For<global::LittleMonkeyGene.Samples.Shop.ShopContext>()`. Put the diff in the pull request description.
- [x] **Step 6: Commit** `ci: raise the test floor and check the packed packages, multiple contexts part 1 (#83)`.
- [x] **Step 7: Pull request** from `feature/multiple-contexts-1-declaration-and-model` to `main`, titled `Multiple contexts 1: declaration on an API class, one model per context (#83)`. The body lists the tasks, the four conflicts above, the calls below and the API reference limitation of Step 4, and ends with `🤖 Generated with [Claude Code](https://claude.com/claude-code)`.

---

## Calls made in this plan

1. **`ApiModelBuilder.For<TContext>()`, not a constructor argument.** A generic factory keeps the context a type argument, as every per-context service is, and leaves the parameterless constructor for tests that hand a model straight to a service.
2. **`ContextModel<TContext>` is public and generator-only, with a public constructor and an internal `Model`.** The test helper in `tests/LittleMonkeyGene.Testing` can then build it without a new `InternalsVisibleTo`, and nothing outside Core and the adapters reads the model.
3. **`ContextModel<TContext>` refuses a model with no recorded context.** A hand-built model registered for a context must say which; the test helper always does.
4. **No guard against a host-registered unkeyed `ApiModel`.** It was never supported; it is simply no longer read, and plan 3's CHANGELOG says so.
5. **The migration runs in two commits (Tasks 5 and 6).** The helper registers both forms for one commit, so every commit is green.
6. **`AddTestModel` uses `AddSingleton`, so the last registration wins.** A test that replaces a generated model (QT `Http/BootstrapTests.cs:42-45`) keeps working, before or after the generated call; `AddApiModel` keeps `TryAddSingleton`, so the generated call never replaces a test's model.
7. **`SalesModel` builds for `SalesContext`.** Every host that registers it serves that context; callers without a container never read the recorded context.
8. **The generated classes are public only when the context and the API class are both public.** An internal API class signals an internal API surface.
9. **One place decides what is generated.** `ContextDeclarations` holds the drop rule: `Fault` for a single declaration, and the grouping by context and by generated name that the generator's merge applies to the same strings and `Generated` applies to symbols. `EntityHierarchy` and every analyzer that reads contexts use `Generated`, so they skip exactly what the generator skips; LMG042 reports the faults no compiler error or other rule covers, so the user sees one clear error and no compiler noise.
10. **"A project with a declaration" counts every declaration, broken ones included** (`ContextDeclarations.IsDeclaration`), for the hooks listing, LMG018, LMG030 and LMG034, as a generic `[ApiContext]` context counts today. A broken declaration gets its own error, not a warning on every internal hook besides.
11. **`[ApiContext<T>]` on a record is refused (LMG042)**, not silently ignored and not accepted: an API class is a class, and the design says so.
12. **The compiler's errors are not repeated.** A type argument that is not a `DbContext` (CS0311), does not resolve (CS0246), or is a context of another assembly the API assembly cannot access (CS0122) is only dropped.
13. **A context in a referenced assembly that carries `[ApiContext]` there is declared; an API class naming it is LMG042 at the API class**, read from metadata.
14. **LMG042 has one descriptor with a worded message (`"{0}"`).** The catalogue allows one descriptor per id, and the design names one id for all declaration faults; the name clash joins it.
15. **`[ApiContext<T>]` on a `DbContext` is refused (LMG042).** It is the first form written the long way and makes the generated namespace ambiguous.
16. **An API class takes one context (`AllowMultiple = false`).** Two contexts get two API classes, which keeps "the API class's namespace" single-valued.
17. **LMG037's message is reworded for both forms, and LMG037 covers a context left implementing `IConfigureApi<itself>` under an API class.** The title and the release row stay; the message format becomes `"{0}"`. The 0.1.0 text "'ShopContext' is marked [ApiContext] but implements IConfigureApi<Base>; implement IConfigureApi<ShopContext> so its ConfigureApi applies" becomes "'ShopContext' declares the API of 'ShopContext' but implements IConfigureApi<Base>; implement IConfigureApi<ShopContext> so its ConfigureApi applies". The new case is an error at the API class, also when the context is in another assembly, because otherwise moving the attribute would silently drop the configuration and expose what it hid.
18. **LMG011 and LMG019 name the attribute** (`{1}`), so their 0.1.0 texts are unchanged for the first form; **LMG018, LMG030 and LMG034 say "a project that declares no context"** instead of "a project without a marked context"; LMG001 and LMG025 keep "marked context".
19. **LMG008, LMG011 and LMG019 apply to an API class.** LMG008 (Info) now also reports a RESTier-style convention method on an API class, where a RESTier API class's methods would move to; LMG011 and LMG019 because generated code must be able to name the API class.
20. **The GraphQL schema name is `Namespace.BaseName`**, with a probe first and a `__` fallback only if Hot Chocolate refuses dots.
21. **The EDM namespace rules follow CSDL 4.01**, with reserved names compared case-insensitively; the CLR-namespace default is not checked, to keep 0.1.0's contract.
22. **One schema per distinct namespace in `ODataService<TContext>`; only the first build logs.** The warnings depend on the model, not the namespace.
23. **The tiered pair lives under `samples/` (`LittleMonkeyGene.Samples.Tiered.Data`, `.Tiered.Api`), with a new test project `tests/LittleMonkeyGene.Tiered.Tests`.** Plan 3's getting-started guide can point at it, and the test project runs in both CI jobs without changes to the workflow beyond the floor.
24. **Changelog and guides are left to plan 3**, as the split of the work asks.
25. **The name stays `ContextModel<TContext>`.** CS0104 needs a type of the same name and arity in another imported namespace, so only a user's own generic `ContextModel<T>` would clash, the same risk `EntityTable<TContext>` and `OperationTable<TContext>` carry; the type is `[EditorBrowsable(Never)]`, and the design names it. A non-generic `ApiModel<TContext>` would also have lost its reference page to `ApiModel` (DotNetDocs).
26. **Both attribute types' XML docs describe both forms**, because DotNetDocs keeps one page per type name. Whether DotNetDocs can be configured, or should be asked upstream, is checked in Task 10 and otherwise left to the owner.
27. **The tiered projects are not packable, and CI checks the package list.** A packable project would be signed and published to nuget.org with the libraries.
28. **An internal `DbSet` of a context in another assembly is exposed when `InternalsVisibleTo` makes it visible**, as it is in the attribute-on-context form; the context and the entity types must still be public (LMG042).
