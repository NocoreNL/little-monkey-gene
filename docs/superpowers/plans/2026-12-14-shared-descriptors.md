# Shared Entity-Set Descriptors Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Core owns one typed descriptor family and one erased entity-set facade over `IApiCaller`, both adapters use it, and the write rules are decided once on `ExposedProperty` (issue #35).

**Architecture:** today each adapter builds its own copy of the descriptors from the generated `EntityTable<TContext>`, and each has its own bridge from untyped input to typed `IApiCaller` calls. After this plan:
- **The descriptor family.** A new Core folder `Sets` holds `EntitySet`/`EntitySet<T>`, `EntityProperty`/`EntityProperty<T>`/`EntityProperty<T,TValue>`, `EntityNavigation`/`EntityNavigation<TParent>`, `EntityReference<TParent,TChild>` and `EntityCollection<TParent,TChild>`. It also holds the two visitors that close a type, the builder `EntitySets`, and (Task 7) `EntityKeys.Pack`.
- **The protocol.** Each adapter plugs in one `AdapterProtocol`, which converts values and makes the bad-value and the not-a-collection exceptions.
  - `ODataProtocol` delegates to the existing `ValueConverter`, and `GraphQLProtocol` to `GraphQLValueConverter`.
  - Ordering stays on the property: OData's `Order<TRoot>(query, path, …)` and `OrderingKey<TRoot>(path, …)`.
  - GraphQL orders with `Order<T>(query, EntitySet<T>.Identity, …)`. `Identity` is a cached `e => e` lambda, so the path-less overload goes. Only the expression's shape changes; the SQL does not.
  - The by-name lookup with its `$orderby:` message moves into OData's `OrderByTranslator`.
- **Two lookups, two names.** The set-level lookup returns every descriptor of the entry, so it is named `Descriptor(name)` / `NavigationDescriptor(name)`. It cannot then be confused with `ODataSchema.Property(set, name)` / `Navigation(set, name)`, which return only what is exposed. Body reading must keep using the exposed-only lookup, because that is what stops a body from writing an unexposed property.
- **The protocol side tables stay in the adapters.**
  - OData keeps `ODataSchema`, which maps an EDM set to a Core `EntitySet` and holds the EDM model. It stays on the covariant `ExposedModel<IPropertyDescriptor, INavigationDescriptor>`, so `EdmModelFactory`, `CapabilityAnnotations` and `ODataExposureRules` keep their signatures.
  - GraphQL keeps `GraphQLSchemaModel`'s field records, plus a new `GraphQLSetAccess<T>`. It holds `where` translation, keyset pages and counts, and until Task 7 the write bridge too.
- **The write facade (Tasks 7–8, last and reviewed on its own).** `EntitySet` erases the writes: `CreateItem`, `InsertAsync`, `UpdateAsync` (with `PropertyChange`s), `DeleteAsync` and `FindAsync`, and it takes over `WithoutNavigations`.
  - The OData visitors `Inserter`, `Updater`, `Deleter`, `KeyReader` and `KeyValue` go.
  - Reads that need `ApiQuery<T>` close `T` with Core's `IEntitySetVisitor<TResult>`/`IEntityNavigationVisitor<TParent,TResult>`: `PathWalker`, `ExpandTranslator`, `OperationHandler.Composed`/`EntityResult`, `ReadBack` and GraphQL's `OperationResolver.Composed`.
- **Built once per adapter, not once per table.** Each adapter builds its sets from the one `EntityTable<TContext>` with its own protocol. The issue says "built once per `EntityTable` and shared", but one shared instance would need the protocol passed into every `Literal`/`ClrValue` call. Core's `KeyPredicate.Of` calls `IPropertyDescriptor.Literal` with no protocol to pass, and the adapters' translators would all have to thread one through. Two small instances per table are the cheaper shape.
  - `EntitySets.Build` cannot keep the builders' static singleton visitors, because each visitor now carries the protocol. It makes one set visitor per call, and one property and one navigation visitor per entity type.
- **Key order rule:** a key is packed in the order of the EF Core primary key (`ExposedEntity.Keys`).
  - That is already the EDM key order (`EdmModelFactory` adds keys from `entity.Keys`) and GraphQL's `Entity.Keys` order.
  - A key given by name (an OData `KeySegment`) is matched by name onto that order.
  - `EntityKeys.Pack` gives one value, or an `object[]` for a composite key.
- **Create rule (OData's).** `EntitySet<T>.CreateInstance` is the factory (`entry.CreateInstance ?? entry.Create?.Compile()`). `CreateExpression` is the body of `Create` only when it is a parameterless `new T()`, and `null` otherwise. `EntitySet<T>` also keeps the raw `Create`.
  - A factory that is not `new T()` still inserts, but cannot be projected. OData refuses `$expand` into such a type, as today. GraphQL leaves the set out with its existing "cannot be projected" warning, as it does for a set without a factory.
  - Why this rule:
    - `EntitySetEntry<T>` is public, and its doc allows any "expression creating a new, empty entity".
    - The generator only ever emits `new T()` or `null` (`TableEmitter.AppendEntity`), so only hand-written entries reach this case.
    - Throwing in a shared descriptor would break a working OData host.
    - GraphQL cannot read a set it cannot project, so "left out with a warning" is what it already does for a set without a factory.
- **Write rules.** `ExposedProperty` gets `CanInsert` and `CanUpdate`, computed once in `ExposedModelBuilder` next to `IsSetByServer`. `CanUpdate` is about the **primary** key (`ExposedProperty.IsKey`).
  - `Writes/WriteRules` holds `IsSetByServer(IProperty)` and `UpdateRefusal(IProperty)`.
  - `UpdateRefusal` keeps EF's `IsKey()` (any key, alternate keys included), which is exactly `ChangeOperation<T>`'s refusal today. `ChangeOperation<T>.Unchangeable` and `ReplaceOperation<T>.Copy` use it, unchanged in effect.
  - So an alternate-key property is still offered by GraphQL's update input and read from an OData PATCH body, and Core still refuses the change with "it is part of the key", as today.
  - `InsertOperation<T>` refuses no value. It only resets unset `OnAdd` values before each attempt, so it has no rule to share and is not touched.

Side by side, today:

| Part | Identical | Differs, and why |
|---|---|---|
| Property `{T,TValue}` | template, get, set, `CanProject` rule, `Access`, `Literal` via `Literals.Of`, `Get`/`Set`, value message text | converter (`ValueConverter`: `ODataEnumValue`, enum numbers, flags; `GraphQLValueConverter`: GraphQL or CLR enum names only); exception (`ODataRequestException.BadRequest` / `GraphQLBadRequestException`); OData adds `IsValueType`, `DefaultValue` (PUT defaults), `GetBoxed`, path-based `Order<TRoot>`/`OrderingKey<TRoot>`; GraphQL has path-less `Order(ApiQuery<T>)` and `IGraphQLProperty.GetValue`/`ClrValue` |
| Reference / Collection | template, `Access`, `Any`/`All` via `CollectionQuantifier` | OData compiles the template when no getter is given (the builder always gives one), has `ReferencePath` and the `AcceptAsync`/`Accept` visitors; GraphQL computes `CanProject` (`IsSettableRead`); not-a-collection text (`$filter: the navigation …` / `The navigation …`) |
| Entity set | name, typed property and navigation dictionaries, unique-name check, `FindProperty`/`FindNavigation` | create rule; OData `CanExpand`, by-name `Order`/`OrderingKey`, `CannotCreate`; GraphQL `ListAsync`/`CountAsync`/`Where`/`FindAsync`/`CreateItem`/`InsertAsync`/`UpdateAsync`/`DeleteAsync`/`WithoutNavigations` |
| Builder | the same three visitors over `EntitySetEntry<T>`, word for word | none |
| Exposure | both call `ExposedModelBuilder` | type arguments and rules (EDM types vs GraphQL scalars, names, `CanProject`); these rules are protocol and stay |
| Key packing | one value or an array | OData `ODataSchema.KeyOf` (EF order, by name, converting), `InsertHandler.Key` and `ExpandLinks.KeySegment` (EDM order = EF order), `ReadHandler.ByKey` (URL `KeySegment` order); GraphQL `GraphQLEntitySet<T>.KeyOf`, `OperationInputs.KeyOf` (`Entity.Keys`, EF order) |
| Write rules | — | OData insert ignores `!CanWrite || IsSetByServer || IsConcurrencyToken`, update ignores that plus the EDM (primary) key and `ValueGenerated != Never`; GraphQL insert takes `CanWrite && !IsSetByServer && !token`, update `CanWrite && !IsPrimaryKey && ValueGenerated == Never && !token`; Core refuses any key (`IsKey()`), token, generated |

**Tech Stack:** C# / .NET 11, EF Core, ODataLib, Hot Chocolate, xUnit with AwesomeAssertions, SQLite test databases.

**Spec:** GitHub issue #35 and its comment (`gh issue view 35 -R NocoreNL/little-monkey-gene --comments`). The shared brief is `/tmp/lmg-brief.md`. #32, #33 (Core folder layers) and #34 (operation results read once, `WithoutNavigations`) have landed.

## Global Constraints

- Behaviour does not change, except for these candidate changes. Each needs the owner's approval and each is pinned by a test. Each says what to do instead if it is rejected.
  1. **GraphQL create rule (Task 4).** A hand-written `EntitySetEntry<T>` whose `create` is not a parameterless `new T()` no longer throws `ArgumentException` at startup. The set is left out with the existing warning "Entity type X has no constructor without parameters that the generated code can call, so it cannot be projected; entity set 'S' is left out."
     - If rejected: `GraphQLExposureRules.CheckSet` throws today's `ArgumentException` (`$"'{set.Create}' must call the parameterless constructor of {T}."`, parameter `create`), but only when `set.Create is not null && set.CreateExpression is null`. A factory-only entry (no `Create`) keeps today's warning.
  2. **More startup warnings with change 1 (Task 4).** When such a set is left out, every navigation into it is left out too, each with "Navigation 'N' of entity type X leads to Y, which is not in the GraphQL schema; it is left out." Today startup threw instead. This goes with change 1: rejecting 1 rejects 2.
  3. **GraphQL update input with computed SQL (Task 1).** A property with `HasComputedColumnSql` whose `ValueGenerated` was set back to `Never` leaves GraphQL's update input, as OData already ignores it on update.
     - If rejected: `CanUpdate` drops the `!IsSetByServer` term, and OData's update check adds `|| IsSetByServer` back locally.
  4. **OData key part order (Task 8).** Every key from a URL is taken in primary-key order instead of URL order: read by key, navigation paths (`PathWalker`), bound operations through paths, read-backs after insert and update, PATCH/PUT/DELETE. For a composite key written out of order:
     - (a) the SQL text joins the parts in another order, but the rows are the same;
     - (b) when two parts are both bad values, the `400` names the first in primary-key order, not the first in the URL.
     - If rejected: `ODataSchema.KeyParts` keeps `key.Keys` order, and `KeyOf` alone reorders, as today.
  5. **GraphQL internal key exception (Task 7).** A key part without a value is an `InvalidOperationException` ("The key of 'S' has no value for 'P'.") instead of GraphQL's `ArgumentException`. The `Typed` check that a key property belongs to the set (unreachable: keys come from the set's own `Entity.Keys`) goes. OData is unchanged. Neither case can be reached from a request; both are `INTERNAL`.
     - If rejected: `EntityKeys.Pack` takes an exception factory, and GraphQL passes its `ArgumentException`.
- Not a change: GraphQL's update converts its values inside the `OperationGate.RunAsync` lambda, as today, so the order of a bad value against the operation lock stays the same.
- `[DAM]` stands for `[DynamicallyAccessedMembers(Trimming.EntityMembers)]`.
- No `MakeGenericType`, `MakeGenericMethod` or request-time reflection. A type is closed only by a visitor. Every entity type parameter carries `[DAM]`, on the classes and on the visitor methods. Trim and AOT analysis stays clean, and warnings are errors.
- Everything new is `internal`. The public entries (`EntitySetEntry<T>` and the rest) are unchanged. Every public and internal member has a complete XML doc comment in the project's voice. Update the doc comments this invalidates: `ODataSchema`, `GraphQLSchemaModel`, the handlers and resolvers, `ExposedProperty`, `ChangeOperation<T>` and `ReplaceOperation<T>`.
- The new Core folder `Sets` gets its own layer after `InProcess` in `tests/LittleMonkeyGene.Core.Tests/Architecture/CoreFolderDependencyTests.cs`. No new known upward edge is added.
- **Fixture identity.** `ODataSchema.Entity` matches a set by reference (`FindSet(set.ClrType) == set`), and GraphQL's schema model holds the instances it was built from. So every test fixture exposes `Entries` and one static `Sets` built once from them. Schema and model builders take that `Sets` list. Typed access casts `Sets[i]` or uses `schema.FindSet`, never a fresh `EntitySets.Of(entry, …)`.
- Tests use AwesomeAssertions only. No test is weakened. Every test a task deletes is listed by name, as moved (named target), merged, or obsolete (with the reason).
- CI: `.github/workflows/ci.yml` `--minimum-expected-tests` is the total from the final full run minus 10, and the comment above it is updated. Lowering it is allowed only by the deletions this plan lists.
- Commits: lowercase area prefix and a present-tense outcome sentence. The body explains why and ends with `Part of #35` (Task 8: `Fixes #35`), then a blank line and `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. Do not push.
- Every task ends green: `dotnet build` with zero warnings, then `dotnet test` for the touched projects (the full solution in Tasks 6 and 8). Report the exact pass/fail/total counts.

## Review Focus

- **Protocol conversion everywhere.** OData literals, key parts and body values go through `ODataProtocol` (enum numbers, `ODataEnumValue`, flags). GraphQL's go through `GraphQLProtocol` (enum names only). The internal test overloads take entries, and each adapter builds them with its own protocol. Pinned by `ODataProtocolTests`, `GraphQLProtocolTests`, `FilterTranslatorTests`, GraphQL `WhereTests`/`ScalarTests`/`CursorTests`.
- **A body cannot write what is not exposed.** `ResourceReader` reads through `ODataSchema.Property` (exposed only), never `EntitySet.Descriptor`. Pinned by `InsertTests.Bad_bodies_are_400_naming_the_property` (its "not a property of" case) and `HiddenPropertyTests`.
- **Write rules.** Defaults, update-only generated values, tokens, generated keys, setter-less properties and alternate keys are treated as today on insert, PATCH, PUT and in the GraphQL input types. Pinned by Task 1's tests, the `Database_default_*`/`Generated_*`/`Read_only_*` tests of OData `InsertTests`/`PatchTests`/`PutTests`, and GraphQL `UpdateTests.Database_default_and_update_only_generated_properties_are_insert_input_fields_only`.
- **Composite keys written in any order.** PATCH, DELETE, a read by key and a read-back address the same row. Pinned by `DeleteTests.Composite_key_in_any_order_deletes_the_same_row` and the two tests Task 8 adds.
- **Request checks keep their order.** An OData insert into a set that cannot create is `400` before the body is read. A bad key in a PATCH or PUT is `400` before the body is read. A missing key descriptor stays a named `InvalidOperationException`. Pinned by `InsertTests` and `PatchTests`, and by `EdmModelFactoryTests.A_set_without_a_constructible_type_is_not_insertable`.

---

### Task 1: Core decides which exposed properties an insert or an update takes

**Files:**
- Create: `src/LittleMonkeyGene.Core/Writes/WriteRules.cs`.
- Modify: `src/LittleMonkeyGene.Core/Exposure/ExposedProperty.cs`.
- Modify: `src/LittleMonkeyGene.Core/Exposure/ExposedModelBuilder.cs`. The private `IsSetByServer` and `ComputedColumnSqlAnnotation` move to `WriteRules`.
- Modify: `src/LittleMonkeyGene.Core/Pipeline/ChangeOperation{T}.cs`. In `Unchangeable`, the key, token and generated checks become one `WriteRules.UpdateRefusal` call, in the same order and with the same texts.
- Modify: `src/LittleMonkeyGene.Core/Pipeline/ReplaceOperation{T}.cs`. In `Copy`, `WriteRules.UpdateRefusal(property) is null` replaces the three checks.
- Modify: `src/LittleMonkeyGene.OData/Edm/ODataSchema.cs`. Delete both `IsIgnoredOnUpdate` overloads. Add `CanInsert(set, property)` and `CanUpdate(set, property)`. Keep `IsComputed`, which is the EDM `Core.Computed` rule.
- Modify: `src/LittleMonkeyGene.OData/Http/ResourceReader.cs`. `IsIgnored` is `!(update ? schema.CanUpdate(set, name) : schema.CanInsert(set, name))`. Dropping the separate EDM-key check is safe because the EDM key is the primary key.
- Modify: `src/LittleMonkeyGene.OData/Http/UpdateHandler.cs`. `AddDefaults` skips a property when it is given or `!schema.CanUpdate(set, name)`.
- Modify: `src/LittleMonkeyGene.GraphQL/Schema/GraphQLSchemaBuilder.cs`. In `BuildEntity`, `inserts` takes `property.CanInsert` and `updates` takes `property.CanUpdate`.
- Modify: `src/LittleMonkeyGene.GraphQL/Schema/GraphQLSchemaModel.cs`. Drop `Scalar.IsGenerated`, which nothing else reads.
- Modify: in both adapters' Ledger test models (`tests/LittleMonkeyGene.OData.Tests/Models/Ledger.cs`, `tests/LittleMonkeyGene.GraphQL.Tests/Models/Ledger.cs`), add `branch.HasAlternateKey(b => b.Name)` on `Branch`. The seed has one branch, "Main", and nothing inserts branches. No test model has an alternate key today.
- Test: `tests/LittleMonkeyGene.Core.Tests/ExposedModelTests.cs`, `tests/LittleMonkeyGene.OData.Tests/EdmModelFactoryTests.cs`, `tests/LittleMonkeyGene.OData.Tests/Http/PatchTests.cs`, `tests/LittleMonkeyGene.GraphQL.Tests/Http/UpdateTests.cs`.

**Interfaces:**
- Produces `internal static class WriteRules` (in Writes):
  - `internal static bool IsSetByServer(IProperty property)`: today's body.
  - `internal static string? UpdateRefusal(IProperty property)`: `"it is part of the key"` (`IsKey()`), `"it is a concurrency token"`, `"its value is generated"`, or `null`.
- Produces `ExposedProperty<TProperty>(IProperty Property, TProperty Descriptor, bool IsKey, bool IsSetByServer, bool CanInsert, bool CanUpdate)`, where:
  - `CanInsert = Descriptor.CanWrite && !IsSetByServer && !Property.IsConcurrencyToken`;
  - `CanUpdate = Descriptor.CanWrite && !IsSetByServer && !IsKey && !Property.IsConcurrencyToken && Property.ValueGenerated == ValueGenerated.Never`. Here `IsKey` is the primary key, as it is today.
- Produces `internal bool ODataSchema.CanInsert(ODataEntitySet set, string property)` and `CanUpdate(ODataEntitySet set, string property)`. Both are `false` for an unexposed property.

- [ ] **Step 1: Write the failing tests.**
  - In `ExposedModelTests`, extend `Gauge` with four properties:
    - `int Version`, set up with `IsConcurrencyToken()`;
    - `int Frozen`, exposed as `new TestProperty("Frozen", typeof(int), CanWrite: false)`;
    - `int Pinned`, set up with `HasComputedColumnSql("Plain + 1").ValueGeneratedNever()`;
    - `int Code`, set up with `HasAlternateKey(g => g.Code)`.
  - `Insert_and_update_take_what_the_write_rules_allow(string property, bool canInsert, bool canUpdate)`, with:
    - `Id` (false, false), `Plain` (true, true), `Defaulted` (true, false), `Stamped` (true, false), `Revision` (false, false);
    - `Total` (false, false), `Version` (false, false), `Frozen` (false, false), `Pinned` (false, false), `Code` (true, true).
  - `Update_refusal_names_the_rule(string property, string? reason)`:
    - `Id` and `Code` → `"it is part of the key"`;
    - `Version` → `"it is a concurrency token"`;
    - `Stamped` → `"its value is generated"`;
    - `Plain` → `null`.
  - `EdmModelFactoryTests` (memos, lines 386–388):
    - `IsIgnoredOnUpdate(memos, x).Should().BeTrue()` becomes `CanUpdate(memos, x).Should().BeFalse()` for `Priority` and `Stamped`;
    - `Text` becomes `.BeTrue()`;
    - add `CanInsert(memos, "Priority")` and `CanInsert(memos, "Stamped")`, both `.BeTrue()`.
  - `PatchTests.Alternate_key_in_the_body_is_refused_as_part_of_the_key` (`LedgerHost`): `PATCH /odata/Branches(1)` with `{"Name":"Other"}` is `400`, and the message contains "it is part of the key". It passes before and after.
  - GraphQL `UpdateTests.Alternate_key_is_an_update_input_field_refused_as_part_of_the_key` (Ledger host):
    - `UpdateBranchInput` has the field `name`;
    - `updateBranch(input: { id: 1, name: "Other" })` fails with `INVALID` and a message containing "it is part of the key".
    - It passes before and after.
- [ ] **Step 2: Run** `dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*ExposedModelTests"`. Expected: build error, because `CanInsert` and `WriteRules` do not exist yet.
- [ ] **Step 3: Implement** the interfaces. GraphQL's `tokens` set stays, because it still feeds `Entity` and the field-name check.
- [ ] **Step 4: Run** `dotnet test --project tests/<Project>` for Core, OData, GraphQL and EndToEnd. Expected: all pass, with `Pinned` showing accepted change 3. These pin what is kept:
  - Core: `UpdatePipelineTests` (the key and token messages), `ReplacePipelineTests.Replace_keeps_generated_and_token_values`, `ExposedModelTests.Set_by_server_is_what_the_database_always_sets_on_insert`.
  - OData: `InsertTests.Generated_key_and_token_in_the_body_are_ignored`, `Read_only_and_generated_properties_are_ignored_on_insert`, `Database_default_and_update_only_generated_values_are_taken_on_insert`; the `PatchTests`/`PutTests` `*ignored*`/`*keeps*` tests; `EdmModelFactoryTests.Tokens_and_generated_properties_are_computed`.
  - GraphQL: `InsertTests.Generated_key_is_not_in_the_input_type`; `UpdateTests.Token_property_is_not_an_input_field`, `Generated_on_update_property_is_not_an_input_field`, `Database_default_and_update_only_generated_properties_are_insert_input_fields_only`; `SchemaModelTests.Insert_inputs_leave_out_generated_computed_and_read_only_properties`; `DeleteTests.Soft_delete_flag_is_no_input`.
- [ ] **Step 5: Commit** `core: which exposed properties an insert or an update takes is decided once, next to IsSetByServer` (Part of #35). The body names accepted change 3.

### Task 2: Core describes entity sets, properties and navigations once

**Files:**
- Create in `src/LittleMonkeyGene.Core/Sets/`: `AdapterProtocol.cs`, `EntityProperty.cs`, `EntityProperty{T}.cs`, `EntityProperty{T,TValue}.cs`, `EntityNavigation.cs`, `EntityNavigation{TParent}.cs`, `EntityReference{TParent,TChild}.cs`, `EntityCollection{TParent,TChild}.cs`, `EntitySet.cs`, `EntitySet{T}.cs`, `IEntitySetVisitor{TResult}.cs`, `IEntityNavigationVisitor{TParent,TResult}.cs` and `EntitySets.cs`.
- Modify: `tests/LittleMonkeyGene.Core.Tests/Architecture/CoreFolderDependencyTests.cs`. Append the layer `["Sets"]` after `["InProcess"]`.
- Test: `tests/LittleMonkeyGene.Core.Tests/Sets/TestProtocol.cs`, `EntityDescriptorTests.cs` and `EntitySetsTests.cs` (new), over the Core `Shop` models.

**Interfaces** (all `internal`; the bodies are today's code, merged as the table says):
- `abstract class AdapterProtocol`:
  - `abstract bool TryConvert(object? value, Type target, out object? result)`;
  - `abstract Exception BadValue(string message)`;
  - `abstract Exception NotACollection(string navigation)`.
- `abstract class EntityProperty : IPropertyDescriptor`:
  - shape: `string Name`, `abstract Type ValueType`, `abstract bool IsValueType`, `abstract object? DefaultValue`, `abstract bool CanWrite`;
  - projection: `abstract LambdaExpression Template`, `abstract bool CanProject`;
  - values: `abstract Expression Access(Expression instance)`, `abstract Expression Literal(object? value)`, `abstract object? ClrValue(object? value)`, `abstract object? GetValue(object item)`;
  - ordering: `abstract ApiQuery<TRoot> Order<TRoot>(ApiQuery<TRoot> query, LambdaExpression path, bool descending, bool then) where TRoot : class` and `abstract NavigationOrdering OrderingKey<TRoot>(LambdaExpression path, bool descending) where TRoot : class`.
- `abstract class EntityProperty<T> : EntityProperty where T : class`, with `abstract object? Get(T item)` and `abstract void Set(T item, object? value)`.
- `sealed class EntityProperty<T, TValue> : EntityProperty<T>`, with constructor `(string name, Expression<Func<T, TValue>> template, Func<T, TValue> get, Action<T, TValue>? set, AdapterProtocol protocol)`.
  - Conversion: `protocol.TryConvert(value, typeof(TValue), out var c) ? (TValue)c! : throw protocol.BadValue($"The value '{Excerpt.Of(value)}' is not valid for property '{Name}' of type {TypeNames.Of(typeof(TValue))}.")`.
- `abstract class EntityNavigation : INavigationDescriptor`, with `string Name`, `abstract Type TargetType`, `abstract bool IsCollection`, `abstract bool CanProject`, `abstract LambdaExpression? ReferencePath`, `Access`, `Any`, `All` and `abstract object? GetValue(object item)`.
- `abstract class EntityNavigation<TParent> : EntityNavigation where TParent : class`, with `abstract TResult Accept<TResult>(IEntityNavigationVisitor<TParent, TResult> visitor)`.
- `sealed class EntityReference<TParent, [DAM] TChild>(string name, Expression<Func<TParent, TChild?>> template, Func<TParent, TChild?> get, AdapterProtocol protocol)`.
  - `Any`/`All` throw `protocol.NotACollection(Name)`.
- `sealed class EntityCollection<TParent, [DAM] TChild>(string name, Expression<Func<TParent, IEnumerable<TChild>>> template, Func<TParent, IEnumerable<TChild>?> get)`.
- On both navigation types, `CanProject` is GraphQL's `IsSettableRead`.
- `interface IEntitySetVisitor<out TResult>`, with `TResult Visit<[DAM] T>(EntitySet<T> set) where T : class`.
- `interface IEntityNavigationVisitor<TParent, out TResult> where TParent : class`, with `VisitReference<[DAM] TChild>(EntityReference<TParent, TChild>)` and `VisitCollection<[DAM] TChild>(EntityCollection<TParent, TChild>)`.
- `abstract class EntitySet : IEntitySetDescriptor<EntityProperty, EntityNavigation>`:
  - The interface's `Property`/`Navigation` are implemented explicitly.
  - Shape: `string Name`, `abstract Type ClrType`, `abstract LambdaExpression? Create` (the raw entry expression), `abstract NewExpression? CreateExpression`, `abstract bool CanCreate`.
  - `abstract EntityProperty? Descriptor(string name)` and `abstract EntityNavigation? NavigationDescriptor(string name)`. Both return every descriptor of the entry, exposed or not.
  - `abstract bool CanProject(IEnumerable<string> keys)`, which is OData's `CanExpand`.
  - `abstract TResult Accept<TResult>(IEntitySetVisitor<TResult> visitor)`.
- `sealed class EntitySet<[DAM] T> : EntitySet`:
  - constructor `(string name, Expression<Func<T>>? create, Func<T>? createInstance, IReadOnlyList<EntityProperty<T>> properties, IReadOnlyList<EntityNavigation<T>> navigations)`. It never throws for a create that is not `new T()`;
  - `Func<T>? CreateInstance`, `IReadOnlyList<EntityProperty<T>> Properties`, `IReadOnlyList<EntityNavigation<T>> Navigations`;
  - `EntityProperty<T>? FindProperty(string name)`, `EntityNavigation<T>? FindNavigation(string name)`;
  - `static Expression<Func<T, T>> Identity`.
  - The duplicate-name `ArgumentException` cannot be reached from entries (`EntitySetEntry<T>` checks first). It is kept, as is its test.
- `static class EntitySets`:
  - `IReadOnlyList<EntitySet> Build(IReadOnlyList<EntitySetEntry> entries, AdapterProtocol protocol)`;
  - `EntitySet<T> Of<[DAM] T>(EntitySetEntry<T> entry, AdapterProtocol protocol) where T : class`;
  - the factory is `entry.CreateInstance ?? entry.Create?.Compile()`;
  - the builder visitors are instances that carry the protocol, not static singletons.

- [ ] **Step 1: Write the failing tests.**
  - `TestProtocol` converts `null`, an instance of the target, and numbers through `NumberConversion`. `BadValue` returns a test-local `TestProtocolException(message)`, and `NotACollection` returns `TestProtocolException("not a collection: " + navigation)`.
  - `EntityDescriptorTests`, tests moved or merged from both adapters, with their assertions kept:
    - `Set_exposes_name_type_and_factory`;
    - `Create_expression_is_kept_only_for_a_parameterless_constructor_call`, which also asserts that `CreateInstance` and the raw `Create` are kept for `() => new Product { Name = "x" }`;
    - `Two_descriptors_of_one_name_fail`;
    - `Property_can_project_only_a_settable_property_read_on_its_parameter`, merged with GraphQL `Templates_are_what_a_selection_accepts`;
    - `Collection_navigation_reports_its_target`;
    - `Access_inlines_the_template` (merged);
    - `Literal_is_a_member_read_on_a_closure_constant`, merged with GraphQL `Literal_converts_to_the_property_type_as_a_parameter`;
    - `Get_and_set_use_the_typed_delegates`;
    - `Property_without_setter_cannot_be_written`;
    - `Order_refuses_a_path_that_does_not_lead_to_the_declaring_type`;
    - `Collections_test_any_and_all`.
  - `EntityDescriptorTests`, new:
    - `Navigation_can_project_only_a_settable_property_read_on_its_parameter`;
    - `Value_the_protocol_cannot_convert_is_refused_with_the_protocols_exception`: `Literal("x")` on `Id` throws `TestProtocolException` with "The value 'x' is not valid for property 'Id' of type Int32.";
    - `Reference_any_and_all_throw_the_protocols_not_a_collection`;
    - `Reference_has_a_path_and_a_collection_none`;
    - `Ordering_by_the_identity_path_sorts_as_the_template`: the same rows, in the same order, as `Sort(template)`.
  - `EntitySetsTests`, tests moved or merged from both `DescriptorBuilderTests`:
    - `Builds_one_set_per_entry_in_order_at_its_entity_type`;
    - `Takes_the_factory_for_inserts_and_the_expression_for_projections`, which absorbs GraphQL `Takes_both_the_constructor_expression_and_the_compiled_factory_or_neither`;
    - `Factory_without_expression_inserts_but_does_not_project`;
    - `Expression_without_factory_is_compiled_for_inserts`;
    - `Properties_keep_value_type_and_writability`;
    - `Navigations_keep_their_kind_target_and_getter`.
  - `EntitySetsTests`, new:
    - `Factory_that_is_not_a_parameterless_constructor_call_inserts_but_does_not_project`: `CanCreate` is true, `CreateInstance()` gives `Make()`'s entity, `CreateExpression` is null, `Create` is not null, `CanProject(["Id"])` is false, and nothing is thrown;
    - `Every_descriptor_converts_with_the_protocol_it_was_built_with`, which builds two sets with two protocols from the same entries;
    - `Descriptor_finds_every_descriptor_of_the_entry`;
    - `Set_visitor_closes_the_entity_type`;
    - `Navigation_visitor_closes_the_target_type`.
- [ ] **Step 2: Run** `dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*EntityDescriptorTests"`, then the same with `"*EntitySetsTests"`. Expected: build error.
- [ ] **Step 3: Implement** the interfaces. Nothing outside the tests uses them yet.
- [ ] **Step 4: Run** `dotnet test --project tests/LittleMonkeyGene.Core.Tests`. Expected: all pass, `CoreFolderDependencyTests` included.
- [ ] **Step 5: Commit** `core: entity sets, properties and navigations are described once, for both adapters` (Part of #35).

### Task 3: GraphQL test fixtures and hosts describe their sets as entries

No types change in `src/`. Fixtures become entries but are still built by today's `GraphQLDescriptorBuilder`, so the type swap in Task 4 touches only `src/` and the few tests that name types.

**Files:**
- Modify: `src/LittleMonkeyGene.GraphQL/GraphQLApiServiceCollectionExtensions.cs`. The internal overload takes `Func<IReadOnlyList<EntitySetEntry>> entries` and builds with `GraphQLDescriptorBuilder.Build(entries())`.
- Modify: `tests/LittleMonkeyGene.GraphQL.Tests/Models/DescriptorTables.cs` and `Models/Ledger.cs`. Each fixture exposes `IReadOnlyList<EntitySetEntry> Entries` and `static IReadOnlyList<GraphQLEntitySet> Sets = GraphQLDescriptorBuilder.Build(Entries)`. The rewrite is mechanical:
  - `GraphQLProperty<` → `PropertyEntry<`, `GraphQLReference<` → `ReferenceEntry<`, `GraphQLCollection<` → `CollectionEntry<` (the arguments are the same);
  - `new GraphQLEntitySet<T>(…)` → `new EntitySetEntry<T>(…)`;
  - typed statics such as `ShopGraphQL.Products` become `(GraphQLEntitySet<Product>)Sets[i]`.
- Modify: `SchemaModelTests.cs` (around line 258), `Http/StartupValidationTests.cs`, `Http/ScalarTests.cs` (around 178), `Query/CursorTests.cs` (48–56, 252–279), and every host that passes `sets`. They pass `Entries` to hosts and `Sets` to builders.

- [ ] **Step 1: Rewrite** the fixtures and hosts as above.
- [ ] **Step 2: Run** `dotnet test --project tests/LittleMonkeyGene.GraphQL.Tests`. Expected: all pass with the same total.
- [ ] **Step 3: Commit** `graphql: test fixtures describe their sets as entries, as the generated table does` (Part of #35).

### Task 4: GraphQL reads through Core's entity sets

**Files:**
- Delete from `src/LittleMonkeyGene.GraphQL/Descriptors/`: `GraphQLCollection.cs`, `GraphQLDescriptorBuilder.cs`, `GraphQLEntitySet.cs`, `GraphQLEntitySet{T}.cs`, `GraphQLNavigation.cs`, `GraphQLProperty{T}.cs`, `GraphQLProperty{T,TValue}.cs`, `GraphQLReference.cs`, `IGraphQLNavigation.cs`, `IGraphQLProperty.cs`, `IGraphQLSetVisitor.cs`.
- Create: `Descriptors/GraphQLProtocol.cs`, `Descriptors/GraphQLSetAccess.cs` and `Descriptors/GraphQLSetAccess{T}.cs`.
  - `GraphQLSetAccess<T>` takes `GraphQLEntitySet<T>`'s `ListAsync` (both overloads), `CountAsync` (both), `Filtered` and `Where`.
  - Until Task 7 it also takes the write bridge, moved unchanged: `FindAsync`, `CreateItem`, `InsertAsync`, `UpdateAsync`, `DeleteAsync`, `KeyOf`, `Typed`, `WithoutNavigations`/`Copier`.
- Modify: `Descriptors/GraphQLComposedSet{T}.cs`, which takes `GraphQLSetAccess<T>`.
- Modify: `Descriptors/IGraphQLListSource.cs`, whose `columns` become `(EntityProperty Property, bool Descending)`.
- Modify: `GraphQLApiServiceCollectionExtensions.cs` and `Execution/GraphQLService{TContext}.cs`. Both paths build with `EntitySets.Build(…, GraphQLProtocol.Instance)`.
- Modify: `Schema/GraphQLExposureRules.cs`. It becomes `ExposureRules<EntityProperty, EntityNavigation>`, and `RefuseSet` reads `((EntitySet)set).CreateExpression`.
- Modify: `Schema/GraphQLSchemaBuilder.cs` and `GraphQLSchemaModel.cs`.
- Modify in `Execution/`: `InsertResolver.cs`, `UpdateResolver.cs`, `DeleteResolver.cs`, `MutationInputs.cs`, `MutationPayloads.cs`, `OperationInputs.cs`, `OperationResolver.cs`, `ReadResolvers.cs`, `SelectionBuilder.cs`, and `KeysetPredicate.cs` (`EntityProperty<T>`, ordering through `Identity`).
- Test: delete `tests/LittleMonkeyGene.GraphQL.Tests/DescriptorTests.cs` and `DescriptorBuilderTests.cs`, and create `GraphQLProtocolTests.cs`.
- Test fixtures: their `Sets` become `EntitySets.Build(Entries, GraphQLProtocol.Instance)`, and the casts become `(EntitySet<T>)Sets[i]`. Also update `ScalarTests` and `CursorTests`.

**Interfaces:**
- Consumes the Task 2 types and Task 1's `CanInsert`/`CanUpdate`.
- Produces `sealed class GraphQLProtocol : AdapterProtocol`, with `static readonly GraphQLProtocol Instance`:
  - `TryConvert` is `GraphQLValueConverter.TryConvert`;
  - `BadValue(m)` is `new GraphQLBadRequestException(m)`;
  - `NotACollection(n)` is `new GraphQLBadRequestException($"The navigation '{n}' leads to a single entity, not a collection.")`.
- Produces `abstract class GraphQLSetAccess : IGraphQLListSource`:
  - `abstract LambdaExpression Where(GraphQLSchemaModel.Entity entity, IValueNode where, GraphQLOptions options)`;
  - until Task 7, the erased write members with `GraphQLEntitySet`'s signatures (`IGraphQLProperty` becomes `EntityProperty`).
- Produces `sealed class GraphQLSetAccess<[DAM] T>(EntitySet<T> set) : GraphQLSetAccess`, which adds `ListAsync(Func<IApiCaller, ApiQuery<T>> root, …)` and `CountAsync(root, …)`.
- `GraphQLSchemaModel.Entity` gets:
  - `EntitySet Set`;
  - `GraphQLSetAccess Access`, built in `BuildEntity` by `set.Accept(new AccessBuilder())`, a private `IEntitySetVisitor<GraphQLSetAccess>`;
  - `Scalar.Descriptor : EntityProperty` and `Navigation.Descriptor : EntityNavigation`;
  - `CanInsert = set.CanCreate && insertInputs.Count > 0`.
- Changed call sites:
  - `OperationResolver.Composed` is `IEntitySetVisitor<Task<object?>>`. It calls `ReadResolvers.ListAsync(…, (GraphQLSetAccess<T>)entity.Access, root)`, and `GraphQLComposedSet<T>` wraps it.
  - Pages read `entity.Access`, and `where` is `entity.Access.Where`.
  - The write resolvers call `entity.Access.*` until Task 7.

- [ ] **Step 1: Write the failing tests.**
  - `GraphQLProtocolTests`, moved and run on a property built with `GraphQLProtocol.Instance`:
    - `Literal_refuses_a_value_that_does_not_fit` (its `InlineData` kept);
    - `Literal_refuses_an_undefined_enum_name`;
    - `Get_and_set_convert_values`.
  - `GraphQLProtocolTests`, new: `Reference_any_is_a_bad_request_naming_the_navigation`.
  - `SchemaModelTests.Entity_whose_create_is_not_a_parameterless_constructor_call_is_left_out_with_a_warning`:
    - a `Category` entry with `() => Make()` gives no `Categories` entity;
    - the warnings **contain** the exact message of change 1;
    - they also contain the warning for `Product.Category` (change 2).
  - Deleted with the two files:
    - `Templates_are_what_a_selection_accepts`, `Two_descriptors_of_one_name_fail`, `Literal_converts_to_the_property_type_as_a_parameter`, `Access_inlines_the_template` and `Collections_test_any_and_all` → Core `EntityDescriptorTests` (Task 2);
    - every `DescriptorBuilderTests` test → Core `EntitySetsTests`, with `Takes_both_…` merged into `Takes_the_factory_for_inserts_and_the_expression_for_projections`;
    - `Create_must_call_the_parameterless_constructor` is obsolete: it pinned the startup throw that change 1 removes, and the new `SchemaModelTests` test replaces it.
- [ ] **Step 2: Run** `dotnet test --project tests/LittleMonkeyGene.GraphQL.Tests --filter-class "*GraphQLProtocolTests"`. Expected: build error.
- [ ] **Step 3: Implement.** Afterwards, `grep -rn "GraphQLEntitySet\|GraphQLProperty\|GraphQLNavigation\|IGraphQLSetVisitor\|GraphQLDescriptorBuilder" src tests` has no match. Build with zero warnings.
- [ ] **Step 4: Run** `dotnet test --project tests/LittleMonkeyGene.GraphQL.Tests`, then the EndToEnd tests. Expected: all pass. These pin what is kept:
  - `InsertTests`, `UpdateTests`, `DeleteTests`, `IdentityKeyTests`, `CommittedFallbackTests`;
  - `ActionFieldTests.Committed_*`, `FunctionFieldTests`, `PagingTests`, `WhereTests`, `ScalarTests`, `CursorTests`, `QuerySourceTests`;
  - `SchemaModelTests` (`Entity_without_a_template_is_left_out_with_a_warning`, `Hand_written_entry_with_only_the_expression_can_be_inserted`, `Scalars_and_navigations_carry_their_descriptors`);
  - `StartupValidationTests.AddGraphQLApi_builds_the_sets_from_the_entity_table`;
  - the `Parity` tests.
- [ ] **Step 5: Commit** `graphql: the adapter reads through Core's entity sets` (Part of #35). The body names changes 1 and 2 and the obsolete test.

### Task 5: OData test fixtures and hosts describe their sets as entries

No types change in `src/`. Fixtures are still built by today's `ODataDescriptorBuilder`.

**Files:**
- Modify: `src/LittleMonkeyGene.OData/ODataServiceCollectionExtensions.cs`. The internal overload takes `Func<IReadOnlyList<EntitySetEntry>> entries` and builds with `ODataDescriptorBuilder.Build(entries())`.
- Modify: `tests/LittleMonkeyGene.OData.Tests/Models/Sales.cs`, `Models/Ledger.cs` and `Models/DescriptorTables.cs`. Each exposes `Entries` and `static Sets = ODataDescriptorBuilder.Build(Entries)`.
  - The rewrite is as in Task 3.
  - An `ODataCollection`/`ODataReference` without a getter gets `e => e.X` as its getter.
  - The four-argument `ODataEntitySet<T>(name, create, props, navs)` becomes `new EntitySetEntry<T>(name, create, null, props, navs)`.
- Modify: `Http/ODataTestHost.cs` (around 150), whose `sets` parameter becomes `IReadOnlyList<EntitySetEntry>? entries`.
- Modify: `Http/DerivedBindingTests.cs`, `Http/ExpandPagingTests.cs`, `Http/StartupValidationTests.cs`, `Http/SkeletonTests.cs` and `Http/ExpandCapTests.cs` (around 264).
- Modify: `Query/FilterTranslatorTests.cs` (56–58) and `EdmModelFactoryTests.cs` (its casts around 136–158 and its `Build` helper around 540–575). These keep passing the fixture's one `Sets` list to `EdmModelFactory.Build` and taking typed sets from that same list.

- [ ] **Step 1: Rewrite** the fixtures and hosts as above.
- [ ] **Step 2: Run** `dotnet test --project tests/LittleMonkeyGene.OData.Tests`. Expected: all pass with the same total.
- [ ] **Step 3: Commit** `odata: test fixtures describe their sets as entries, as the generated table does` (Part of #35).

### Task 6: OData reads through Core's entity sets

**Files:**
- Delete from `src/LittleMonkeyGene.OData/Descriptors/`: `IODataNavigationVisitor.cs`, `IODataNavigationVisitor{TParent,TResult}.cs`, `IODataSetVisitor.cs`, `IODataSetVisitor{TResult}.cs`, `ODataCollection.cs`, `ODataDescriptorBuilder.cs`, `ODataEntitySet.cs`, `ODataEntitySet{T}.cs`, `ODataNavigation.cs`, `ODataProperty{T}.cs`, `ODataProperty{T,TValue}.cs`, `ODataReference.cs`. `ODataOperation.cs` and `ValueConverter.cs` stay.
- Create: `Descriptors/ODataProtocol.cs`.
- Modify: `ODataServiceCollectionExtensions.cs` and `Http/ODataService.cs`, which build with `EntitySets.Build(…, ODataProtocol.Instance)`.
- Modify: `Edm/ODataSchema.cs`, `EdmModelFactory.cs` and `CapabilityAnnotations.cs`. `ODataEntitySet` becomes `EntitySet` there. The exposed model stays `ExposedModel<IPropertyDescriptor, INavigationDescriptor>`, and `ODataExposureRules` is unchanged.
- Modify: `Http/ODataRequestException.cs`. Add `CannotCreate(EntitySet set)`, with `ODataEntitySet<T>.CannotCreate`'s message naming `set.ClrType.Name`.
- Modify: `Query/OrderByTranslator.cs`:
  - private `Order<TRoot>(EntitySet set, ApiQuery<TRoot> query, LambdaExpression path, string property, bool descending, bool then)`;
  - private `OrderingKey<TRoot>(EntitySet set, LambdaExpression path, string property, bool descending)`;
  - both look the property up with `set.Descriptor(property)` and throw today's `$orderby: '{property}' is not a property of {set.ClrType.Name}.`.
- Modify `Http/` (the type swap and the Core visitors only; the write logic is unchanged):
  - `PathWalker.cs`: `IEntitySetVisitor<Task>` and `Hop<TParent> : IEntityNavigationVisitor<TParent, Task>`;
  - `OperationHandler.cs`: `Composed`, `EntityResult` and `KeyReader` become Core visitors;
  - `ExpandLinks.cs`: `KeyValue` becomes `IEntitySetVisitor<object?>` and uses `FindProperty`;
  - `ReadHandler.cs`, `ReadBack.cs`, `ResourceReader.cs`, `ResourceWriter.cs`, `ETags.cs`, `ODataReadTarget.cs`;
  - `InsertHandler.cs`, `UpdateHandler.cs`, `DeleteHandler.cs`: their visitors become `IEntitySetVisitor<Task>`.
- Modify `Query/`: `ExpandTranslator.cs` (`BranchBuilder<TParent> : IEntityNavigationVisitor<TParent, ExpandBranch>`), `ExpandTree.cs`, `FilterTranslator.cs`, `ODataQueryOptions.cs`.
- Test: delete `tests/LittleMonkeyGene.OData.Tests/DescriptorTests.cs` and `DescriptorBuilderTests.cs`, and create `ODataProtocolTests.cs`.
- Test fixtures: their `Sets` become `EntitySets.Build(Entries, ODataProtocol.Instance)`, the casts become `(EntitySet<T>)`, and `GetBoxed` becomes `GetValue`.

**Interfaces:**
- Produces `sealed class ODataProtocol : AdapterProtocol`, with `static readonly ODataProtocol Instance`:
  - `TryConvert` is `ValueConverter.TryConvert`;
  - `BadValue(m)` is `ODataRequestException.BadRequest(m)`;
  - `NotACollection(n)` is `ODataRequestException.BadRequest($"$filter: the navigation '{n}' leads to a single entity, not a collection.")`.
- `ODataSchema`:
  - `FindSet(IEdmEntitySet)` and `FindSet(Type)` return `EntitySet?`;
  - `Property(EntitySet, string)` and `Navigation(EntitySet, string)` return the **exposed** `IPropertyDescriptor?`/`INavigationDescriptor?`, and callers cast to `EntityProperty<T>`/`EntityNavigation<T>` as they cast today;
  - `ExposedProperties<T>(EntitySet<T>)` returns `IReadOnlyList<EntityProperty<T>>`, and `ExposedNavigations<T>(EntitySet<T>)` returns `IReadOnlyList<EntityNavigation<T>>`;
  - `CanInsert`, `CanUpdate` and `IsComputed` take `EntitySet`.
- `CanExpand` becomes `EntitySet.CanProject`.

- [ ] **Step 1: Write the failing tests.**
  - `ODataProtocolTests`, moved and run on properties built with `ODataProtocol.Instance`, with assertions and `InlineData` kept:
    - enums: `Literal_converts_to_the_enum`, `Literal_accepts_an_odata_enum_value`, `Integer_out_of_range_of_the_enum_underlying_type_is_refused`, `Enum_name_must_be_a_single_defined_name`;
    - flags: `Flags_combination_of_defined_members_is_accepted`, `Flags_value_with_undefined_bits_or_names_is_refused`;
    - numbers: `Integer_refuses_a_double_that_is_not_exactly_whole`, `Integer_accepts_a_whole_double`, `Finite_value_too_large_for_a_float_is_refused`;
    - nulls and messages: `Literal_null_on_a_nullable_property`, `Bad_literal_names_the_property`, `Message_names_the_underlying_type_of_a_nullable_property`.
  - `ODataProtocolTests`, new: `Reference_any_is_a_bad_request_naming_filter`. The message starts with "$filter: the navigation".
  - Deleted with the two files:
    - `Set_exposes_name_type_and_factory`, `Create_expression_is_kept_only_for_a_parameterless_constructor_call`, `Property_can_project_only_a_settable_property_read_on_its_parameter`, `Collection_navigation_reports_its_target`, `Access_replaces_the_template_parameter`, `Literal_is_a_member_read_on_a_closure_constant`, `Get_and_set_use_the_typed_delegates`, `Property_without_setter_cannot_be_written` and `Order_refuses_a_path_that_does_not_lead_to_the_declaring_type` → Core `EntityDescriptorTests` (Task 2);
    - every `DescriptorBuilderTests` test → Core `EntitySetsTests`;
    - `Navigation_reads_its_value_through_its_template_when_given_no_getter` is obsolete: `ReferenceEntry`/`CollectionEntry` require a getter, and Task 5 gave every fixture one.
- [ ] **Step 2: Run** `dotnet test --project tests/LittleMonkeyGene.OData.Tests --filter-class "*ODataProtocolTests"`. Expected: build error.
- [ ] **Step 3: Implement.** Afterwards, `grep -rn "ODataEntitySet\|ODataProperty<\|ODataNavigation<\|ODataReference<\|ODataCollection<\|IODataSetVisitor\|IODataNavigationVisitor\|ODataDescriptorBuilder" src tests` has no match. Build with zero warnings.
- [ ] **Step 4: Run** the full `dotnet test`. Expected: all pass. These pin what is kept:
  - `ReadTests`, `NavigationPathTests`, `ExpandTests`, `ExpandRefusalTests`, `ExpandPagingTests`, `ExpandCapTests`;
  - `FunctionTests`, `OperationPathTests`, `DerivedBindingTests`, `SkeletonTests`, `StartupValidationTests`, `HiddenPropertyTests`;
  - `FilterTranslatorTests` and the `$orderby` tests;
  - `EdmModelFactoryTests` (`A_set_without_a_constructible_type_is_not_insertable`, `Exposed_descriptors_are_those_in_the_model`, `Schema_lookups_return_exposed_descriptors_only`);
  - the `OpenApi` tests, and every write test (still on today's handler logic).
- [ ] **Step 5: Commit** `odata: the adapter reads through Core's entity sets` (Part of #35). The body names the obsolete test.

> **Checkpoint.** Both adapters now describe and read through Core's sets, and the writes still run each adapter's own code. Review the branch here before the write facade (Tasks 7–8), which is reviewed on its own.

### Task 7: Core's entity set writes and finds without its type; GraphQL writes through it

**Files:**
- Modify: `src/LittleMonkeyGene.Core/Sets/EntitySet.cs` and `EntitySet{T}.cs`. The bodies of `FindAsync`, `CreateItem`, `InsertAsync`, `UpdateAsync`, `DeleteAsync` and `WithoutNavigations`/`Copier` move from `GraphQLSetAccess<T>`.
- Create: `src/LittleMonkeyGene.Core/Sets/EntityKeys.cs`.
- Modify: `src/LittleMonkeyGene.GraphQL/Descriptors/GraphQLSetAccess.cs` and `GraphQLSetAccess{T}.cs`, which keep only `Where`, `ListAsync` and `CountAsync`.
- Modify: `Execution/InsertResolver.cs`, `UpdateResolver.cs`, `DeleteResolver.cs`, `ReadResolvers.cs` (lookup), `MutationPayloads.cs`, `OperationInputs.cs` (`KeyOf` becomes `EntityKeys.Pack(parts, bound.Set.Name)`) and `OperationResolver.cs` (`WithoutNavigations` on `entity.Set`).
- Test: `tests/LittleMonkeyGene.Core.Tests/Sets/EntitySetFacadeTests.cs` and `EntityKeysTests.cs` (new). Build the caller as `InProcessUpdateDeleteTests` does, for Shop and Ledger.

**Interfaces:**
- On `EntitySet` (an argument of another entity type is an `ArgumentException`):
  - `object CreateItem(IReadOnlyList<(EntityProperty Property, object? Value)> values)`. Without a factory it throws `InvalidOperationException($"Entity set '{Name}' cannot create entities.")`.
  - `Task<ApiResult<object>> InsertAsync(IApiCaller caller, object item, CancellationToken cancellationToken)`.
  - `Task<ApiResult<Versioned<object>>> UpdateAsync(IApiCaller caller, object key, IReadOnlyList<PropertyChange> changes, ConcurrencyToken? expected, CancellationToken cancellationToken)`. Each change becomes `c.Add(change.Path, change.Value)`. The values come converted. An empty list still runs the update.
  - `Task<ApiResult> DeleteAsync(IApiCaller caller, object key, ConcurrencyToken? expected, CancellationToken cancellationToken)`.
  - `Task<ApiResult<object?>> FindAsync(IApiCaller caller, IReadOnlyList<(EntityProperty Property, object? Value)> key, EntitySelection selection, int? collectionLimit, CancellationToken cancellationToken)`.
  - `IReadOnlyList<object> WithoutNavigations(IReadOnlyList<object> rows)`.
- `static object EntityKeys.Pack(IReadOnlyList<(EntityProperty Property, object? Value)> parts, string setName)`:
  - the parts come in primary-key order, and each is converted with `ClrValue`;
  - a `null` throws `InvalidOperationException($"The key of '{setName}' has no value for '{property.Name}'.")`;
  - one part gives the value, and more give an `object[]`.
- GraphQL call sites:
  - `UpdateResolver`: `OperationGate.RunAsync(state, () => entity.Set.UpdateAsync(caller, EntityKeys.Pack(key, entity.Set.Name), Changes(values), expected, ct), ct)`. `key` is `MutationInputs.Key(entity, input)`. `Changes` maps each value to `new PropertyChange([p.Name], p.ClrValue(v))`. Both run inside the lambda, as the conversion does today. The payload is `result.Value.Item`.
  - `DeleteResolver`: `entity.Set.DeleteAsync(caller, EntityKeys.Pack(MutationInputs.Key(entity, input), entity.Set.Name), expected, ct)`, inside the gate lambda.

- [ ] **Step 1: Write the failing tests.**
  - `EntitySetFacadeTests`:
    - `CreateItem_sets_the_given_values_converted_and_keeps_the_rest`: `Price` given as `11` becomes `11m`;
    - `CreateItem_without_a_factory_throws`;
    - `CreateItem_refuses_a_property_of_another_set`;
    - `Insert_through_the_set_returns_the_new_entity`;
    - `Update_through_the_set_applies_each_change_and_gives_the_token`: Ledger `Account` 1 with `LedgerDb.FirstVersion`; the new token differs;
    - `Update_with_no_changes_still_runs_the_update`: a stale token gives `ProblemKind.PreconditionFailed`;
    - `Delete_through_the_set_removes_the_row`;
    - `Find_reads_the_entity_with_a_key_shaped_by_the_selection`: `{ Id, Name }` leaves `Price` 0;
    - `Find_of_a_missing_key_is_null`;
    - `WithoutNavigations_copies_scalars_and_tokens_but_no_navigations`.
  - `EntityKeysTests`:
    - `Single_key_is_one_value`;
    - `Composite_key_is_an_array_in_the_given_order`;
    - `Parts_are_converted_by_their_property` (`long` 1 for an `int` key gives `int` 1);
    - `Part_without_a_value_is_refused`.
- [ ] **Step 2: Run** `dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*EntitySetFacadeTests"`, then the same with `"*EntityKeysTests"`. Expected: build error.
- [ ] **Step 3: Implement.** Afterwards, `grep -n "KeyOf\|Typed(" src/LittleMonkeyGene.GraphQL/Descriptors` has no match.
- [ ] **Step 4: Run** `dotnet test --project tests/LittleMonkeyGene.Core.Tests`, then the GraphQL tests. Expected: all pass, including:
  - GraphQL `InsertTests`, `UpdateTests` (`Absent_and_null_through_variables`, `Composite_key_update`, `Stale_token_is_precondition_failed`, `Mutations_of_one_request_run_in_order_each_with_its_re_read`);
  - `DeleteTests`, `IdentityKeyTests`, `CommittedFallbackTests`, `OperationSchemaTests`;
  - `Parity/WriteParityTests`.
- [ ] **Step 5: Commit** `core: an entity set inserts, updates, deletes and finds through IApiCaller without its type` (Part of #35). The body names change 5.

### Task 8: OData writes go through Core's entity sets; every key is packed in primary-key order

**Files:**
- Modify: `src/LittleMonkeyGene.OData/Edm/ODataSchema.cs`. Add `KeyParts` and `UpdatableProperties`. `KeyOf` becomes erased: `EntityKeys.Pack(KeyParts(set, key), set.Name)`.
- Modify: `src/LittleMonkeyGene.OData/Http/InsertHandler.cs`, `UpdateHandler.cs`, `DeleteHandler.cs`. They are not generic, and `Inserter`, `Updater` and `Deleter` are deleted. The request checks keep today's order:
  - **Insert:**
    1. `set.CanCreate`, or `ODataRequestException.CannotCreate(set)`, before the body is read;
    2. `ResourceReader.ReadValuesAsync`;
    3. `set.CreateItem(values)`;
    4. `set.InsertAsync`.
    - The Location key goes in EDM key order (equal to EF order), through `set.Descriptor(name)`. It keeps today's `InvalidOperationException` "The key property '{name}' of '{set.Name}' has no descriptor." and "… of the new entity of '{set.Name}' is null.".
  - **Update:**
    1. `schema.KeyOf(set, key)` (a bad key value is `400`) before the body is read;
    2. the values, then `AddDefaults` for PUT;
    3. `PropertyChange([name], value)` for each;
    4. `set.UpdateAsync`.
  - **Delete:** `set.DeleteAsync(caller, schema.KeyOf(set, key), …)`.
- Modify: `Http/ResourceReader.cs`. `ReadAsync<T>` goes. `ReadValuesAsync(HttpContext, ODataSchema, EntitySet, IEdmEntitySetBase, long, bool)` returns `IReadOnlyList<(EntityProperty Property, object? Value)>`. It still finds each body property through **`schema.Property(set, name)`** (exposed only), so a body still cannot write an unexposed property.
- Modify: `Http/ReadBack.cs`. The erased `WriteAsync(ODataRequest, EntitySet, IEdmEntitySet, KeySegment, ODataUri, Answer)` closes `T` with one private `Reader : IEntitySetVisitor<Task>`.
- Modify: `Http/ReadHandler.cs`. `ByKey<T>` is `KeyPredicate.Of<T>(schema.KeyParts(set, key))` (change 4).
- Modify: `Http/OperationHandler.cs`. Delete `KeyReader`; `Bind` uses `request.Schema.KeyOf(set, key)`.
- Modify: `Http/ExpandLinks.cs`. Delete `KeyValue`; `KeySegment` reads `set.Descriptor(key.Name)?.GetValue(entity)` and keeps today's missing-descriptor `InvalidOperationException`.
- Modify: `.github/workflows/ci.yml`.
- Test: `tests/LittleMonkeyGene.OData.Tests/Http/PatchTests.cs` and `ReadTests.cs`, using `LedgerHost` and its `LineItems(OrderNo, LineNo)`.

**Interfaces:**
- `internal IReadOnlyList<(EntityProperty Property, object? Value)> ODataSchema.KeyParts(EntitySet set, KeySegment key)`:
  - the parts come in `ExposedEntity.Keys` order, each matched by name in `key.Keys`, with raw values;
  - a set not in the schema, or a key property without a descriptor, is an `InvalidOperationException` with today's texts.
- `internal object ODataSchema.KeyOf(EntitySet set, KeySegment key)`.
- `internal IReadOnlyList<EntityProperty> ODataSchema.UpdatableProperties(EntitySet set)`: the exposed properties with `CanUpdate`, in descriptor order (today's `ExposedProperties` order). This way a PUT names the same first property without a default.

- [ ] **Step 1: Write the tests.** Both pin kept behaviour, so they pass before and after.
  - `PatchTests.Composite_key_in_any_order_patches_the_same_row`: `PATCH /odata/LineItems(LineNo=2,OrderNo=1)` with `{"Text":"changed"}` is `204`. Row `(1,2)` now has `Text` "changed", and the others are unchanged.
  - `ReadTests.Composite_key_in_any_order_reads_the_same_row`: both key orders give equal bodies.
- [ ] **Step 2: Run** `dotnet test --project tests/LittleMonkeyGene.OData.Tests --filter-class "*PatchTests"`, then the same with `"*ReadTests"`. Expected: PASS.
- [ ] **Step 3: Implement.** Build with zero warnings.
- [ ] **Step 4: Check** with grep:
  - `class Inserter`, `class Updater`, `class Deleter`, `class KeyReader` and `class KeyValue` have no match in `src/`;
  - `parts.Length == 1 ? parts[0] : parts` and `key.Count == 1 ?` match only `src/LittleMonkeyGene.Core/Sets/EntityKeys.cs`;
  - `IsIgnoredOnUpdate` has no match;
  - `docs/api` names none of the deleted types.
- [ ] **Step 5: Run** the full `dotnet build` and `dotnet test`. Expected: 0 warnings and 0 failed. These pin what is kept:
  - `InsertTests`: `Composite_key_location`, `String_key_location_is_quoted_and_escaped`, `Failed_read_back_after_commit_is_201_without_body_and_logged`, `Bad_bodies_are_400_naming_the_property`, `Navigation_in_body_is_400`;
  - all `PatchTests` and `PutTests`, including `Put_sets_absent_nullable_and_value_properties_to_their_defaults` and `Put_without_a_required_string_is_400`;
  - `DeleteTests`, `IdentityKeyTests`, `HiddenPropertyTests`;
  - `ExpandTests` (next links with composite keys), `NavigationPathTests`, `OperationPathTests`;
  - GraphQL `Parity/WriteParityTests`.
  
  Then set `--minimum-expected-tests` to the new total − 10, and update the comment.
- [ ] **Step 6: Commit** `odata: writes go through Core's entity sets and every key is packed in primary-key order` (Fixes #35). The body names change 4 and the new CI numbers.
