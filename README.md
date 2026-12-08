# Little Monkey Gene

[![CI](https://github.com/NocoreNL/little-monkey-gene/actions/workflows/ci.yml/badge.svg)](https://github.com/NocoreNL/little-monkey-gene/actions/workflows/ci.yml)
[![Quality Gate Status](https://sonarcloud.io/api/project_badges/measure?project=NocoreNL_little-monkey-gene&metric=alert_status)](https://sonarcloud.io/summary/new_code?id=NocoreNL_little-monkey-gene)

Little Monkey Gene generates OData and GraphQL APIs from an Entity Framework Core model, as a successor to RESTier. It uses code generation instead of reflection: hooks that filter, authorize, validate and extend the pipeline are typed interfaces, wired up and checked at compile time by a source generator. A typed in-process API runs the same pipeline for code in the same process.

The name comes from Dutch: "API gen" sounds like "aapie gen", my little monkey gene.

**API reference:** https://nocore.mintlify.site

**Status:** 0.1.0 is the first release. The core pipeline, the generators, the in-process API and the OData and GraphQL endpoints exist. Update, replace and delete exist in Core and the in-process API; the OData endpoint offers all three and the GraphQL endpoint offers update and delete. Operations (functions and actions) exist in Core and the in-process API. The API will change before 1.0.

## Install

```bash
dotnet add package LittleMonkeyGene.OData
```

The OData package brings `LittleMonkeyGene.Core` and its source generator; there is nothing else to install. For the in-process API alone, add `LittleMonkeyGene.Core`.

`LittleMonkeyGene.GraphQL` is published to GitHub Packages only for now (`https://nuget.pkg.github.com/NocoreNL/index.json`, which needs a GitHub token with `read:packages`), because it depends on `ChilliCream.Nitro.App`, which is not MIT; see [the GraphQL adapter pulls in a non-MIT package](#the-graphql-adapter-pulls-in-a-non-mit-package). Whether it goes to nuget.org is still to be decided.

## Writes

Insert, update, replace and delete run through the same hook pipeline: authorize, locate the target, before-steps, validation, wrappers, save, after-steps, commit, after-commit. In-process:

```csharp
var updated = await caller.UpdateAsync<Product>(key, changes => changes.Set(p => p.Price, 12.5));
var replaced = await caller.ReplaceAsync(product, expected: token);
var deleted = await caller.DeleteAsync<Product>(key);
```

- The target is located through the read filters, so a hidden row is `NotFound`, the same as a missing one. A row of a derived type with its own registration is refused as `Invalid`.
- Optimistic concurrency works on any EF concurrency token, shadow tokens included. Read a token with `ConcurrencyTokenOf<T>(entity)` or `WithConcurrencyTokens()` on a query, and pass it as `expected`; a changed row gives `PreconditionFailed`. A token holds the tokens of the set's type `T`, whatever the row's own type, and the token a write returns is read back from the database, so it is the one a read gives. Callers cannot set token properties.
- Any save failure becomes `Conflict` (or `PreconditionFailed` for a concurrency failure) in Core, insert included.
- The startup check fails when a `Cascade` relationship reaches an entity with delete hooks, or a `SetNull` one reaches an entity with update hooks, a derived entity included, because the database would change those rows without their hooks. `ClientCascade` and `ClientSetNull` act only on tracked dependents, which a write does not load, and are not reported.
- OData: `PATCH`, `PUT` and `DELETE` by key (`/odata/Suppliers('A/B')`) go through the same pipeline. Every entity read or written carries a weak ETag (`W/"…"`, `@odata.etag` in a feed) when its type has a concurrency token, and `$metadata` marks those sets with the `OptimisticConcurrency` annotation, marks every exposed token property, generated key and property generated on insert and update or computed with `Core.Computed`, every property with a database default with `Core.ComputedDefaultValue` and `Core.Immutable`, every property generated only on update with `Core.Immutable`, and every property without a setter with `Core.Permissions` `Read`. As OData 4.01 §11.4.2 and §11.4.3 require, a `POST`, `PATCH` or `PUT` body may give the computed and read-only ones, and an update's body its key and any generated property, even a key that differs from the URL: the values are ignored, so the body of a read, `@odata.etag` and the token included, can be sent back as it is. A key the client supplies (one the database does not generate, such as `Supplier.Code`) is taken on `POST`, as is a value for a property with a database default (which applies when the body gives none) or one generated only on update. A body value equal to the CLR default (for example `Priority: 0`) also gets the database default, as in EF Core; use a nullable property or `HasSentinel` to tell them apart. Unknown properties, navigations, `@odata.bind`, `null` for a non-nullable property and malformed values stay `400`. `If-Match` takes one tag or `*`, and it is the check, not a token in the body; a stale tag is `412`, a hidden row `404` like a missing one, and with `If-Match: *` a hidden or missing row is `412` (RFC 9110: `*` needs a current row), with the same message. A key no visible row has answers `404` with the same message for a read and a write, for example `There is no Suppliers with key Nobody.` `If-Match` stays optional. `PATCH` and `PUT` answer `204` with the new ETag (and `Preference-Applied: return=minimal` when asked for it), or the entity with `Prefer: return=representation`; `PUT` resets the properties OData exposes and keeps the rest (shadow tokens included).
- The sample's `Supplier` shows a shadow version stamped by an `IAroundInsert`/`IBeforeUpdate` hook, and a soft delete: an `IAroundDelete` that archives instead of calling `next`, with a filter that hides archived rows. `Archived` has a private setter, so no insert or update can set it past the delete hooks and authorizers: OData marks it read-only and ignores a value for it, and GraphQL has no input field for it.
- GraphQL: every entity type with a concurrency token has a `concurrencyToken: String!` field, readable at any depth, holding the same string as the OData ETag without `W/"…"` and the in-process token. It is the token read when the entity was projected: an entity object a host field caches and serves again carries the token from that read, and one materialized outside a projection has none, which makes the field an `INTERNAL` error. `update{T}(input: Update{T}Input!)` takes the key, the fields to change and an optional `concurrencyToken: String`: a field left out keeps its value, `null` clears it (a non-nullable one is `INVALID_ARGUMENT`), and the payload holds the key and the entity as it reads back, token included, ready for the next write. `delete{T}(input: Delete{T}Input!)` takes the key and the same optional `concurrencyToken: String` and answers the key. A stale token is `PRECONDITION_FAILED`, a hidden row `NOT_FOUND` with the missing-key message whatever token is sent, and a malformed token `INVALID_ARGUMENT`. Token properties are never input fields, of `Create{T}Input` or `Update{T}Input` (the database or a host hook supplies them). As in OData, `Create{T}Input` has a field for a property with a database default (applied when the field is left out) or one generated only on update, and `Update{T}Input` has none for a generated property; there is no GraphQL replace, and an entity type with concurrency that already has a `concurrencyToken` field fails at startup.

## Hooks on base types

A hook written for a base class or an interface of entities applies to every exposed entity that derives from it or implements it. The generator registers it on each of those sets, so an entity added later is covered without another registration:

```csharp
public interface ITenantOwned { int TenantId { get; set; } }

public sealed class TenantStamp(CurrentTenant tenant) : IBeforeInsert<ITenantOwned>
{
    public ValueTask<HookResult> BeforeInsert(ITenantOwned item, WriteContext<ITenantOwned> context)
    {
        if (item.TenantId == 0)
        {
            item.TenantId = tenant.Id;
        }

        return HookResult.Continue;
    }
}
```

- What applies through a base type or interface: filters (`IFilter`, `IAsyncFilter`) and scoped filters (`IScoped`), authorizers (`IAuthorize`), validators (`IValidate`), and the before-, around-, after- and after-commit steps of insert, update and delete. The sample's `TenantFilter`, `TenantStamp` and `TenantCheck` are written for `ITenantOwned` and cover both `Product` and `Supplier`; `ProductAuthorizer` stays on `Product`. A supplier's `Code` is its key across all tenants, so inserting a code another tenant already uses answers `Conflict`, which tells the caller that the code exists; a real tenant-owned key would include the tenant.
- A hook written for `object` (`IAuthorize<object>`, `IFilter<object>`, `IBeforeInsert<object>`) is a hook on a base type of every entity: it is registered on every exposed set.
- A step, wrapper or validator gets a `WriteContext<TBase>`: the same `User`, `DbContext`, `Items`, `Invocation`, `Operation`, `OriginalValues` and `ChangedProperties` as the entity's own hooks see, and `EntityType` names the entity it runs for (`Product`, not `ITenantOwned`). The item is the entity itself, so a change to it is saved.
- Base-type hooks and the entity's own hooks run as one list per kind, ordered by `[HookOrder]` and then by the hook class's full name; authorizers run in registration order, and the first refusal wins. The generator registers a hook class's implementations by kind, then by the full name of the type argument.
- A class that implements a hook both for an entity and for a base type of it (`IBeforeInsert<Product>, IBeforeInsert<ITenantOwned>`) is registered with dependency injection once and runs twice on that entity, once per registration. With the same name and order, the two run in the order they are registered: by the full name of the type argument, not the order the interfaces are declared, so `global::Shop.ITenantOwned` runs before `global::Shop.Product`. Give them different orders with `[HookOrder]` on separate classes if that matters.
- A scope on a base-type filter is honoured on every entity it is registered on. A hop (`scope.Via<Order>(o => o.Customer)`) matches the navigation of that name by which the entity is reached; startup stops, naming the hook, the entity and the hop, when a hop does not lead to each of the entities the filter is registered on, or leads to one only through a navigation that `ConfigureApi` hides. Every hop must reach every entity: `scope.Via<Order>(o => o.Product).Via<Order>(o => o.Supplier)` on an `ITenantOwned` filter fails on both `Products` and `Suppliers`, because each hop misses the other set. A scope that differs per entity needs a filter per entity (or per group of entities reached alike).
- A set hidden by `ConfigureApi` takes its base-type registrations with it, as it does its own.
- What does not apply: steps, wrappers, validators and authorizers on a type *derived* from an entity that has no set of its own (`IBeforeInsert<Dog>` where only `Animals` is a set). Such rows are written through the base set, whose hooks run; LMG009 warns about such a hook, also one a referenced assembly lists (see "Hooks in other projects"). LMG009 also warns when such a type is the base of another entity with a set (`IAuthorize<Mammal>` with sets `Animals` and `Dogs`, `Dog : Mammal : Animal`): the hook is registered on `Dogs`, but a `Mammal` that is not a `Dog`, written or read through `Animals`, skips it. A filter on a derived type does apply: it follows its rows through the base set and base-typed navigations.

## Hooks in other projects

Hooks and caller context classes can live in a library of their own, and the context's project registers them as it registers its own. The sample's tenancy works this way: `ITenantOwned`, `Tenant`, `CurrentTenant`, `TenantContext`, `TenantFilter`, `TenantStamp` and `TenantCheck` are in `samples/LittleMonkeyGene.Samples.Tenancy`, which the Shop sample references, and `Product` and `Supplier` implement `ITenantOwned` from there.

- **How it works:** in a project without a class marked `[ApiContext]`, the generator writes an assembly attribute that lists the project's hook and caller context classes, `[assembly: LittleMonkeyGeneHooks(typeof(TenantCheck), typeof(TenantContext), …)]`. The generator of the context's project reads that attribute from every referenced assembly built against `LittleMonkeyGene.Core` and registers what it lists, exactly as it registers local classes: on the entities each hook is written for, directly or through a base type or interface.
- **What is listed:** a class the context's project can name and construct: public, along with every type it is nested in; with a public constructor; and naming only public types in its hook interfaces, their base classes and its scopes. Any other hook or caller context class gets **LMG034** (warning) and is not listed. A public caller context class whose value type is not public gets **LMG018** (warning) and is not listed either: the context's project could not name the value to pass.
- **Order:** the generator registers referenced hooks after the local ones, each list ordered by `[HookOrder]` and then by the class's full name. Steps, wrappers and validators still run by `[HookOrder]` and full name, wherever they come from; authorizers run in registration order, so a context's own authorizers run before those of a library. A class reached twice (a library and a linked file, or two listings) is registered once.
- **Shared libraries:** one hook library can serve several contexts, in one project or in several: each context registers the listed hooks that match its own entities. So a listed hook that matches no entity of a context is not an error and gets no LMG001. It is not registered, and at startup the check logs it once, as Information, event 6: `Hook {Hook} from {Assembly} matches no entity of {Context}; it is not used.` The OData and GraphQL adapters run that check, and an in-process-only host runs it by calling `Validate{Context}Api()`, which uses the host's logger. A listed step, wrapper, validator or authorizer on a type derived from an entity of the context still gets **LMG009** (warning), naming the hook's assembly and with no source location, and LMG017 checks a chain against the required caller context classes the referenced assemblies list, as against the project's own.
- **Only a project without a context lists its hooks.** A project with a class marked `[ApiContext]` lists nothing, so its hooks reach only its own contexts, even when another context project references it. Put hooks that several context projects share in a project without a marked context, as the sample's tenancy project is.
- **Stale listings:** a listed type that no longer resolves, or is no longer a hook or caller context class the context's project can register, gets **LMG035** (warning): rebuild the library. It names the type and the assembly but has no source location, since the listing is in a compiled assembly.
- **Only compile-time references are read.** The generator reads only the listings of the context project's compile-time references. A library that reaches the context's project only at run time, such as one loaded by a plugin mechanism or one that is a transitive reference with `DisableTransitiveProjectReferences` set, is not wired, and nothing warns about it. The Shop sample references the tenancy project directly for this reason.

## Starting queries

An entity may have one query source, an `IQuerySource<T>`, which gives the starting query of its top-level reads in place of the set: a view, raw SQL or another query over the context. The entity's filters apply on top of it, as they do on the set, and the read is authorized as usual. The generator registers a source like any other hook. The sample's `SupplierSource` reads suppliers from a `SupplierList` view, which `ShopDatabase` creates next to the tables:

```csharp
public sealed class SupplierSource : IQuerySource<Supplier>
{
    public IQueryable<Supplier> Source(ReadContext context)
        => context.DbContext.Set<Supplier>().FromSql($"""SELECT * FROM "SupplierList" """);
}
```

- **Where it applies:** top-level reads only. These are OData and GraphQL lists, lookups by key, `$count` and `totalCount`, in-process `Query<T>()` and what is composed on it, `ctx.Query.Set<T>()` and `SetAsync<T>()` inside an operation (so also the body of a composable function), and the collection a collection-bound function gets when the call gives none. In a nested path such as `/odata/Categories(1)/Products(2)`, the parent's read is a top-level read of the parent and starts from the parent's source. The children come from the navigation.
- **Where it does not apply:** writes, and the targets of writes and actions, are located through the set. Entities reached through a navigation come from EF Core's navigation: in paths, `$expand`, nested GraphQL fields and in-process hops. What an operation returns is read again from the set by key, and an action's collection is taken from the set.
- **A source must never restrict rows.** Writes and their targets go through the set, so a source that leaves rows out misleads: a `PATCH` still finds a row the list does not show, and so do an expanded collection and a bound function addressed by key. Restrictions belong in filters, which apply everywhere. The view in the sample selects every column of `Suppliers`, `TenantId` included, and every row, so `TenantFilter` and `ArchivedSupplierFilter` restrict it as they restrict the table.
- **Bound functions:** a function bound to an entity and addressed by key (`/odata/Categories(1)/CategorySummary()`, `categorySummaryCategory(id: 1)`, the typed in-process method) finds the entity through the set. One addressed at the end of an OData path with navigations (`/odata/Products(1)/Category/CategorySummary()`) finds it through that path, whose first entity is read from its source, as any top-level read is. With a source that restricts nothing, both find the same entity.
- **Refused at run time:** a source query that uses `Include`, `ThenInclude` or `IgnoreQueryFilters`, since related entities are read through `$expand` or a projection, and the host's query filters apply to every read. A query that does not run on the operation's context (`ReadContext.DbContext`) is refused too, such as one over a context the source creates itself. The check compares query providers, so it also refuses a query whose provider wraps EF Core's (LinqKit's `AsExpandable`) and an in-memory `AsQueryable()`. It guards against mistakes, not against the host's own code. A refusal throws `InvalidOperationException` naming the source: OData answers `500` and GraphQL `INTERNAL`, and both log the exception.
- **One per entity, on the entity itself:** a second source for an entity is **LMG036** (error), counted across the project and the hook libraries it references. A source on anything but an exposed entity type, such as a base class, an interface, `object` or a derived type, is never applied and is **LMG038** (error). A referenced source that matches no entity of the context gets no diagnostic, since it may be meant for another context. It is not registered. The startup check logs it (event 6) only when its class registers nothing else for the context; a misplaced source in a class that also registers other hooks, a filter for instance, is dropped without a log. A set hidden by `ConfigureApi` takes its source with it.

## Operations

Functions and actions (bound or unbound, OData's operations and GraphQL's custom fields) are sealed classes that implement one operation interface. The generator finds them, registers them scoped, adds them to the API model and writes a typed in-process method for each; analyzers LMG020 to LMG030 check them at compile time. The in-process API, OData and GraphQL all serve them.

```csharp
public sealed record CancelArgs(string Reason);

public sealed class Cancel(IClock clock) : IBoundAction<Order, CancelArgs, Order>
{
    public async ValueTask<ApiResult<Order>> InvokeAsync(Order order, CancelArgs args, ActionContext ctx, CancellationToken ct)
    {
        var result = await ctx.Api.UpdateAsync<Order>(order.Id, c => c
            .Set(o => o.Status, OrderStatus.Cancelled)
            .Set(o => o.CancelReason, args.Reason)
            .Set(o => o.CancelledAt, clock.Now), cancellationToken: ct);
        return result.IsSuccess ? result.Value.Item : result.Problem!;
    }
}

public sealed record TopRatedArgs(int MinRating);

public sealed class TopRatedProducts : IFunction<TopRatedArgs, IQueryable<Product>>
{
    public IQueryable<Product> Invoke(TopRatedArgs args, FunctionContext ctx)
        => ctx.Query.Set<Product>().Where(p => p.Rating >= args.MinRating);
}
```

```csharp
var cancelled = await caller.CancelOrderAsync(orderId, new CancelArgs("Out of stock"));
var page = await caller.TopRatedProducts(new TopRatedArgs(4)).OrderBy(p => p.Name).Take(10).ToListAsync();
```

- **Interfaces:** `IFunction`, `IAsyncFunction`, `IBoundFunction`, `IAsyncBoundFunction`, `ICollectionFunction` and `IAsyncCollectionFunction` for functions; `IAction`, `IBoundAction` and `ICollectionAction` for actions. Arguments are `NoArgs` or a record of supported members; an action without a result returns `NoResult`. An argument record may validate in its constructor (or in a property it initializes): an `ArgumentException` it throws is a bad argument, `400` in OData and `INVALID_ARGUMENT` in GraphQL, and its message, `(Parameter '…')` included, reaches the client, so write it for the client. `ArgumentNullException` and `ArgumentOutOfRangeException` count too. This holds for the tables the generator writes; a table built by hand answers only an `OperationArgumentException` as a bad argument. The name is the class name, or `[OperationName("…")]`.
- **Typed methods** are named as the GraphQL root field will be: `{Name}Async` for an unbound operation, `{Name}{EntityType}Async` for one bound to an entity (`CancelOrderAsync`), `{Name}{Set}Async` for one bound to a set unless the name already ends with it. A composable function (`IQueryable<TEntity>` result) gets `{Name}(…)` without `Async`, which starts a query the caller composes further; the core filters its result again. An entity result is `ApiResult<TEntity?>`, because a filter can hide it.
- **Contexts:** a function gets `FunctionContext` (`Api` for guarded reads, `Query` for prefiltered sets, `User`, `Invocation`); an action gets `ActionContext`, which adds the write surface on `Api`, the raw `Db`, and `AfterCommit`. A context cannot be used after the body returns. A function returns a value, not a problem, so a read through `ctx.Api` that fails (a denial, say) fails the function with that read's problem, whether the body reads the failed result's value or goes on without it.
- **One unit of work per action:** hooked writes through `ctx.Api` and direct writes through `ctx.Db` commit together or not at all, inside EF's execution strategy, so the body must be safe to run twice; work outside the database goes in `AfterCommit`.
- **A collection-bound action receives its collection tracked**, as an entity-bound action receives its entity. Changing those entities in the body is a direct write, saved at the commit like a change through `ctx.Db`: no hook runs for it, so validators, write hooks and `Update` authorizers do not see it. Write through `ctx.Api.UpdateAsync` where the hooks must run, and use `ExecuteUpdateAsync` for bulk changes, which also keeps the change tracker small.
- **Results:** a composable function returns `IQueryable<TEntity>` over an exposed entity type; an entity result is the entity, `IReadOnlyList<TEntity>`, `List<TEntity>`, `IEnumerable<TEntity>` or `TEntity[]` (re-read through the filters, in the order returned); anything else is a value: a primitive, an enum, a record of those, or a list of them. Generated code is held to what the adapters describe (LMG024: `IReadOnlyList<T>` and arrays as lists), so a generated in-process method works on `IReadOnlyList<T>` and `T[]` results, while Core also accepts an operation registered by hand with other collection shapes for a value result, such as `List<T>`, `ICollection<T>`, `HashSet<T>` or a dictionary. A `HashSet<T>` (or any set) result has no order: OData, GraphQL and the in-process caller see its elements in whatever order the set enumerates them.
- **Authorization:** an `IAuthorize<TOperation>` (with `Operation.Invoke`) authorizes the operation, and the bound type's own authorizers run as for a read (function) or an update (action). An operation without an authorizer of its own is allowed; `ApiModelValidator.Validate`, given a logger, logs each one as a warning (event 3), once per model. The OData and GraphQL adapters pass the host's logger at startup, and so does `Validate{Context}Api()`, which an in-process-only host calls at startup itself.
- **Hooks know the enclosing operation:** `HookContext.Invocation` names it, so a hook can make an action the only way to change a property. What leaves the service (the filtering of a result) runs without it.

```csharp
public sealed class StatusOnlyThroughActions : IBeforeUpdate<Order>
{
    public ValueTask<HookResult> BeforeUpdate(Order item, WriteContext<Order> context)
        => context.ChangedProperties.Contains(nameof(Order.Status))
            && context.Invocation?.Is<Approve>() != true && context.Invocation?.Is<Cancel>() != true
            ? HookResult.Reject(ProblemKind.Forbidden, "Status changes through Approve or Cancel.")
            : HookResult.Continue;
}
```

The sample's `Operations.cs` has one operation of each common shape: `CheapProducts` (composable), `CategorySummary` (bound, record result), `PriceCount` (scalar), `Discontinue` (bound action with its own authorizer, and `DiscontinuedOnlyThroughAction`, which refuses a change to `Discontinued` in any other update through the pipeline; an insert and a direct write through `ctx.Db` are not covered), `ArchiveDiscontinued` (collection action deleting with `ExecuteDeleteAsync`, so no delete hook or `Delete` authorizer runs; its own authorizer admits signed-in callers only) and `RestockAll` (unbound action with an `AfterCommit` log, whose `RestockArgs` refuses a quantity that is not positive in its constructor).

### Over OData

A function is a `GET`, an action a `POST` with its parameters as a JSON body; parameter names are camelCase, the members of complex types keep their PascalCase. Against the sample:

- Unbound function: `GET /odata/PriceCount(minPrice=10)` answers `{"@odata.context": "…$metadata#Edm.Int32", "value": 2}`; an alias works too (`/odata/PriceCount(minPrice=@p)?@p=10`), and `Namespace.PriceCount(…)` resolves as well.
- Composable function: `GET /odata/CheapProducts(maxPrice=15)?$filter=Name ne 'Saw'&$orderby=Price&$top=1&$count=true`, and `/odata/CheapProducts(maxPrice=15)/$count`, take every query option as a set does.
- Function bound to an entity, with a complex result: `GET /odata/Categories(1)/CategorySummary()` answers `{"Products": 250, "AveragePrice": …}`; also at the end of a path (`/odata/Products(1)/Category/CategorySummary()`).
- Action bound to an entity: `POST /odata/Products(1)/Discontinue` with `{"reason": "old"}` answers `200` with the product (`Discontinued` true), `If-Match` is honoured, and a caller who is not signed in is refused.
- Action bound to a collection: `POST /odata/Categories(1)/Products/ArchiveDiscontinued` answers the count it deleted.
- Unbound action without a result: `POST /odata/RestockAll` with `{"quantity": 5}` answers `204`.

A wrong method is `405` with `Allow`, a segment after an operation is `404` (but `/$count` after a composable function), and `$filter` and the like on a result that is not a set are `400`. `$metadata` lists each operation with its parameters, function and action imports for the unbound ones, and `Core.DefaultNamespace`.

### Over GraphQL

**Schema:** clients fetch the SDL at `GET {path}?sdl` (`GET /graphql?sdl` by default), in every environment; introspection is off outside Development.

A function is a field of `Query`, an action a field of `Mutation`. The field is the operation's name in camelCase, followed by the entity type's name for an entity-bound operation (`categorySummaryCategory`, `discontinueProduct`) or by the set's name for a collection-bound one, unless the name already ends with it (`archiveDiscontinuedProducts`). A function takes flat arguments named after its record's members, plus the key fields of an entity-bound one, as the lookup field does; an action takes one `input: {Field}Input!` with its record's members, the key fields of an entity-bound action, and an optional `concurrencyToken: String` when the bound type has a concurrency token; an action with none of these takes no argument. A result record is an object type named after its CLR type, an argument record an input type `{ClrName}Input`, an action without a result returns `Boolean` (`true` on success), and a composable function returns the set's connection, with `where`, `order`, `first` and `after`. Every operation field is nullable, so one refusal leaves the other root fields' data in place. Against the sample:

- Unbound function: `{ priceCount(minPrice: 10) }` answers `2`.
- Composable function: `{ cheapProducts(maxPrice: 15, where: { name: { neq: "Saw" } }, order: { price: ASC }, first: 1) { totalCount nodes { name } } }` composes as `products` does.
- Function bound to an entity, with a record result: `{ categorySummaryCategory(id: 1) { products averagePrice } }`.
- Action bound to an entity: `mutation { discontinueProduct(input: { id: 1, reason: "old" }) { id discontinued } }` answers the product.
- Action bound to a collection: `mutation { archiveDiscontinuedProducts }` answers the count it deleted.
- Unbound action without a result: `mutation { restockAll(input: { quantity: 5 }) }` answers `true`.

A hidden or missing bound entity is `NOT_FOUND`, a caller who is not signed in `AUTH_NOT_AUTHENTICATED` and a denied one `AUTH_NOT_AUTHORIZED`, as for the entity fields. Two of the adapter's own root fields (an entity set's or an operation's) with the same name stop startup with a message naming both owners; a field the host adds to `Query` or `Mutation` itself is not checked against them.

## Shaping the API

Every entity set of the marked context is exposed by default. A context that implements `IConfigureApi<TContext>` narrows that in one static method on the context, so that a domain project needs no attributes from this library; the generated model calls it once, when the model is built, and reads its lambdas there:

```csharp
[ApiContext]
public partial class ShopContext : DbContext, IConfigureApi<ShopContext>
{
    public static void ConfigureApi(ApiConfiguration<ShopContext> api) => api
        .Hide(db => db.AuditEntries)          // not in the API at all
        .NestedOnly(db => db.StockLevels)     // no top-level set; reached through Product.StockLevels
        .Hide<StockLevel>(s => s.Product);    // one navigation left out
}
```

| | OData | GraphQL | In-process |
| --- | --- | --- | --- |
| Hidden set | No entity set, type or navigation to it; `/odata/AuditEntries` is `404` with the message for an unknown segment | No object type, field or mutation | `Query<T>()` and every write answer `NotFound`, `There is no entity set of AuditEntry.` |
| Nested-only set | The type and its entity set stay (navigation targets need one) but the service document leaves the set out; `/odata/StockLevels`, a key and `$count` at the top level are `404` with the message for an unknown segment. Readable through paths (`/odata/Products(1)/StockLevels(ProductId=1,Warehouse='North')`) and `$expand`; writable nowhere | The object type stays; no root list or lookup field and no `create`, `update` or `delete` mutation | `Query<T>()` and every write answer `NotFound`; hops (`Query<Product>().SelectMany(p => p.StockLevels)`) and lambdas through the navigation work |
| Hidden navigation | Absent from `$metadata`; a path through it is `404`, and `$expand` or `$filter` through it `400` | No field, `where` or `order` input field | A hop or a lambda through it throws `NotSupportedException` |

- Hooks are unaffected: the filters of a nested-only type apply wherever it is reached, and a hidden type stays an EF Core entity that hooks and the host write as usual. The sample's `ProductAudit`, an `IAfterUpdate<Product>`, stages an entry in the hidden `AuditEntries` for every update of a product; the pipeline saves it in the update's transaction, so a rolled-back update leaves none.
- Inside an operation, `ctx.Api` and `ctx.Query` may still read a nested-only type at the root and write it through its hooks, because an operation is the host's own code: the sample's `RestockAll` updates stock levels by key. A hidden type is not reachable there either; `ctx.Db` reaches it as plain EF Core.
- An operation bound to a hidden type, or returning one, stops startup naming both. One bound to a nested-only type is served by OData through paths only, left out of GraphQL with a startup warning, and refused by the in-process caller unless it is given an `entities` collection reached through a navigation; a function returning a nested-only type is allowed.
- Startup refuses a configuration that hides or nests only part of an EF Core inheritance hierarchy (its rows would flow through the exposed part: hide or nest the whole hierarchy), a set that is both hidden and nested-only, and `Hide<Derived>` of a navigation registered on a base type (hide it on the declaring type). Hiding a navigation on a type hides it on every type derived from it too, through their own sets as well.
- Analyzers: LMG032 (error) refuses a `ConfigureApi` lambda that is not a plain property read on its parameter; LMG033 (warning) reports a navigation to a type with no `DbSet` of its own (a type derived from one with a set included) that is not hidden; LMG037 (error) refuses a marked context that implements `IConfigureApi` for another type, such as a base class that implements `IConfigureApi<AppDb>` for itself, because only `IConfigureApi<TContext>` for the context itself is called. Startup remains authoritative: the adapters leave such a navigation out with a warning, and hiding it silences that.

## OData navigation paths

OData reads follow navigation paths of any length, through keys, collections and references: `/odata/Branches(1)/Accounts(1)/Postings(2)`, `/odata/Postings(1)/Account/Postings` and `/odata/Branches(1)/Accounts(1)/Postings/$count`. Each place on the path gets the filters and authorizers of its own type at that place, and `$filter`, `$orderby`, `$select`, `$top`, `$skip` and `$count` apply at the end. A missing or hidden entity anywhere on the path is `404`, the same as a missing key; a hidden or null reference at the very end is `204`. A path has at most `ODataOptions.MaxPathNavigations` navigations (default 4, each one a join in SQL); a longer one is `400`. Writes stay on an entity set (`POST`) and an entity by key (`PATCH`, `PUT`, `DELETE`).

## OData `$expand`

`$expand` writes related entities inline, at any depth up to `ODataOptions.MaxExpandDepth`: `/odata/Customers(1)?$expand=Orders($filter=Total gt 10;$orderby=Placed desc;$top=5;$count=true;$select=Number;$expand=Lines)`. Each expanded item takes `$filter`, `$orderby`, `$top`, `$skip`, `$count`, `$select` and a nested `$expand`, guarded like their top-level forms; the hook filters and authorizers of every expanded type apply at their place, so a row a filter hides is never written, counted or reached through a nested link, and a hidden reference is `null`. `$select` can now be given with `$expand`, and expanded entities carry their ETags.

Every expanded collection is paged: at most `min(ExpandPageSize, PageSize)` related entities per parent, and a `@odata.nextLink` on the collection (`Orders@odata.nextLink`) that addresses the rest by its full path (`/odata/Customers(1)/Orders?$skip=20`) with the expansion's own options, so a client that follows it as given gets the next page with the same filters. A nested `$top` ends the paging. The top-level next link keeps `$expand`.

| Option | Default | Meaning |
| --- | --- | --- |
| `MaxExpandDepth` | 3 | most navigations one `$expand` nests; with the request path, at most `MaxPathNavigations` (4) |
| `MaxExpandCount` | 8 | most navigations expanded in all |
| `ExpandPageSize` | 20 | related entities per parent and expanded collection; used as `min(ExpandPageSize, PageSize)` |
| `MaxExpandRows` | 50,000 | worst-case rows the shape of one expanded read may return, counted from its limits |
| `MaxEntitiesPerResponse` | 10,000 | most entities one response holds, nested ones included; at least `PageSize` |
| `LimitNestedCollectionsInDatabase` | `null` | limit expanded collections that have a navigation below them in SQL (`APPLY`/`LATERAL`) for the whole endpoint; `null` decides by `LateralJoinProviders`, `true`/`false` take precedence |
| `LateralJoinProviders` | SQL Server, PostgreSQL | EF Core provider names (`Database.ProviderName`, case-sensitive) that translate `APPLY`/`LATERAL`; with `LimitNestedCollectionsInDatabase = null` these limit in SQL and every other provider in memory. Add yours, e.g. `options.LateralJoinProviders.Add("Pomelo.EntityFrameworkCore.MySql")` for MySQL 8.0.14+; a null or blank entry is refused at startup |

The worst case is checked before the query: sibling collections multiply, as the database joins them, so a page of 101 with two nested levels of 21 rows reads up to 101 x 21 x 21 = 44,541 rows, which fits `MaxExpandRows`; a request whose worst case is more is `400`, before any query runs. A nested next link is a top-level read of its collection and is checked with the top-level page size (101 rows at its level, not 21), so a shape allowed on the first page can be refused when one of its nested links is followed; raise `MaxExpandRows` or narrow the nested `$expand` if that matters. That is rows the database returns, not rows it scans: a limited collection is filtered and ordered by the foreign key, so give every foreign key that an expanded collection follows an index, or the scan reads the child table for each parent. A top-level page whose expansions would pass `MaxEntitiesPerResponse` is cut short at the top level and gets a working `@odata.nextLink`; a single top-level entity that is more by itself is `400`.

On a provider that is not in `LateralJoinProviders` (SQLite, which lacks `APPLY`, any provider you have not added, and one whose name is not known), an expanded collection that is limited and has a navigation below it is limited in memory while the response is written (event 105 says so once, naming the provider, whether it is listed and the option): the database reads all of its rows, so the response is bounded but the database work is not, and `MaxExpandRows` does not bound that read (see "Nested lists on SQLite and unlisted providers are loaded in full" under Known issues, which holds for the GraphQL adapter too). On SQL Server and PostgreSQL, listed by default, every expanded level reaches SQL as its own limit. The in-database path is tested on SQL Server and PostgreSQL (CI, job `test-provider`) and the in-memory fallback on SQLite and on a server left out of `LateralJoinProviders`; forcing `LimitNestedCollectionsInDatabase = true` on SQLite, or adding SQLite to `LateralJoinProviders`, makes such a collection fail with `500`.

Refused with `400` (messages start with `$expand:`): `$levels`, `*`, `$ref` and `$count` segments and type casts in the expand path, a type without a parameterless constructor the generated code can call, a key or selected property without a setter, a navigation whose API model registration the projection cannot set (its property has no setter or cannot hold a `List<T>` such as `HashSet<T>`, or the registration is not a plain property read; those navigations can still be read through a path), `$search`, `$compute` and `$apply` inside an expand, `$it` of an outer entity in a nested `$filter` or `$orderby` (use `$this`, or a property without a prefix), more levels or expansions than the limits above, a nested `$filter` deeper than the filter limits (navigations are counted across the whole request), a worst case over `MaxExpandRows`, and `$expand` on a write response or a `$count` path. Nested `$filter` literals take the same path as top-level ones, so the non-UTC `DateTimeOffset` literal limit of [issue 16](https://github.com/NocoreNL/little-monkey-gene/issues/16) applies to them too (PostgreSQL refuses such a literal, SQLite compares text).

## OpenAPI

Every OData endpoint serves an OpenAPI document of itself at `GET {prefix}/$openapi` (`/odata/$openapi` in the sample): OpenAPI 3.1 JSON by default, 3.0 with `?version=3.0` (`?version=3.1` names the default). Any other version is `400`, another method `405` with `Allow: GET`. It is built from the same EDM as `$metadata`, by Microsoft's OData to OpenAPI converter, and serving it runs no query and needs no caller values.

| Option | Default | Meaning |
| --- | --- | --- |
| `OpenApiEnabled` | `true` | `false` stops serving it; `$openapi` is then `404`, as any unknown segment |
| `ConfigureOpenApi` | `null` | an `Action<OpenApiDocument>` (Microsoft.OpenApi 3.x) run on the document before it is served, to add a title, security schemes, headers or servers |

The server URL in the document is `./`, which OpenAPI resolves against the document's own URL: `/odata/$openapi` names `/odata/`, behind any path base, proxy or forwarded prefix. Nothing of a request (its `Host`, scheme, path base or an `X-Forwarded-Prefix`) is kept in the document, so the first request cannot fix a server for everyone. A tool that does not resolve a relative server against the document's URL needs an absolute one: set it in the hook (`document.Servers = [new() { Url = "https://api.example.com/odata/" }]`).

The document is built on the first `$openapi` request per endpoint and version, synchronously, so that request may take a moment; concurrent first requests wait for the same build. The hook runs then, once, and the result is kept for the life of the endpoint; each endpoint and version gets a document of its own, so a change in one is not seen in another. When the hook throws, that request is `500`, the failure is logged (event 106), nothing is kept, and the next request runs it again. When the conversion itself fails, which depends on the model alone, the failure is logged once and kept: every request of that version is `500` without building again. The sample's hook (`DescribeShop` in `Program.cs`) sets the title, adds an `apiKey` scheme for `X-User` as the document's security requirement, and adds the `X-Tenant` header to every operation:

```csharp
app.MapOData<ShopContext>("odata", configure: static options => options.ConfigureOpenApi = DescribeShop);
```

What the document describes:

- every exposed entity set, its key paths and `$count`, and the navigation paths the service reads (nested-only sets through their navigations only; no path starts at one);
- per set, the query options the service serves (`$filter`, `$orderby`, `$top`, `$skip`, `$count`, `$select`, and `$expand` where some navigation can be expanded) and the writes it accepts (`POST` where the type can be created, `PATCH` and `DELETE`), taken from the Capabilities annotations `$metadata` now carries;
- functions, actions and their imports, with their parameters and results, and complex types and enums as schemas;
- `readOnly` on properties the model computes (`Core.Computed`) or that have no public setter (`Core.Permissions` Read), and on every navigation property, as deep insert and deep update are refused;
- `If-Match` on `DELETE`, as the converter writes it (not on `PATCH`, and responses do not list `@odata.etag`);
- paging: collection responses carry `@odata.nextLink`, and their operations `x-ms-pageable` naming it.

What it does not describe:

- `$batch`, `$ref` paths, `$search`, `$apply`, `$compute` and `$levels`, which the service does not serve (the converter offers `$search` even where `Capabilities.SearchRestrictions` says no, so it is removed);
- deep insert and deep update (refused, hence `readOnly` navigations);
- which navigations can be expanded on which path: `$expand` is a list of strings wherever the set allows it, and this version of the converter cannot list per path the navigations that `$metadata`'s `NonExpandableProperties` rules out, so such a value can still be `400`.

What it under-advertises (served, but not in the document): query options and `/$count` on composable functions (`/odata/CheapProducts(maxPrice=15)?$filter=…`), and `PUT`, which the service accepts wherever it accepts `PATCH`.

A keyed entity type that EF Core maps only to a view or a SQL query (`ToView`, `ToSqlQuery`) is advertised, in `$metadata` and here, as insertable, updatable and deletable like any other set, because the adapter does not read EF Core's relational mapping; EF Core refuses to save it, so such a write fails. Refuse the writes with an authorizer for `Operation.Insert`, `Operation.Update` and `Operation.Delete`, or read the view through a query source over a table (as the sample's suppliers do), whose writes go to the table.

GraphQL has no OpenAPI document: its contract is its SDL (`GET /graphql?sdl`, see "Over GraphQL").

The converter is Microsoft's OpenAPI.NET.OData (MIT), compiled into `LittleMonkeyGene.OData` from a git submodule of our fork; its licence is in `THIRD-PARTY-NOTICES.md`, which every package carries.

## Build and test

Requires the .NET SDK from `global.json`. The OpenAPI converter is a git submodule (`src/LittleMonkeyGene.OData/OpenApi/Upstream`), so clone with `--recursive`, or run `git submodule update --init` in an existing clone; without it the build stops with that instruction.

```bash
git clone --recursive https://github.com/NocoreNL/little-monkey-gene.git
dotnet build
dotnet test
```

## Running the tests against SQL Server and PostgreSQL

`dotnet test` on its own runs on SQLite and needs no container runtime. To run the whole suite on a real database, set `LMG_TEST_PROVIDER` to `sqlserver` or `postgres`, or use the script, which runs the providers one after another and prints a summary for each. `--max-parallel-test-modules 1` runs the test projects one at a time, so only one server container runs at once (each test project starts its own):

```bash
LMG_TEST_PROVIDER=postgres dotnet test --max-parallel-test-modules 1

build/test-providers.sh [sqlite|sqlserver|postgres|all] [-- <extra dotnet test arguments>]
build/test-providers.sh postgres -- --filter-class "*ProjectionTests"
```

The script defaults to `all` and exits `0` when every provider passed, `1` when a run failed (a failing test, or a missing container runtime) and `2` only for an unknown provider. Each test project starts its own server, so from an IDE run one test project at a time with a real provider.

The real providers start containers through Testcontainers, so they need a running Docker-compatible runtime; no `docker` CLI is required. With Podman on macOS:

- the Podman machine must be rootful: `podman machine set --rootful`;
- `/var/run/docker.sock` must link to the machine, which Podman's `podman-mac-helper` does;
- check with `ls -l /var/run/docker.sock` and `podman machine inspect`.

SQL Server's image is x64 only, so on Apple Silicon it runs under Rosetta and the machine needs at least 2 GB of memory. SQL Server 2025 does not start under Rosetta (an AVX assertion, exit 133), so a local run, with the `CI` environment variable unset, uses the SQL Server 2022 image; CI uses 2025 on native x64. The pinned image tags are in `tests/LittleMonkeyGene.Testing/TestImages.cs`.

To use a server that already runs instead of a container, set `LMG_TEST_SQLSERVER` or `LMG_TEST_POSTGRES` to a server-level connection string. The tests then create and drop their own `lmg_*` databases in it.

CI runs the whole suite on SQLite in the `build` job and on SQL Server and PostgreSQL in the `test-provider` matrix job, on every pull request and push, and publishing waits for all of them. `docs/real-database-findings.md` lists the differences between providers and the skipped tests.

## Coverage

The tests run on Microsoft.Testing.Platform, so coverage comes from the Microsoft code coverage extension; `--collect:"XPlat Code Coverage"` does not apply.

```bash
dotnet test --results-directory TestResults --coverage --coverage-output-format xml --report-trx

# HTML or text report (one-time: dotnet tool install -g dotnet-reportgenerator-globaltool)
reportgenerator "-reports:TestResults/*.xml" -targetdir:TestResults/CoverageReport -reporttypes:"Html;TextSummary"
```

Read only the top-level `TestResults/*.xml`: the folders below it hold copies of the same coverage.

## Known issues

### The GraphQL adapter pulls in a non-MIT package

The GraphQL adapter (`LittleMonkeyGene.GraphQL`) builds on Hot Chocolate's `HotChocolate.AspNetCore`, which is needed for HTTP, WebSockets and subscriptions. That package depends on `ChilliCream.Nitro.App`, the middleware that serves ChilliCream's Nitro GraphQL IDE, so every application that uses the adapter gets it too:

- `ChilliCream.Nitro.App` is not MIT. It is under the source-available [ChilliCream License 1.0](https://chillicream.com/licensing/chillicream-license). Check it against your licence policy.
- It adds about 17 MB to the output and pulls in `Yarp.ReverseProxy`.
- The IDE can be switched off, but the package is still referenced.

Hot Chocolate plans to make Nitro optional in version 17 ([ChilliCream/graphql-platform#9687](https://github.com/ChilliCream/graphql-platform/issues/9687)). We will move to it when it ships. The OData adapter and the core package are not affected.

The licence decision is revisited before the GraphQL package's first nuget.org release; until then a release publishes it to GitHub Packages only (see [the release process](docs/release-process.md#the-graphql-package-and-nugetorg)).

### Nested lists on SQLite and unlisted providers are loaded in full

The GraphQL adapter limits every nested list in SQL to one more than `MaxEntitiesPerField` on the providers that can. A limited list of scalars only needs `ROW_NUMBER`, which SQLite has, but a limited list with a navigation below it (a category's `products { category { ... } }`) needs `APPLY` or `LATERAL`, which SQLite lacks. Which providers limit in SQL is decided as in the OData adapter: `GraphQLOptions.LimitNestedCollectionsInDatabase` (`null` by default; `true`/`false` take precedence for the whole schema), and where it is `null`, `GraphQLOptions.LateralJoinProviders`, the EF Core provider names (`Database.ProviderName`, case-sensitive) that translate `APPLY`/`LATERAL`: SQL Server and PostgreSQL by default. On a provider that is not listed (SQLite, any provider you have not added, and one whose name is not known) nested lists are not limited: they are loaded in full and only then counted against the row caps, and the response is bounded but the database work is not (event 205 says so once at startup, naming the provider, whether it is listed and the option). In production, use a database with `APPLY` / `LATERAL` support and list its provider: add yours with, for example, `options.LateralJoinProviders.Add("Pomelo.EntityFrameworkCore.MySql")` for MySQL 8.0.14+; a null or blank entry is refused at startup. A listed provider without `APPLY` / `LATERAL` (adding SQLite, or forcing `LimitNestedCollectionsInDatabase = true` on it) makes such selections answer `INTERNAL`. Even where it is limited, the bound is per parent and multiplies across levels: one nested level can read the page times `MaxEntitiesPerField + 1` rows (100 × 10 001 at the defaults) before the field is refused. See `GraphQLOptions.LimitNestedCollectionsInDatabase`, `GraphQLOptions.LateralJoinProviders` and `docs/spike-2-findings.md`. The OData adapter's `$expand` has the same fallback, in memory while writing, under `ODataOptions.LimitNestedCollectionsInDatabase` and `ODataOptions.LateralJoinProviders` (see "OData `$expand`").

## Releases

Every merge to `main` publishes a signed preview package to the GitHub Packages feed of NocoreNL. A tag `vX.Y.Z` on `main` publishes release `X.Y.Z` to nuget.org and GitHub Packages (the GraphQL package to GitHub Packages only, see "Install"). See `docs/release-process.md`; what changed is in [`CHANGELOG.md`](CHANGELOG.md).

## License

MIT, see `LICENSE`.
