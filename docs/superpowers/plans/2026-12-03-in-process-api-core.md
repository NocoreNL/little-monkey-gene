# In-Process API, Part 1: Core Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Give code in the same process a typed entry point to the operation pipeline (`IApi<TContext>`), with filters and read authorization enforced inside every lambda the caller writes.

**Architecture:** A guard rewriter in the core walks each caller lambda against a positive grammar, records every entity occurrence it reaches, and rebuilds the lambda with the filters of those occurrences placed inside it. A typed query description (`ApiQuery<T>`) feeds its lambdas to that rewriter and runs through the existing bindings. An operation runner creates a fresh DI scope per terminal call, fills it from the caller's `For`/`With` values through caller context classes, and resolves the `DbContext`. Everything is registered by hand here; the generator and analyzers follow in Part 2.

**Tech Stack:** .NET 11 / C# 15, EF Core 11 (SQLite provider in tests), xUnit v3 with AwesomeAssertions.

**Spec:** `/Users/jws/Library/Mobile Documents/iCloud~md~obsidian/Documents/little-monkey-gene-vault/In-Process API Design.md`. Read it first, especially "Predicates that navigate" and "The rewriter's rules"; this plan argues from it. Background: `Hook Pipeline Design.md` in the same folder, and `docs/spike-3-findings.md`.

**Part 2:** `docs/superpowers/plans/2026-12-03-in-process-api-generator.md` (generated `For` overloads, caller context discovery, analyzers). It depends on the names this plan defines.

## Global Constraints

- Work on a branch, `feature/in-process-api`, not on `main`.
- All new types are in namespace `LittleMonkeyGene`, whatever folder they sit in (the existing convention).
- No reflection-based discovery, no `MakeGenericMethod`, no `MakeGenericType`, no `Activator`, no `Expression.Compile`, no `Expression.Lambda(body, parameters)` without a delegate type argument, in `LittleMonkeyGene.Core`. Closed generic methods come from C# expression templates inside generic classes; rebuilt lambdas use `lambda.Update(...)` or `Expression.Lambda<TDelegate>(...)` in code where `TDelegate` is closed.
- `LittleMonkeyGene.Core` keeps `IsAotCompatible` and builds with 0 warnings under `TreatWarningsAsErrors`; no suppressions.
- Do not call `IModel.FindEntityType(Type)` (IL2072); index `IModel.GetEntityTypes()` by `ClrType`, as `ApiModelValidator` does.
- Only `Microsoft.Extensions.DependencyInjection.Abstractions` APIs: no keyed services, no open generics.
- Every public member in `src` has a real XML summary (CS1591 fails the build). StyleCop rules as configured in `.editorconfig`.
- Tests use xUnit v3 and AwesomeAssertions (`.Should()`), never xUnit's `Assert`.
- A lambda the rewriter does not accept throws `NotSupportedException` whose message names the offending expression. A caller mistake (missing required value, unknown `With` type, ordering before a hop) throws `InvalidOperationException`. A denial or rejection is a `Problem` in an `ApiResult<T>`, never an exception.
- Filters are only ever added with AND. Nothing may remove or bypass one.
- Run a test class with `dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*ClassName"`; run everything with `dotnet test`.

## Out of scope

Generated `For` overloads, discovery of caller context classes, the optional marker attribute and all analyzers (Part 2). Hidden and nested-only exposure rules (`IConfigureApi` is not built; when it is, the typed route and the rewriter must honour it, as the spec says). Update, delete, expand, shaped `Select` projections, deep insert, the current-scope variant, cross-project registration, remote transports. The HTTP adapters' use of caller context classes.

## Review Focus

1. **Captured local variables** (`var name = "Bob"; o => o.Customer!.Name == name`) are the most common lambda shape; the closure access must be accepted and the guard still placed. Test in Task 2.
2. **Nullable foreign keys and enums** produce `Convert` nodes on scalars (`o.CustomerId == id` with `int?`, `o.Status == OrderStatus.Open`); they must be accepted. Test in Task 1.
3. **String methods on a navigated reference** (`o.Customer!.Name.StartsWith("B")`) must be guarded like a comparison. Test in Task 2.
4. **Scoped filters inside a lambda:** a filter scoped to the root must not apply where the entity is reached through a navigation in a lambda, and one scoped to that navigation must. Test in Task 2.
5. **Ordering on a hidden reference's value-type member** (`OrderBy(o => o.Customer!.Age)`) must neither reveal the hidden value through the order nor fail to translate. Test in Task 3.

---

## File structure

| File | Responsibility |
|---|---|
| `src/LittleMonkeyGene.Core/Guards/EntityModelIndex.cs` | Per-`IModel` cache: which CLR types are entities, which members are navigations or mapped properties, primary key names |
| `src/LittleMonkeyGene.Core/Guards/Occurrence.cs` | An entity type at a path; value equality over the path |
| `src/LittleMonkeyGene.Core/Guards/LambdaGrammar.cs` | The allow-list of node types, declaring types and methods |
| `src/LittleMonkeyGene.Core/Guards/GuardRewriter.cs` | Analyse (validate, collect occurrences) and rewrite (place guards) one lambda |
| `src/LittleMonkeyGene.Core/Guards/GuardSession.cs` | One operation's authorization and filter collection for all lambdas, then rewriting |
| `src/LittleMonkeyGene.Core/Model/EntityBinding.cs`, `EntityBinding{T}.cs` | Add: combined filter as a lambda, key ordering, item-only check on insert |
| `src/LittleMonkeyGene.Core/Model/NavigationBinding.cs`, `NavigationBinding{TParent,TChild}.cs` | Add: filtered collection expression; reference hop without nulls |
| `src/LittleMonkeyGene.Core/Model/ApiModel.cs`, `ApiModelBuilder.cs` | Add: caller context registrations |
| `src/LittleMonkeyGene.Core/InProcess/*.cs` | `IApi<TContext>`, `ApiCaller<TContext>`, `ApiQuery<T>`, `ApiResult<T>`, `ICallerContext<TValue>`, the operation runner, `InProcessApiServiceCollectionExtensions` |
| `tests/LittleMonkeyGene.Core.Tests/Sales/*.cs` | A richer test model: customers, addresses, orders, lines, with tenant filters and hidden rows |
| `tests/LittleMonkeyGene.Core.Tests/Guard*Tests.cs`, `InProcessApiTests.cs`, `InProcessInsertTests.cs` | Tests per task |

---

### Task 1: Sales test model, model index and the grammar

**Files:**
- Create: `tests/LittleMonkeyGene.Core.Tests/Sales/Model.cs`, `Sales/SalesDb.cs`, `Sales/Hooks.cs`
- Create: `src/LittleMonkeyGene.Core/Guards/EntityModelIndex.cs`, `Guards/Occurrence.cs`, `Guards/LambdaGrammar.cs`, `Guards/GuardRewriter.cs` (analysis half)
- Test: `tests/LittleMonkeyGene.Core.Tests/GuardGrammarTests.cs`

**Interfaces:**
- Produces:
  - `internal sealed class EntityModelIndex` with `static EntityModelIndex For(IModel model)` (cached per model instance), `bool IsEntity(Type type)`, `bool IsEntitySequence(Type type, out Type? element)`, `MemberKind Classify(Type entityType, MemberInfo member)` where `internal enum MemberKind { Property, Navigation, Unmapped }`, and `IReadOnlyList<string> KeyNames(Type entityType)` (throws `InvalidOperationException` for a keyless entity).
  - `internal sealed record Occurrence(Type EntityType, IReadOnlyList<NavigationHop> Path)` with `Equals`/`GetHashCode` over the path's elements.
  - `internal static class GuardRewriter` with `static IReadOnlyList<Occurrence> Analyse(LambdaExpression lambda, IReadOnlyList<NavigationHop> basePath, ApiModel model, EntityModelIndex index)`. The lambda's first parameter is the root entity at `basePath`.

Test model (`Sales/Model.cs`, namespace `LittleMonkeyGene.Core.Tests.Sales`):

| Entity | Members |
|---|---|
| `Customer : ITenantOwned, INamed` | `Id`, `Name`, `int Age`, `TenantId`, `Address? Address` (reference), `List<Order> Orders`, `CustomerNote? Note` (reference, **no binding**) |
| `Address : ITenantOwned` | `Id`, `City`, `TenantId` |
| `Order` | `Id`, `int? CustomerId`, `Customer? Customer`, `OrderStatus Status`, `List<OrderLine> Lines` |
| `OrderLine : ITenantOwned` | `Id`, `OrderId`, `Order Order`, `ProductName`, `int Quantity`, `TenantId` |
| `CustomerNote` | `Id`, `Text`; in the EF model (no `DbSet`), never registered in the `ApiModel` |

`enum OrderStatus { Open, Closed }`; `interface INamed { string Name { get; } }`; `interface ITenantOwned { int TenantId { get; } }`; `SalesContext` with sets `Customers`, `Addresses`, `Orders`, `OrderLines`.

Seed (`SalesDb.CreateSeeded()`): a shared-cache in-memory SQLite database (`DataSource=sales-{Guid};Mode=Memory;Cache=Shared`) kept alive by one open connection, so parallel contexts can each open their own connection. Expose `string ConnectionString` and `SalesContext NewContext(Action<string>? log = null)`.

| Customer | Age | Tenant | Address (tenant) | Orders | Lines (tenant) |
|---|---|---|---|---|---|
| Ann | 30 | 1 | Amsterdam (1) | O1 Open | Hammer ×1 (1) |
| Bob | 40 | 2 | Berlin (2) | O2 Open | Drill ×5 (2) |
| Cid | 50 | 1 | Berlin (2) | O3 Closed | Saw ×2 (1), Secret ×1 (2) |
| none | | | | O4 Open | none |

Order names are their ids 1 to 4 in this order; assertions use ids.

Hooks (`Sales/Hooks.cs`): `CurrentTenant` (scoped, mutable `int? Id`); `TenantFilter(CurrentTenant tenant) : IFilter<ITenantOwned>` returning `e => e.TenantId == tenant.Id`; `DenyCustomers : IAuthorize<Customer>` rejecting with `ProblemKind.Forbidden`; `HookRecorder` (singleton, `List<string> Events`) and `RecordingCustomerFilter(HookRecorder) : IFilter<Customer>` that records `"filter " + string.Join("/", context.Path.Select(h => h.Navigation))` and returns `c => true`; `RootOnlyAddressFilter : IFilter<Address>, IScoped<Address>` scoped `AtRoot()` returning `a => a.City != "Berlin"`; `OpenOrdersOnlyCustomerFilter : IFilter<Customer>` returning `c => c.Orders.Any(o => o.Status == OrderStatus.Open)`; `CustomerAddressFilter : IFilter<Address>, IScoped<Address>` scoped `Via<Customer>(c => c.Address)` returning `a => a.City != "Amsterdam"`.

`Sales/SalesModel.cs` (test helper): `static ApiModel Build(bool scopedAddressFilters = false, Action<EntityBuilder<Customer>>? customer = null, Action<ApiModelBuilder>? extra = null)` registering the four sets, `BaseFilter<ITenantOwned, TenantFilter>()` on `Customer`, `Address`, `OrderLine`, and the navigations `Customer.Address`, `Customer.Orders`, `Order.Customer`, `Order.Lines`, `OrderLine.Order`. `Customer.Note` is deliberately not registered.

- [ ] **Step 1: Create the branch** `git switch -c feature/in-process-api`.

- [ ] **Step 2: Write the test model, seed, hooks and `SalesModel` as specified above.**

- [ ] **Step 3: Write the failing tests** in `GuardGrammarTests.cs`. Both theories run `GuardRewriter.Analyse` on an `Expression<Func<Order, bool>>` with an empty base path against `SalesModel.Build()` and the index of a fresh `SalesContext`.

```csharp
public static TheoryData<string, Expression<Func<Order, bool>>> Rejected()
{
    using var db = SalesDb.CreateSeeded();
    var captured = new Customer();
    var customers = db.NewContext().Customers;                      // captured query of entities
    IQueryable<int> ids = db.NewContext().Customers.Select(c => c.Id); // captured IQueryable of scalars
    Expression<Func<Order, bool>> inner = o => o.Id == 1;
    var o = Expression.Parameter(typeof(Order), "o");
    return new()
    {
        { "EF.Property to an entity", o => EF.Property<Customer>(o, "Customer").Name == "Bob" },
        { "cast to an interface", o => ((INamed)o.Customer!).Name == "Bob" },
        { "cast through object", o => ((Customer)(object)o.Customer!).Name == "Bob" },
        { "collection Count property", o => o.Lines.Count == 1 },
        { "selector that navigates a reference", o => o.Lines.Max(l => l.Order.Customer!.Name) == "Bob" },
        { "entity coalesce", o => (o.Customer ?? captured).Name == "Bob" },
        { "entity passed as argument", o => o.Customer!.Equals(captured) },
        { "entity compared with entity", o => o.Customer == captured },
        { "type test on entity", o => o.Customer is INamed },
        { "entity passed to EF.Property", o => EF.Property<string>(o.Customer!, "Name") == "Bob" },
        { "captured entity set", o => customers.Any(c => c.Id == o.CustomerId) },
        { "captured scalar query", o => ids.Contains(o.Id) },
        { "navigation without binding", o => o.Customer!.Note!.Text == "x" },
        { "invoke", Expression.Lambda<Func<Order, bool>>(Expression.Invoke(inner, o), o) },
        { "block", Expression.Lambda<Func<Order, bool>>(Expression.Block(Expression.Constant(true)), o) },
    };
}

[Theory]
[MemberData(nameof(Rejected))]
public void Rejected_shapes_throw(string shape, Expression<Func<Order, bool>> lambda)
    => Analysing(lambda).Should().Throw<NotSupportedException>(shape);

public static TheoryData<string, Expression<Func<Order, bool>>> Accepted()
{
    int? id = 3;
    var name = "Bob";
    var wanted = new[] { 1, 2 };
    return new()
    {
        { "nullable foreign key against captured", o => o.CustomerId == id },
        { "enum", o => o.Status == OrderStatus.Open },
        { "captured string", o => o.Customer!.Name == name },
        { "string method on reference", o => o.Customer!.Name.StartsWith("B") },
        { "null check", o => o.Customer == null },
        { "two references", o => o.Customer!.Address!.City == "Berlin" },
        { "Any with nested lambda", o => o.Lines.Any(l => l.ProductName == "Saw") },
        { "Count method", o => o.Lines.Count() == 1 },
        { "scalar selector", o => o.Lines.Sum(l => l.Quantity) > 2 },
        { "captured scalar array", o => wanted.Contains(o.Id) },
        { "EF.Functions.Like", o => EF.Functions.Like(o.Customer!.Name, "B%") },
        { "negation and or", o => !(o.Customer!.Age > 35) || o.Status == OrderStatus.Closed },
    };
}

[Theory]
[MemberData(nameof(Accepted))]
public void Accepted_shapes_pass(string shape, Expression<Func<Order, bool>> lambda)
    => Analysing(lambda).Should().NotThrow(shape);

[Fact]
public void Occurrences_follow_their_paths()
    => Analyse(o => o.Customer!.Address!.City == "x" && o.Lines.Any(l => l.Quantity > 1))
        .Should().BeEquivalentTo(new[]
        {
            new Occurrence(typeof(Customer), [new(typeof(Order), "Customer")]),
            new Occurrence(typeof(Address), [new(typeof(Order), "Customer"), new(typeof(Customer), "Address")]),
            new Occurrence(typeof(OrderLine), [new(typeof(Order), "Lines")]),
        });
```

- [ ] **Step 4: Run** `dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*GuardGrammarTests"`. Expected: build failure, `GuardRewriter` not found.

- [ ] **Step 5: Implement `EntityModelIndex`, `Occurrence`, `LambdaGrammar` and `GuardRewriter.Analyse`.**

`Analyse` is an `ExpressionVisitor` that overrides `Visit(Expression?)` to check every node before dispatching, and overrides `VisitExtension`, `VisitInvocation`, `VisitBlock`, `VisitDynamic`, `VisitGoto`, `VisitLabel`, `VisitLoop`, `VisitSwitch`, `VisitTry`, `VisitIndex`, `VisitNew`, `VisitNewArray`, `VisitMemberInit`, `VisitListInit`, `VisitTypeBinary` and `VisitRuntimeVariables` to throw. The grammar, as `LambdaGrammar` encodes it:

- **Node types accepted:** `Lambda` (the root, and nested lambdas only as arguments of accepted `Enumerable` methods), `Parameter` (only parameters bound by an enclosing accepted lambda), `Constant`, `MemberAccess`, `Call`, `Conditional`, `Default`, unary `Not`, `Negate`, `Convert`, `ConvertChecked`, and binary arithmetic, comparison, `AndAlso`, `OrElse`, `Coalesce`.
- **Provenance:** any node whose type is an entity, a sequence of entities, or implements `IQueryable` must be a bound entity parameter or a registered navigation applied to a bound entity expression. Everything else of such a type throws, wherever it appears (constant, closure field, call result, conversion, conditional, coalesce, argument).
- **Members on an entity expression:** classified with `EntityModelIndex.Classify`. `Property` is accepted. `Navigation` is accepted only when `ApiModel` has a binding for (declaring entity, name); it adds an occurrence with the path extended by one hop. `Unmapped` throws.
- **Members on non-entity expressions:** instance and static members of accepted declaring types, closure fields (member access on a `Constant`), and `EF.Functions`.
- **Calls:** methods whose declaring type is `string`, `Math`, `DateTime`, `DateTimeOffset`, `DateOnly`, `TimeOnly`, `TimeSpan`, `Guid`, `Nullable<>` or `DbFunctionsExtensions`; and `Enumerable.Any`, `All`, `Count`, `LongCount`, `Where`, `Select`, `Contains`, `Min`, `Max`, `Sum`, `Average`. No argument may be entity-typed.
- **Nested lambdas:** an entity-typed parameter of a nested lambda is bound at the path of the collection it iterates. A nested lambda whose body is not `bool` (a selector) must not reach a reference navigation; that throws.
- **Entity comparisons:** `Equal`/`NotEqual` with an entity operand is accepted only against a `null` constant.
- **`Convert`:** accepted only when neither the operand type nor the target type is an entity.

- [ ] **Step 6: Run** the class. Expected: all cases pass.

- [ ] **Step 7: Commit** `feat: guard grammar and model index for caller lambdas`.

---

### Task 2: Guarding predicates

**Files:**
- Modify: `src/LittleMonkeyGene.Core/Guards/GuardRewriter.cs` (rewrite half), `Model/EntityBinding.cs`, `Model/EntityBinding{T}.cs`, `Model/NavigationBinding.cs`, `Model/NavigationBinding{TParent,TChild}.cs`
- Create: `src/LittleMonkeyGene.Core/Guards/GuardSession.cs`
- Test: `tests/LittleMonkeyGene.Core.Tests/GuardPredicateTests.cs`

**Interfaces:**
- Consumes: `GuardRewriter.Analyse`, `Occurrence`, `EntityModelIndex` (Task 1).
- Produces:
  - On `EntityBinding`: `internal abstract LambdaExpression? CombineFilters(object predicates)` (null when there are none; otherwise one `Expression<Func<T, bool>>` ANDing them, built with `Expression.Lambda<Func<T, bool>>` in the typed class).
  - On `NavigationBinding`: `internal abstract Expression FilterCollection(Expression collection, LambdaExpression filter)`, returning `Enumerable.Where<TChild>(collection, filter)` with the method taken from a C# expression template in `NavigationBinding<TParent, TChild>`.
  - `internal sealed class GuardSession(ApiModel model, OperationScope scope)` with
    - `void Add(LambdaExpression lambda, IReadOnlyList<NavigationHop> basePath)` (runs `Analyse`, remembers occurrences),
    - `void Touch(Type entityType)` (an entity type the operation reads outside any lambda, such as the root),
    - `Task<Problem?> PrepareAsync(CancellationToken cancellationToken)` (authorizes every touched entity type once with `Operation.Read`, then collects filters once per distinct occurrence through `EntityBinding.CollectFiltersAsync`),
    - `LambdaExpression? FiltersAt(Type entityType, IReadOnlyList<NavigationHop> path)`,
    - `Expression<TDelegate> GuardPredicate<TDelegate>(Expression<TDelegate> lambda, IReadOnlyList<NavigationHop> basePath)`.

Rewrite rules (from the spec's "The rewriter's rules"; `guard(r)` is `r != null && filters(r)`, and is empty when the occurrence has no filters):

- **Collection navigation:** replaced at the node by `FilterCollection(nav, filters)`, before its consumer is rebuilt.
- **Boolean atoms:** in a `bool` lambda body, `AndAlso`, `OrElse` and `Not` are composition; any other `bool` node is an atom. Every reference navigation inside an atom (outside nested lambdas) puts its guard in front: `guard(r1) && guard(r2) && atom`. For a chain `o.Customer.Address`, both hops are guarded, outermost first.
- **Null checks:** `chain == null` becomes `!guards(prefix) || chain == null || !filters(chain)`; `chain != null` becomes `guards(prefix) && chain != null && filters(chain)`, where `prefix` is the chain without its last hop.
- **Nested `bool` lambdas** are atoms of their own, with their own parameter bound at the collection's path.
- **Filter bodies** are inlined by replacing their parameter with the guarded expression, and are not visited again.

- [ ] **Step 1: Write the failing tests.** A helper `Task<int[]> Ids(Expression<Func<Order, bool>> where, int tenant = 1, bool scopedAddressFilters = false, Action<EntityBuilder<Customer>>? customer = null)` builds a service provider (scoped `CurrentTenant` with `Id = tenant`, the hooks scoped), a `GuardSession` over `SalesModel.Build(extra)`, adds the lambda with an empty path, prepares, and returns the sorted ids (passing `scopedAddressFilters` and `customer` through to `SalesModel.Build`; `customer` adds hooks such as `Authorize<DenyCustomers>()` or `Filter<RecordingCustomerFilter>()`) of `context.Orders.Where(session.GuardPredicate(where, []))`.

```csharp
[Fact] public async Task Hidden_reference_does_not_match()                 // unguarded: [2]
    => (await Ids(o => o.Customer!.Name == "Bob")).Should().BeEmpty();

[Fact] public async Task Hidden_reference_behaves_as_missing_under_negation()
    => (await Ids(o => !(o.Customer!.Name == "Bob"))).Should().Equal(1, 2, 3, 4);

[Fact] public async Task Null_check_treats_hidden_as_null()
{
    (await Ids(o => o.Customer == null)).Should().Equal(2, 4);
    (await Ids(o => o.Customer != null)).Should().Equal(1, 3);
}

[Fact] public async Task Chain_guards_every_hop()                           // unguarded: [2, 3]
    => (await Ids(o => o.Customer!.Address!.City == "Berlin")).Should().BeEmpty();

[Fact] public async Task Value_type_member_is_guarded()                     // unguarded: [2, 3]
    => (await Ids(o => o.Customer!.Age > 35)).Should().Equal(3);

[Fact] public async Task Captured_value_and_string_method_are_guarded()
{
    var prefix = "B";
    (await Ids(o => o.Customer!.Name.StartsWith(prefix))).Should().BeEmpty();
}

[Fact] public async Task Collection_is_filtered_inside_any()                 // unguarded: [3]
    => (await Ids(o => o.Lines.Any(l => l.ProductName == "Secret"))).Should().BeEmpty();

[Fact] public async Task Collection_is_filtered_inside_count()              // unguarded: [1, 2]
    => (await Ids(o => o.Lines.Count() == 1)).Should().Equal(1, 3);

[Fact] public async Task Reference_inside_nested_lambda_is_guarded()
    => (await Ids(o => o.Lines.Any(l => l.Order.Customer!.Name == "Bob"))).Should().BeEmpty();

[Fact] public async Task Other_tenant_sees_its_own()
    => (await Ids(o => o.Customer!.Name == "Bob", tenant: 2)).Should().Equal(2);

[Fact] public async Task Denied_type_inside_lambda_rejects_the_operation()  // PrepareAsync returns Forbidden
[Fact] public async Task Type_not_touched_is_not_authorized()               // DenyCustomers + o => o.Status == Open: no problem
[Fact] public async Task Scoped_filter_follows_the_place()
{
    // scopedAddressFilters: SalesModel.Build adds ScopedFilter<RootOnlyAddressFilter>() and ScopedFilter<CustomerAddressFilter>() on Address
    (await Ids(o => o.Customer!.Address!.City == "Berlin", tenant: 2, scopedAddressFilters: true)).Should().Equal(2);  // root-only filter not applied here
    (await Ids(o => o.Customer!.Address!.City == "Amsterdam", scopedAddressFilters: true)).Should().BeEmpty();           // the Via filter is
}
[Fact] public async Task Filter_is_collected_once_per_place()
    // RecordingCustomerFilter on Customer; o => o.Customer!.Name == "a" || o.Customer!.Age > 1 || o.Lines.Any(l => l.Order.Customer!.Age > 1)
    // HookRecorder.Events: exactly ["filter Customer", "filter Lines/Order/Customer"] in any order
[Fact] public async Task Guarded_predicate_is_one_query()                   // log commands: exactly one
[Fact] public async Task Filter_that_navigates_is_inlined_once()
    // customer: Filter<OpenOrdersOnlyCustomerFilter> returning c => c.Orders.Any(o => o.Status == OrderStatus.Open)
    // o => o.Customer!.Name == "Cid": empty (Cid has no open order); completes, so the inlined body was not rewritten again
```

- [ ] **Step 2: Run** `--filter-class "*GuardPredicateTests"`. Expected: build failure, `GuardSession` not found.

- [ ] **Step 3: Implement** the binding members, `GuardSession` and the rewrite half of `GuardRewriter` as specified above. The rewrite is a second visitor over an already analysed lambda; `GuardPredicate` returns `lambda.Update(newBody, lambda.Parameters)`.

- [ ] **Step 4: Run** the class, then the whole Core test project. Expected: all pass; `dotnet build` shows 0 warnings.

- [ ] **Step 5: Commit** `feat: place filters and read authorization inside caller predicates`.

---

### Task 3: Guarding ordering keys and the key order

**Files:**
- Modify: `src/LittleMonkeyGene.Core/Guards/GuardRewriter.cs`, `Guards/GuardSession.cs`, `Model/EntityBinding{T}.cs`
- Test: `tests/LittleMonkeyGene.Core.Tests/GuardOrderingTests.cs`

**Interfaces:**
- Consumes: `GuardSession` (Task 2).
- Produces:
  - `internal readonly record struct GuardedKey(Expression Body, Expression? Visible)` and `GuardedKey GuardSession.GuardKey(LambdaExpression key, IReadOnlyList<NavigationHop> basePath)`. `Visible` is the conjunction of the guards of every reference in the key outside nested lambdas, or null when there are none. Collections in the key are filtered as in Task 2; a nested selector that reaches a reference has already been rejected by `Analyse`.
  - `internal static class KeyOrdering` with `static IOrderedQueryable<T> OrderByKey<T>(IQueryable<T> source, IReadOnlyList<string> keyNames)` and `static IOrderedQueryable<T> ThenByKey<T>(IOrderedQueryable<T> source, IReadOnlyList<string> keyNames)`, ordering by `EF.Property<object>(e, name)` for each key name; the `EF.Property<object>` method comes from a C# expression template.

How a typed ordering step uses `GuardedKey` (Task 4 implements the step; this task's tests build it by hand): when `Visible` is not null, the step first orders by `Expression.Lambda<Func<T, int>>(Condition(Visible, 0, 1), param)`, then by `key.Update(Condition(Visible, Body, Default(typeof(TKey))), params)`. Hidden and missing references therefore sort last, whatever the provider does with `NULL`.

- [ ] **Step 1: Write the failing tests** with a helper that applies one ascending, guarded key to `context.Orders` for tenant 1, then `ThenBy(o => o.Id)` so ties are deterministic, and returns the ids in order:

```csharp
[Fact] public async Task Hidden_reference_sorts_last_and_reveals_nothing()
{
    // Ann 30 (1), Cid 50 (3), then Bob hidden (2) and O4 missing (4). Unguarded, 2 (Bob, 40) would sit between 1 and 3.
    (await Ordered(o => o.Customer!.Age)).Should().Equal(1, 3, 2, 4);
}

[Fact] public async Task String_key_is_guarded()
    => (await Ordered(o => o.Customer!.Name)).Should().Equal(1, 3, 2, 4);

[Fact] public async Task Key_without_references_has_no_visibility_rank()   // GuardKey(o => o.Status).Visible is null

[Fact] public async Task Collection_in_key_is_filtered()
    => (await Ordered(o => o.Lines.Count())).Should().Equal(2, 4, 1, 3);   // counts: O2 0 (Drill hidden), O4 0, O1 1, O3 1 (Secret hidden)

[Fact] public async Task Key_order_follows_primary_key()
    // KeyOrdering.OrderByKey(context.Orders, ["Id"]) with Skip(1).Take(2): ids [2, 3]; one command logged
```

- [ ] **Step 2: Run** `--filter-class "*GuardOrderingTests"`. Expected: build failure.

- [ ] **Step 3: Implement** `GuardKey` and `KeyOrdering` as specified.

- [ ] **Step 4: Run** the class and the whole project. Expected: all pass, 0 warnings.

- [ ] **Step 5: Commit** `feat: guard ordering keys`.

---

### Task 4: The typed API: callers, operations and root queries

**Files:**
- Create: `src/LittleMonkeyGene.Core/InProcess/IApi.cs`, `Api.cs`, `ApiCaller.cs`, `ApiQuery.cs`, `QueryStep.cs`, `ApiResult.cs`, `ICallerContext.cs`, `CallerContextRegistration.cs`, `OperationRunner.cs`, `InProcessApiServiceCollectionExtensions.cs`
- Modify: `src/LittleMonkeyGene.Core/Model/ApiModel.cs`, `Model/ApiModelBuilder.cs`, `Model/QueryOperators.cs`
- Test: `tests/LittleMonkeyGene.Core.Tests/InProcessApiTests.cs`; add `Tenant` record and `TenantContext` to `Sales/Hooks.cs`

**Interfaces:**
- Consumes: `GuardSession`, `GuardKey`, `KeyOrdering` (Tasks 2 and 3).
- Produces (public unless noted):

```csharp
public interface IApi<TContext> where TContext : DbContext
{
    ApiCaller<TContext> For(ClaimsPrincipal user);
}

public sealed class ApiCaller<TContext> where TContext : DbContext
{
    public ApiCaller<TContext> With<TValue>(TValue value) where TValue : notnull;
    public ApiQuery<T> Query<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>() where T : class;
    public Task<ApiResult<T>> InsertAsync<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(T item, CancellationToken cancellationToken = default) where T : class; // Task 6
}

public sealed class ApiQuery<T> where T : class
{
    public ApiQuery<T> Where(Expression<Func<T, bool>> predicate);
    public ApiQuery<T> OrderBy<TKey>(Expression<Func<T, TKey>> key);
    public ApiQuery<T> OrderByDescending<TKey>(Expression<Func<T, TKey>> key);
    public ApiQuery<T> ThenBy<TKey>(Expression<Func<T, TKey>> key);
    public ApiQuery<T> ThenByDescending<TKey>(Expression<Func<T, TKey>> key);
    public ApiQuery<T> Skip(int count);
    public ApiQuery<T> Take(int count);
    public Task<ApiResult<IReadOnlyList<T>>> ToListAsync(CancellationToken cancellationToken = default);
    public Task<ApiResult<T?>> FirstOrDefaultAsync(CancellationToken cancellationToken = default);
    public Task<ApiResult<int>> CountAsync(CancellationToken cancellationToken = default);
    public Task<ApiResult<bool>> AnyAsync(CancellationToken cancellationToken = default);
    // Select / SelectMany: Task 5
}

public readonly struct ApiResult<T>
{
    public bool IsSuccess { get; }
    public Problem? Problem { get; }
    public T Value { get; }   // throws InvalidOperationException when !IsSuccess, including default(ApiResult<T>)
}

public interface ICallerContext<in TValue>
{
    ValueTask Apply(TValue value, CancellationToken cancellationToken);
}

// ApiModelBuilder
public ApiModelBuilder CallerContext<TValue, TClass>(bool optional = false)
    where TValue : notnull where TClass : class, ICallerContext<TValue>;

public static class InProcessApiServiceCollectionExtensions
{
    public static IServiceCollection AddInProcessApi<TContext>(this IServiceCollection services) where TContext : DbContext;
}
```

Behaviour the tests pin:

- **Query description:** immutable; every method returns a new `ApiQuery<T>`. `OrderBy*` replaces any earlier ordering; `ThenBy*` without an ordering throws `InvalidOperationException`. Each ordering step is a `QueryStep` subclass generic over `<T, TKey>` that keeps the caller's lambda and applies itself through `GuardKey`, closed at the call site (Task 3's rank-then-key form).
- **`With`:** records the value with `typeof(TValue)` as its static type. A second `With` of the same static type throws `InvalidOperationException`. `With<ClaimsPrincipal>` throws (the user is set by `For`).
- **Running one terminal call** (`OperationRunner<TContext>`), in this order, before any hook runs:
  1. create an async scope from `IServiceScopeFactory`;
  2. resolve the `DbContext`: `IDbContextFactory<TContext>` from the scope when registered (the runner disposes that context), otherwise `TContext` from the scope;
  3. analyse every lambda of the query (grammar violations throw here);
  4. apply the caller context classes: those registered for `ClaimsPrincipal` first, then each `With` value in chain order; for one value type, classes in order of full type name. A `With` value whose static type has no registration throws `InvalidOperationException`;
  5. every non-optional registered class must have been applied at least once, else `InvalidOperationException` naming the class;
  6. build `OperationScope(scope.ServiceProvider, db, user)` and a `GuardSession`; touch the root type; prepare (a problem ends the call as `ApiResult` failure);
  7. build the query: `db.Set<T>()`, `AsNoTracking`, root filters through `ApplyFilters`, each guarded `Where`, ordering, then paging. `Skip`, `Take` and `FirstOrDefaultAsync` append `KeyOrdering` as the last ordering (`OrderByKey` when the caller gave none), so pages are stable.
- **`AddInProcessApi<TContext>`:** `TryAddSingleton<ApiPipeline>()` and `TryAddSingleton<IApi<TContext>>(sp => new Api<TContext>(...))`. It does not register `ApiModel`; the caller does (by hand here, generated in Part 2).

Test setup: `ServiceCollection` with `AddDbContext<SalesContext>(o => o.UseSqlite(db.ConnectionString))`, scoped `CurrentTenant`, the Sales hooks scoped, singleton `HookRecorder`, singleton `SalesModel.Build(b => b.CallerContext<Tenant, TenantContext>())`, `AddInProcessApi<SalesContext>()`. `Tenant` is `sealed record Tenant(int Id)`; `TenantContext(CurrentTenant current) : ICallerContext<Tenant>` sets `current.Id`, and throws `InvalidOperationException` when `Id` is not positive.

- [ ] **Step 1: Write the failing tests:**

```csharp
[Fact] public async Task Tenant_comes_from_with()
{
    var result = await Api().For(User).With(new Tenant(1)).Query<Customer>().OrderBy(c => c.Name).ToListAsync(Ct);
    result.Value.Select(c => c.Name).Should().Equal("Ann", "Cid");
}

[Fact] public async Task Navigating_predicate_is_guarded_end_to_end()
    => (await Api().For(User).With(new Tenant(1)).Query<Order>().Where(o => o.Customer!.Name == "Bob").CountAsync(Ct))
        .Value.Should().Be(0);

[Fact] public async Task Missing_required_value_throws_before_any_hook()
{
    var call = () => Api().For(User).Query<Customer>().ToListAsync(Ct);
    await call.Should().ThrowAsync<InvalidOperationException>().WithMessage("*TenantContext*");
    Recorder.Events.Should().BeEmpty();                          // RecordingCustomerFilter registered in this test
}

[Fact] public async Task Context_for_the_user_satisfies_a_required_class()
    // a TenantFromClaim : ICallerContext<ClaimsPrincipal>, ICallerContext<Tenant> reading claim "tenant"; For(user with tenant=1) alone works
[Fact] public async Task Optional_context_may_be_left_out()                // CallerContext<Tenant, TenantContext>(optional: true): no throw
[Fact] public async Task Value_without_context_class_throws()              // With(42): InvalidOperationException
[Fact] public void Same_value_type_twice_throws()                          // With(new Tenant(1)).With(new Tenant(2))
[Fact] public async Task Failing_apply_throws()                            // With(new Tenant(0))
[Fact] public async Task Surrounding_scope_is_not_inherited()
    // outer scope: CurrentTenant.Id = 2; inside it Api().For(User).With(new Tenant(1)) returns Ann, Cid
[Fact] public async Task Parallel_operations_do_not_share_state()
    // Task.WhenAll of tenant 1 and tenant 2 customer reads, 20 times each: always [Ann, Cid] and [Bob]
[Fact] public async Task Denied_read_is_a_problem()                        // DenyCustomers: !IsSuccess, Problem.Kind Forbidden
[Fact] public async Task Denied_type_inside_predicate_is_a_problem()       // Query<Order>().Where(o => o.Customer!.Name == "x") with DenyCustomers
[Fact] public void Default_result_is_not_a_success()
{
    var result = default(ApiResult<int>);
    result.IsSuccess.Should().BeFalse();
    ((Func<int>)(() => result.Value)).Should().Throw<InvalidOperationException>();
}
[Fact] public async Task Paging_is_stable_and_filtered_first()
    // Query<Order>().Skip(1).Take(2): ids [2, 3]; Query<OrderLine>().Take(1) for tenant 1: the Hammer line
[Fact] public async Task First_or_default_without_rows_is_success_with_null()
[Fact] public async Task Results_are_not_tracked()                        // a second operation sees no change after editing a returned entity
[Fact] public async Task Context_factory_is_used_when_registered()
    // AddDbContextFactory instead of AddDbContext: the read works; the factory's context is disposed (a test factory records Dispose)
[Fact] public async Task Captured_query_of_another_context_throws()
{
    await using var other = Db.NewContext();
    IEnumerable<int?> ids = other.Customers.Select(c => (int?)c.Id);
    var call = () => Api().For(User).With(new Tenant(1)).Query<Order>().Where(o => ids.Contains(o.CustomerId)).ToListAsync(Ct);
    await call.Should().ThrowAsync<InvalidOperationException>();       // EF: multiple context instances; v1 relies on this
}
[Fact] public void Then_by_without_order_throws()
```

- [ ] **Step 2: Run** `--filter-class "*InProcessApiTests"`. Expected: build failure, `IApi` not found.

- [ ] **Step 3: Implement** the types and the runner as specified. `ApiResult<T>` keeps a private `bool` set only by its internal factories `Success(T)` and `Failure(Problem)`.

- [ ] **Step 4: Run** the class and the whole solution (`dotnet test`). Expected: all pass, 0 warnings.

- [ ] **Step 5: Commit** `feat: typed in-process API with caller contexts`.

---

### Task 5: Hops with `Select` and `SelectMany`

**Files:**
- Modify: `src/LittleMonkeyGene.Core/InProcess/ApiQuery.cs`, `InProcess/QueryStep.cs`, `Model/NavigationBinding.cs`, `Model/NavigationBinding{TParent,TChild}.cs`
- Test: `tests/LittleMonkeyGene.Core.Tests/InProcessHopTests.cs`; one new case in `ReadPipelineTests.cs`

**Interfaces:**
- Consumes: Task 4's `ApiQuery<T>`, `OperationRunner`.
- Produces:

```csharp
public ApiQuery<TChild> Select<[DynamicallyAccessedMembers(Trimming.EntityMembers)] TChild>(Expression<Func<T, TChild?>> navigation) where TChild : class;
public ApiQuery<TChild> SelectMany<[DynamicallyAccessedMembers(Trimming.EntityMembers)] TChild>(Expression<Func<T, IEnumerable<TChild>>> navigation) where TChild : class;
```

Rules:

- The lambda body must be a member access on the lambda's parameter that names a registered navigation of `T`; anything else throws `NotSupportedException`. A second hop throws `NotSupportedException` ("one navigation hop is supported"). A hop after ordering or paging throws `InvalidOperationException`.
- The query becomes: parents (root filters, the parent's guarded `Where`s) → hop through `NavigationBinding.Navigate` → `TChild` filters at the path `[hop]` → `TChild`'s guarded `Where`s with base path `[hop]` → ordering and paging. The target type is touched for authorization.
- **No nulls:** `NavigationBinding<TParent, TChild>.Navigate` appends `Where(c => c != null)` after a reference `Select` (expression built in the typed class). This also changes the protocol pipeline's reference hop, as the spec requires.

- [ ] **Step 1: Write the failing tests:**

```csharp
[Fact] public async Task Reference_hop_gives_one_per_parent_without_nulls()
    => (await Names(q => q.Query<Order>().Select(o => o.Customer)))   // tenant 1: O1 Ann, O3 Cid; O2 hidden, O4 missing
        .Should().Equal("Ann", "Cid");

[Fact] public async Task Reference_hop_keeps_duplicates()
    // add a second open order for Ann in the test; Query<Order>().Where(o => o.Status == OrderStatus.Open).Select(o => o.Customer): ["Ann", "Ann"]

[Fact] public async Task Collection_hop_is_filtered_at_its_place()
    => (await Products(q => q.Query<Order>().Where(o => o.Id == 3).SelectMany(o => o.Lines)))
        .Should().Equal("Saw");

[Fact] public async Task Where_after_hop_is_guarded_at_the_hop_path()
    // Query<Order>().SelectMany(o => o.Lines).Where(l => l.Order.Customer!.Name == "Bob"): empty for tenant 1
[Fact] public async Task Hop_target_is_authorized()                        // DenyCustomers + Select(o => o.Customer): Forbidden
[Fact] public void Second_hop_throws()
[Fact] public void Hop_after_ordering_throws()
[Fact] public void Non_navigation_lambda_throws()                           // Select(o => o.Customer!.Address)
```

In `ReadPipelineTests`: `Reference_navigation_never_yields_null`, reading `Orders`/`Customer` through `ApiPipeline.ReadAsync` on the Sales model returns no `null` item.

- [ ] **Step 2: Run** `--filter-class "*InProcessHopTests"`. Expected: build failure, `Select` not found.

- [ ] **Step 3: Implement** the hop as specified.

- [ ] **Step 4: Run** `dotnet test`. Expected: all pass, 0 warnings.

- [ ] **Step 5: Commit** `feat: navigation hops in the in-process API`.

---

### Task 6: Insert, and the item-only rule

**Files:**
- Modify: `src/LittleMonkeyGene.Core/InProcess/ApiCaller.cs`, `Model/EntityBinding{T}.cs`
- Test: `tests/LittleMonkeyGene.Core.Tests/InProcessInsertTests.cs`; one new case in `InsertPipelineTests.cs`

**Interfaces:**
- Consumes: `OperationRunner` (Task 4), `EntityBinding<T>.InsertAsync` (existing).
- Produces: `ApiCaller<TContext>.InsertAsync<T>(T item, CancellationToken)` returning `ApiResult<T>`; success carries the inserted item with database-generated values.

Item-only rule, in `EntityBinding<T>.InsertAsync`, after the type check and before authorization: for each entry in `db.Entry(entity).Navigations` whose target entity type is not owned, a reference with a non-null value, or a collection with at least one element, ends the insert with `ProblemKind.Invalid` and the message `"An item for '{SetName}' must not carry related entities; set the foreign key instead (navigation '{name}')."`. An empty initialised collection passes. Reading `db.Entry` must not leave the item tracked when the insert is rejected.

- [ ] **Step 1: Write the failing tests:**

```csharp
[Fact] public async Task Insert_runs_the_pipeline()
    // With(new Tenant(1)).InsertAsync(new OrderLine { OrderId = 1, ProductName = "Nail", Quantity = 3, TenantId = 1 }):
    // IsSuccess, Value.Id > 0, and a later Query<OrderLine>() for tenant 1 contains "Nail"

[Fact] public async Task Item_with_related_entity_is_rejected_and_nothing_is_written()
{
    var customer = (await Caller(1).Query<Customer>().Where(c => c.Name == "Ann").FirstOrDefaultAsync(Ct)).Value!;
    var result = await Caller(1).InsertAsync(new Order { Customer = customer, Status = OrderStatus.Open }, Ct);
    result.Problem!.Kind.Should().Be(ProblemKind.Invalid);
    (await Caller(1).Query<Customer>().CountAsync(Ct)).Value.Should().Be(2);
    (await Caller(1).Query<Order>().CountAsync(Ct)).Value.Should().Be(4);
}

[Fact] public async Task Empty_collection_is_allowed()                       // new Order { CustomerId = 1, Lines = [] }: success
[Fact] public async Task Missing_required_value_throws_on_insert()
[Fact] public async Task Rejected_insert_is_a_problem()                      // a validator on OrderLine rejecting Quantity <= 0: Problem Invalid
```

In `InsertPipelineTests`: `Item_with_related_entity_is_rejected` through `ApiPipeline.InsertAsync` (a `Product` with a `Category` object) returns `ProblemKind.Invalid`, so the protocol adapters get the same rule.

- [ ] **Step 2: Run** `--filter-class "*InProcessInsertTests"`. Expected: build failure, `InsertAsync` not found on `ApiCaller`.

- [ ] **Step 3: Implement** `InsertAsync` through `OperationRunner` and the item-only rule.

- [ ] **Step 4: Run** `dotnet test`. Expected: all pass, 0 warnings. If an existing insert test fails because it inserts a graph, change that test to use a foreign key and say so in the commit message.

- [ ] **Step 5: Update the documentation.** In the vault's `In-Process API Design.md`, add an "Implementation status" table (Part 1 built: rewriter, typed API, caller contexts by hand, hops, insert; Part 2 not built). In `Hook Pipeline Design.md`, update the row "Typed in-process API, and filters inside predicates and orderings" and the "Where filters apply" row for predicates to say the core rewriter is built and the adapters still have to use it. Record anything the implementation had to bend in `docs/in-process-api-findings.md` (same form as `docs/spike-3-findings.md`).

- [ ] **Step 6: Commit** `feat: in-process insert and the item-only rule` (repository files only; the vault is a separate repository).
