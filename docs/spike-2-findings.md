# Spike 2 findings: the GraphQL adapter

Date: 2026-12-04. Stack: .NET SDK 11.0.100, EF Core 11.0.0 (SQLite), HotChocolate.AspNetCore 16.7.8 (the latest stable 16.x on nuget.org on this date; 16.8.0 exists only as previews), Autofac.Extensions.DependencyInjection 11.0.2. Built on macOS arm64; publishes were run locally with `-r osx-arm64`.

This first version holds the probe results only. The probes answer the open questions in the design ("GraphQL Adapter Design" in the vault) before the adapter is built; later tasks use the exact Hot Chocolate members recorded under "Dynamic schema API" and "Execution defaults".

## Summary

- **Projection: translates.** EF Core 11 translates the guarded projection (`guard ? new Category { ... } : null` inside `Select`, filtered `Where(...).Select(...).ToList()` per collection navigation, two levels deep) into one SQL query; captured values become parameters. No fallback to one query per level is needed. Two details matter for Core (see "Guarded projection in EF"): the hidden target's columns are still read from the database, and compiler-written member-init lambdas carry a trim warning.
- **Dynamic schema:** `ITypeModule` + `ObjectTypeConfiguration` + `ObjectType.CreateUnsafe` work as the design assumed. Plain `FieldResolverDelegate` / `PureFieldDelegate` resolvers, `Parent<T>()`, `GetSelections` (fragments merged, aliases kept, `@skip` / `@include` applied), enums from `EnumTypeConfiguration`, and `@listSize` / `@cost` from `DirectiveNode`s all work, under JIT, trimmed and Native AOT.
- **Execution:** async root fields run in parallel; with `DefaultQueryDependencyInjectionScope = Request` every root field sees the `HttpContext.RequestServices` scope; an `IHttpRequestInterceptor` hands a per-request object to resolvers through request features; `AllowedBatching.None` refuses both batching forms.
- **Hot Chocolate's default security is on** (`AddGraphQLServer` without `disableDefaultSecurity`): introspection is refused outside the Development environment, a field-cycle depth rule of 3 applies, and cost limits apply. **The cost limits reject the nested queries the spike's proposed defaults allow** (see "Cost analysis"). This needs a decision before Task 4.
- **Autofac:** works with no extra registration; resolvers get Autofac's request scope.
- **Trimming / AOT: Hot Chocolate 16.7.8 does not build its schema in a trimmed or Native AOT app unless two of its assemblies are rooted.** The trimmer drops the constructors of internal type interceptors that Hot Chocolate creates with `ActivatorUtilities` (`DataLoaderRootFieldTypeInterceptor`, `CostTypeInterceptor`), without any warning that points at them. With `TrimmerRootAssembly` for `HotChocolate.Types` and `HotChocolate.CostAnalysis`, every probe passes trimmed and under Native AOT (introspection included); EF queries fail under AOT exactly as in spike 1. Nitro and YARP raise no warnings.

## Dynamic schema API

Probe: `samples/Probes/GraphQLProbes/Program.cs`, class `ProbeTypeModule`. Everything below was run and works on 16.7.8 under JIT, trimmed and Native AOT (with the rooting under "Trimmed and AOT publish").

### Types and members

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

### Naming a schema

`builder.Services.AddGraphQLServer("probe")` and `app.MapGraphQL("/graphql", schemaName: "probe")`. Signatures: `IRequestExecutorBuilder AddGraphQLServer(this IServiceCollection services, string? schemaName = null, int maxAllowedRequestSize = 20480000, bool disableDefaultSecurity = false)`; `GraphQLEndpointConventionBuilder MapGraphQL(this IEndpointRouteBuilder endpointRouteBuilder, string path = "/graphql", string? schemaName = null)`.

### Reading the selection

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

### `@listSize` and `@cost` on a dynamic field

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

### Cost analysis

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

#### Changing the limits (exercised)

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

### Default security of `AddGraphQLServer`

Without `disableDefaultSecurity: true`, `AddGraphQLServer` adds:

- the cost analyser (`AddCostAnalyzer`; named from Hot Chocolate's source, not exercised by the probe; its effect, the limits above, is);
- `DisableIntrospection(...)` unless `IHostEnvironment.IsDevelopment()` (the conditional call is from Hot Chocolate's source; the probe exercised its effect and `DisableIntrospection(false)`): in the probe (Production) `{ __schema { ... } }` answered `400` `HC0046` "Introspection is not allowed for the current request." `GET /graphql?sdl` still served the schema. `.DisableIntrospection(false)` turns introspection back on (used for the rest of the probe and needed by the AOT smoke test);
- `AddMaxAllowedFieldCycleDepthRule(3)` (named from Hot Chocolate's source, not exercised by the probe; its effect is): `items { related { related { related { id } } } }` passes, one more `related` is refused with `HC0087` "Maximum allowed coordinate cycle depth was exceeded." A selection such as `categories { products { category { products { ... } } } }` meets this rule before `MaxSelectionDepth`.

## Execution defaults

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

## Autofac

`builder.Host.UseServiceProviderFactory(new AutofacServiceProviderFactory())` on `WebApplication.CreateSlimBuilder`, nothing else registered. Every probe gives the same results as under Microsoft DI (JIT, trimmed and Native AOT): the schema builds, the type module and the interceptor are created, and resolvers resolve application services. With `Request` scope `ctx.Services` is `AutofacServiceScope` and the same instance as `HttpContext.RequestServices`; with the `Resolver` default each root field gets its own `AutofacServiceScope`. No `AddApplicationService<T>` was needed: resolvers reach application services through the request's provider, not Hot Chocolate's schema container.

Autofac adds 9 trim warnings and 1 AOT warning (`AutofacRegistration.Register`, `RegisterGeneric(Type)`, IL3050) of its own; they did not affect the probes.

## Guarded projection in EF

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

## Trimmed and AOT publish

Commands (from the repository root):

```
dotnet publish samples/Probes/GraphQLProbes -c Release -r osx-arm64 --self-contained -p:PublishTrimmed=true -p:TreatWarningsAsErrors=false -p:TrimmerSingleWarn=false [-p:RootHotChocolate=true]
dotnet publish samples/Probes/GraphQLProbes -c Release -r osx-arm64 --self-contained -p:PublishAot=true -p:TreatWarningsAsErrors=false -p:TrimmerSingleWarn=false [-p:RootHotChocolate=true]
```

The probe uses an EF compiled model in published builds as spike 1 does (`CompiledModels/`, generated with `dotnet ef dbcontext optimize --project samples/Probes/GraphQLProbes --nativeaot --output-dir CompiledModels --namespace GraphQLProbes.CompiledModels`, `UseModel` under `COMPILED_MODEL`, the assembly attribute excluded), and creates its SQLite schema with raw SQL. The binary starts the app on a free port, runs every probe over HTTP against itself, then runs the projection probe; `--autofac` repeats it under Autofac.

### Without rooting: the schema does not build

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

### With rooting: everything works

```xml
<TrimmerRootAssembly Include="HotChocolate.Types" />
<TrimmerRootAssembly Include="HotChocolate.CostAnalysis" />
```

With these two roots, the trimmed binary (55 MB folder, of which `ChilliCream.Nitro.App.dll` is 18 MB) and the Native AOT binary (60 MB) pass every probe under both containers, with output identical to JIT apart from timestamps and GUIDs: dynamic schema, SDL, introspection (with `DisableIntrospection(false)`), selections with fragments / aliases / `@skip`, enums, cost report, parallel root fields, request scope, interceptor, batching refused, Nitro off. Under Native AOT `RuntimeFeature.IsDynamicCodeSupported` is false and Hot Chocolate still builds and executes the dynamic schema.

The EF projection works in the trimmed binary (same SQL and results as JIT, compiled model). Under Native AOT all three projection queries fail as in spike 1: `System.InvalidOperationException: Query wasn't precompiled and dynamic code isn't supported with NativeAOT.`

The sample (Task 9 / CI) needs the same two `TrimmerRootAssembly` items, or an equivalent `ILLink` descriptor that keeps the interceptors' constructors; a narrower descriptor was not tried. The adapter could also register its schema with `disableDefaultSecurity: true` and add the parts it wants, but `DataLoaderRootFieldTypeInterceptor` is registered by `AddGraphQL` itself, so at least `HotChocolate.Types` must be kept either way.

### Warnings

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

## Deviations in the probe

- The brief puts the sample's model files into the probe by `Compile Include` link. The probe has its own copy (`ProbeShop.cs`) instead, because the projection probe needs `Product.StockLevels` and `StockLevel.Product`, which the sample does not have yet; the copy has no `[ApiContext]` and no generator runs over it.
- The probe project sets `TreatWarningsAsErrors=false` and suppresses the StyleCop documentation and layout rules; it is not in `LittleMonkeyGene.slnx`.
