# Shared Entity-Set Descriptors Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Core owns one typed descriptor family and one erased entity-set facade over `IApiCaller`, both adapters use it, and the write rules are decided once on `ExposedProperty` (issue #35).

**Architecture:** today each adapter builds its own copy of the descriptors from the generated `EntityTable<TContext>`, and each has its own bridge from untyped input to typed `IApiCaller` calls. After this plan:
- A new Core folder `Sets` holds the family: `EntitySet`/`EntitySet<T>`, `EntityProperty`/`EntityProperty<T>`/`EntityProperty<T,TValue>`, `EntityNavigation`/`EntityNavigation<TParent>`, `EntityReference<TParent,TChild>` and `EntityCollection<TParent,TChild>`. It also holds the two visitors that close a type, the builder `EntitySets`, and `EntityKeys.Pack`.
- Each adapter plugs in one `AdapterProtocol`. It converts values, makes the bad-value exception, and makes the not-a-collection exception. `ODataProtocol` delegates to the existing `ValueConverter`, `GraphQLProtocol` to `GraphQLValueConverter`. Ordering stays on the property. Both `Order<TRoot>(query, path, …)` and `OrderingKey<TRoot>(path, …)` (OData's path-based forms) and GraphQL's path-less `Order(query, …)` live on `EntityProperty`. The by-name lookup with its `$orderby:` message moves into OData's `OrderByTranslator`.
- The adapters keep only their protocol side tables. OData keeps `ODataSchema`, which maps an EDM set to a Core `EntitySet` and holds the EDM model. GraphQL keeps `GraphQLSchemaModel`'s field records, plus a new `GraphQLSetReads<T>` that holds the GraphQL-only reads: `where` translation, keyset pages and counts.
- `EntitySet` erases the writes: `CreateItem`, `InsertAsync`, `UpdateAsync` (with `PropertyChange`s), `DeleteAsync` and `FindAsync`. It also takes over `WithoutNavigations`. The OData visitors `Inserter`, `Updater`, `Deleter`, `KeyReader` and `KeyValue` go. Reads that need `ApiQuery<T>` (`PathWalker`, `ExpandTranslator`, `OperationHandler.Composed`/`EntityResult`, `ReadBack`, GraphQL `OperationResolver.Composed`) close `T` with Core's `IEntitySetVisitor<TResult>`/`IEntityNavigationVisitor<TParent,TResult>`.
- **Built once per adapter, not once per table.** Each adapter builds its sets from the one `EntityTable<TContext>`, with its own protocol. The issue says "built once per `EntityTable` and shared". One shared instance would need the protocol passed to every `Literal`/`ClrValue` call, and Core's own callers of `IPropertyDescriptor.Literal` (`KeyPredicate.Of`, the translators) have no protocol to pass. Two small instances per table are the cheaper shape.
- **Key order rule:** a key is packed in the order of the EF Core primary key, which is `ExposedEntity.Keys`. That is already the EDM key order (`EdmModelFactory` adds keys from `entity.Keys`) and GraphQL's `Entity.Keys` order. A key given by name (an OData `KeySegment`) is matched by name onto that order. `EntityKeys.Pack` gives one value, or an `object[]` for a composite key.
- **Create rule (OData's):** `EntitySet<T>.CreateInstance` is the factory (`entry.CreateInstance ?? entry.Create?.Compile()`). `CreateExpression` is the body of `Create` only when it is a parameterless `new T()`, and `null` otherwise.
  - A factory that is not `new T()` still inserts, but cannot be projected. OData refuses `$expand` into such a type, as today. GraphQL leaves the set out with its existing "cannot be projected" warning, as it does for a set without a factory.
  - Why this rule:
    - `EntitySetEntry<T>` is public, and its doc allows any "expression creating a new, empty entity".
    - The generator only ever emits `new T()` or `null` (`TableEmitter.AppendEntity`), so only hand-written entries reach this case.
    - Throwing in a shared descriptor would break a working OData host. GraphQL cannot read a set it cannot project, so "left out with a warning" is the same treatment it already gives a set without a factory.
- **Write rules:** `ExposedProperty` gets `CanInsert` and `CanUpdate`, computed once in `ExposedModelBuilder` next to `IsSetByServer`.
  - The rule itself lives in `Writes/WriteRules`: `IsSetByServer(IProperty)` and `UpdateRefusal(IProperty)`. `ChangeOperation<T>` and `ReplaceOperation<T>.Copy` use the same `UpdateRefusal`.
  - `InsertOperation<T>` refuses no value. It only resets unset `OnAdd` values before each attempt, so it has no rule to share and is not touched.
  - `ODataSchema.IsIgnoredOnUpdate` and GraphQL's insert and update lists use the flags instead.

Side by side, today:

| Part | Identical | Differs, and why |
|---|---|---|
| Property `{T,TValue}` | template, get, set, `CanProject` rule, `Access`, `Literal` via `Literals.Of`, `Get`/`Set`, value message text | converter (`ValueConverter`: `ODataEnumValue`, enum numbers, flags; `GraphQLValueConverter`: GraphQL or CLR enum names only); exception (`ODataRequestException.BadRequest` / `GraphQLBadRequestException`); OData adds `IsValueType`, `DefaultValue` (PUT defaults), `GetBoxed`, path-based `Order<TRoot>`/`OrderingKey<TRoot>`; GraphQL has path-less `Order(ApiQuery<T>)` and `IGraphQLProperty.GetValue`/`ClrValue` |
| Reference / Collection | template, `Access`, `Any`/`All` via `CollectionQuantifier` | OData compiles the template when no getter is given (the builder always gives one), has `ReferencePath` (for `$orderby` through a reference) and the `AcceptAsync`/`Accept` visitors; GraphQL computes `CanProject` (`IsSettableRead`, unwrapping the collection `Convert`); not-a-collection text (`$filter: the navigation …` / `The navigation …`) |
| Entity set | name, typed property and navigation dictionaries, unique-name check, `FindProperty`/`FindNavigation` | create rule (above); OData `CanExpand`, by-name `Order`/`OrderingKey`, `CannotCreate`; GraphQL `ListAsync`/`CountAsync`/`Where`/`FindAsync`/`CreateItem`/`InsertAsync`/`UpdateAsync`/`DeleteAsync`/`WithoutNavigations` |
| Builder | the same three visitors over `EntitySetEntry<T>`, word for word | none |
| Exposure | both call `ExposedModelBuilder` | type arguments (`IPropertyDescriptor`/`INavigationDescriptor` vs `IGraphQLProperty`/`IGraphQLNavigation`) and rules (EDM types vs GraphQL scalars, names, `CanProject`); these rules are protocol and stay |
| Key packing | one value or an array | OData `ODataSchema.KeyOf` (EF order, by name, converting), `InsertHandler.Key` and `ExpandLinks.KeySegment` (EDM order, equal to EF order), `ReadHandler.ByKey` (URL `KeySegment` order); GraphQL `GraphQLEntitySet<T>.KeyOf`, `OperationInputs.KeyOf` (`Entity.Keys`, EF order) |
| Write rules | — | OData insert ignores `!CanWrite || IsSetByServer || IsConcurrencyToken`, update ignores that plus key and `ValueGenerated != Never`; GraphQL insert takes `CanWrite && !IsSetByServer && !token`, update `CanWrite && !IsKey && ValueGenerated == Never && !token` (no `IsSetByServer`); Core refuses key, token, generated |

**Tech Stack:** C# / .NET 11, EF Core, ODataLib, Hot Chocolate, xUnit with AwesomeAssertions, SQLite test databases.

**Spec:** GitHub issue #35 and its comment (`gh issue view 35 -R NocoreNL/little-monkey-gene --comments`). The shared brief is `/tmp/lmg-brief.md`. #32 (`IApiCaller` below the endpoint), #33 (Core folder layers) and #34 (operation results read once, `WithoutNavigations`) have landed.

## Global Constraints

- Behaviour does not change, except for these candidate changes. Each needs the owner's approval and each is pinned by a test. If one is rejected, its task says what to do instead.
  1. **GraphQL create rule.** A hand-written `EntitySetEntry<T>` whose `create` is not a parameterless `new T()` no longer throws `ArgumentException` at startup. The set is left out with the existing warning "Entity type X has no constructor without parameters that the generated code can call, so it cannot be projected; entity set 'S' is left out." (Task 4). If rejected: `GraphQLExposureRules.CheckSet` throws the old message when `set.CanCreate && set.CreateExpression is null`.
  2. **GraphQL update input with computed SQL.** A property with `HasComputedColumnSql` whose `ValueGenerated` was set back to `Never` leaves GraphQL's update input, as OData already ignores it on update. This is the only difference between GraphQL's update list and `CanUpdate` (Task 1). If rejected: `CanUpdate` drops the `!IsSetByServer` term, and OData's `CanUpdate` check adds it back locally.
  3. **OData key predicate order.** `ReadHandler.ByKey` joins the key parts in primary-key order instead of the order the URL gave. Only the SQL text changes, for a composite key written out of order. The rows are the same (Task 6).
  4. **Internal exceptions.** A key part without a value is an `InvalidOperationException` ("The key of 'S' has no value for 'P'.") in both adapters. Today GraphQL throws an `ArgumentException` with another text. Neither can be reached from a request. Both are server faults (`500`/`INTERNAL`) (Task 3).
- No `MakeGenericType`, `MakeGenericMethod` or request-time reflection. A type is closed only by a visitor. Every `T`/`TChild` of an entity type carries `[DynamicallyAccessedMembers(Trimming.EntityMembers)]`, on the classes and on the visitor methods. Trim and AOT analysis stays clean, and warnings are errors.
- `[DAM]` below stands for `[DynamicallyAccessedMembers(Trimming.EntityMembers)]`.
- Everything new is `internal`, apart from what is already public (`EntitySetEntry<T>` and the other entries are unchanged). Every public and internal member has a complete XML doc comment in the project's voice. Update the doc comments this invalidates: `ODataSchema`, `GraphQLSchemaModel`, the handlers, `ExposedProperty`, `ChangeOperation<T>` and `ReplaceOperation<T>`.
- New Core folder `Sets` gets its own layer after `InProcess` in `tests/LittleMonkeyGene.Core.Tests/Architecture/CoreFolderDependencyTests.cs`. It may reference every folder below it. No new known upward edge is added.
- Tests use AwesomeAssertions only. No test is weakened. The tests a task deletes are listed by name, each as moved (named target), merged, or obsolete (with the reason).
- CI: `.github/workflows/ci.yml` `--minimum-expected-tests` is the total from the final full run minus 10, and the comment above it is updated to that total. Lowering it is allowed only by the deleted tests this plan lists.
- Commits: lowercase area prefix and a present-tense outcome sentence. The body explains why and ends with `Part of #35` (the last task: `Fixes #35`), then a blank line and `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. Do not push.
- Every task ends green: run `dotnet build` (zero warnings), then `dotnet test` for the touched projects, and the full `dotnet test` in the last task. Report the exact pass/fail/total counts.

## Review Focus

- **Protocol conversion everywhere.** Every OData literal, key part and body value goes through `ODataProtocol` (enum numbers, `ODataEnumValue`, flags). Every GraphQL one goes through `GraphQLProtocol` (enum names only). A set built with the wrong protocol would accept `2` for a GraphQL enum. The internal test overloads therefore take entries, never built sets, and each adapter builds with its own protocol. Pinned by `ODataProtocolTests`, `GraphQLProtocolTests`, `FilterTranslatorTests` and the GraphQL `WhereTests`/`ScalarTests`.
- **A value that does not fit stays a client error.** It is `400` in OData and `INVALID_ARGUMENT` in GraphQL, never `500`, because `BadValue` is the protocol's exception. Pinned by `InsertTests.Bad_bodies_are_400_naming_the_property`, `PatchTests.Null_for_non_nullable_is_400` and GraphQL `InsertTests.Explicit_null_for_a_required_property_is_INVALID_ARGUMENT_and_inserts_nothing`.
- **Write rules.** Database defaults, update-only generated values, tokens, generated keys and setter-less properties are treated as today on insert, PATCH, PUT and in the GraphQL input types. Pinned by the `Database_default_*`, `Generated_*` and `Read_only_*` tests of OData `InsertTests`/`PatchTests`/`PutTests`, GraphQL `UpdateTests.Database_default_and_update_only_generated_properties_are_insert_input_fields_only`, and `EdmModelFactoryTests.Generated_properties_carry_the_core_term_of_their_write_rule`.
- **Composite keys written in any order.** PATCH, DELETE, a read by key and a bound action address the same row. Pinned by `DeleteTests.Composite_key_in_any_order_deletes_the_same_row` and the two tests Task 6 adds.
- **A create that is not `new T()`.** OData inserts through it and refuses `$expand` into the type. GraphQL leaves the set out with a warning. Pinned by Core `EntitySetsTests.Factory_that_is_not_a_parameterless_constructor_call_inserts_but_does_not_project` and GraphQL `SchemaModelTests.Entity_whose_create_is_not_a_parameterless_constructor_call_is_left_out_with_a_warning`.

---

### Task 1: Core decides which exposed properties an insert or an update takes

**Files:**
- Create: `src/LittleMonkeyGene.Core/Writes/WriteRules.cs`.
- Modify: `src/LittleMonkeyGene.Core/Exposure/ExposedProperty.cs` and `ExposedModelBuilder.cs`. The private `IsSetByServer` and its `ComputedColumnSqlAnnotation` move to `WriteRules`.
- Modify: `src/LittleMonkeyGene.Core/Pipeline/ChangeOperation{T}.cs` (`Unchangeable`: the key, token and generated checks become one `WriteRules.UpdateRefusal` call, in the same order).
- Modify: `src/LittleMonkeyGene.Core/Pipeline/ReplaceOperation{T}.cs` (`Copy`: `WriteRules.UpdateRefusal(property) is null` replaces the three checks).
- Modify: `src/LittleMonkeyGene.OData/Edm/ODataSchema.cs`:
  - delete both `IsIgnoredOnUpdate` overloads;
  - add `CanInsert(set, property)` and `CanUpdate(set, property)`;
  - keep `IsComputed`, which is the EDM `Core.Computed` rule;
  - `EdmModelFactory.AnnotateWrites` is unchanged.
- Modify: `src/LittleMonkeyGene.OData/Http/ResourceReader.cs` (`IsIgnored` becomes `!(update ? schema.CanUpdate : schema.CanInsert)(set, name)`) and `UpdateHandler.cs` (`AddDefaults` skips a property when it is given or `!schema.CanUpdate(set, name)`).
- Modify: `src/LittleMonkeyGene.GraphQL/Schema/GraphQLSchemaBuilder.cs` (`BuildEntity`: `inserts` takes `property.CanInsert`, `updates` takes `property.CanUpdate`) and `GraphQLSchemaModel.cs` (drop `Scalar.IsGenerated`, which nothing else reads).
- Test: `tests/LittleMonkeyGene.Core.Tests/ExposedModelTests.cs` and `tests/LittleMonkeyGene.OData.Tests/EdmModelFactoryTests.cs`.

**Interfaces:**
- Produces `internal static class WriteRules` (Writes):
  - `internal static bool IsSetByServer(IProperty property)`: today's body.
  - `internal static string? UpdateRefusal(IProperty property)`: `"it is part of the key"`, `"it is a concurrency token"`, `"its value is generated"` (checked in that order), or `null`.
- Produces `ExposedProperty<TProperty>(IProperty Property, TProperty Descriptor, bool IsKey, bool IsSetByServer, bool CanInsert, bool CanUpdate)`:
  - `CanInsert = Descriptor.CanWrite && !IsSetByServer && !Property.IsConcurrencyToken`;
  - `CanUpdate = Descriptor.CanWrite && !IsSetByServer && WriteRules.UpdateRefusal(Property) is null`.
- Produces `internal bool ODataSchema.CanInsert(ODataEntitySet set, string property)` and `CanUpdate(ODataEntitySet set, string property)`. Both are `false` for a property that is not exposed.

- [ ] **Step 1: Write the failing tests.**
  - In `ExposedModelTests`, add to `Gauge` an `int Version` (`IsConcurrencyToken()`), an `int Frozen` (exposed as `new TestProperty("Frozen", typeof(int), CanWrite: false)`) and an `int Pinned` (`HasComputedColumnSql("Plain + 1").ValueGeneratedNever()`).
  - `Insert_and_update_take_what_the_write_rules_allow(string property, bool canInsert, bool canUpdate)`, with:
    - `Id` (false, false), `Plain` (true, true), `Defaulted` (true, false), `Stamped` (true, false);
    - `Revision` (false, false), `Total` (false, false), `Version` (false, false), `Frozen` (false, false), `Pinned` (false, false).
  - `Update_refusal_names_the_rule(string property, string? reason)`: `Id` → `"it is part of the key"`, `Version` → `"it is a concurrency token"`, `Stamped` → `"its value is generated"`, `Plain` → `null`. Use `WriteRules.UpdateRefusal` on the Gauge model's `IProperty`.
  - In `EdmModelFactoryTests` (memos, lines 386–388), replace `IsIgnoredOnUpdate(memos, x).Should().BeTrue()` with `CanUpdate(memos, x).Should().BeFalse()` for `Priority` and `Stamped`, and `Text` with `CanUpdate(...).Should().BeTrue()`. Add `CanInsert(memos, "Priority")` and `CanInsert(memos, "Stamped")`, both `.BeTrue()`.
- [ ] **Step 2: Run** `dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*ExposedModelTests"`. Expected: build error, because `CanInsert`/`WriteRules` do not exist yet.
- [ ] **Step 3: Implement** the interfaces. In GraphQL, `tokens` stays: it still feeds `Entity` and the field-name check.
- [ ] **Step 4: Run** the four test projects, each with `dotnet test --project tests/<Project>`: Core, OData, GraphQL and EndToEnd. Expected: all pass, Gauge `Pinned` included (accepted change 2). These pin what is kept:
  - Core: `UpdatePipelineTests` (the key and token messages), `ReplacePipelineTests.Replace_keeps_generated_and_token_values`, `ExposedModelTests.Set_by_server_is_what_the_database_always_sets_on_insert`.
  - OData: `InsertTests.Generated_key_and_token_in_the_body_are_ignored`, `Read_only_and_generated_properties_are_ignored_on_insert`, `Database_default_and_update_only_generated_values_are_taken_on_insert`; the `PatchTests` and `PutTests` `*_ignored*`/`*_keeps_*` tests; `EdmModelFactoryTests.Tokens_and_generated_properties_are_computed`.
  - GraphQL: `InsertTests.Generated_key_is_not_in_the_input_type`; `UpdateTests.Token_property_is_not_an_input_field`, `Generated_on_update_property_is_not_an_input_field`, `Database_default_and_update_only_generated_properties_are_insert_input_fields_only`; `SchemaModelTests.Insert_inputs_leave_out_generated_computed_and_read_only_properties`; `DeleteTests.Soft_delete_flag_is_no_input`.
- [ ] **Step 5: Commit** `core: which exposed properties an insert or an update takes is decided once, next to IsSetByServer` (Part of #35). In the body, name accepted change 2.

### Task 2: Core describes entity sets, properties and navigations once

**Files:**
- Create in `src/LittleMonkeyGene.Core/Sets/`: `AdapterProtocol.cs`, `EntityProperty.cs`, `EntityProperty{T}.cs`, `EntityProperty{T,TValue}.cs`, `EntityNavigation.cs`, `EntityNavigation{TParent}.cs`, `EntityReference{TParent,TChild}.cs`, `EntityCollection{TParent,TChild}.cs`, `EntitySet.cs`, `EntitySet{T}.cs`, `IEntitySetVisitor{TResult}.cs`, `IEntityNavigationVisitor{TParent,TResult}.cs` and `EntitySets.cs`.
- Modify: `tests/LittleMonkeyGene.Core.Tests/Architecture/CoreFolderDependencyTests.cs`: append the layer `["Sets"]` after `["InProcess"]`.
- Test: `tests/LittleMonkeyGene.Core.Tests/Sets/TestProtocol.cs`, `EntityDescriptorTests.cs` and `EntitySetsTests.cs` (all new). Use the Core `Shop` models (`Product`, `Category`).

**Interfaces** (all `internal`; the bodies are today's code, merged as the side-by-side table says):
- `abstract class AdapterProtocol`:
  - `abstract bool TryConvert(object? value, Type target, out object? result)`;
  - `abstract Exception BadValue(string message)`;
  - `abstract Exception NotACollection(string navigation)`.
- `abstract class EntityProperty : IPropertyDescriptor`. Members:
  - `string Name`, `abstract Type ValueType`, `abstract bool IsValueType`, `abstract object? DefaultValue`, `abstract bool CanWrite`;
  - `abstract LambdaExpression Template`, `abstract bool CanProject`;
  - `abstract Expression Access(Expression instance)`, `abstract Expression Literal(object? value)`, `abstract object? ClrValue(object? value)`, `abstract object? GetValue(object item)`;
  - `abstract ApiQuery<TRoot> Order<TRoot>(ApiQuery<TRoot> query, LambdaExpression path, bool descending, bool then) where TRoot : class`;
  - `abstract NavigationOrdering OrderingKey<TRoot>(LambdaExpression path, bool descending) where TRoot : class`.
- `abstract class EntityProperty<T> : EntityProperty where T : class`: `abstract object? Get(T item)`, `abstract void Set(T item, object? value)`, `abstract ApiQuery<T> Order(ApiQuery<T> query, bool descending, bool then)` (GraphQL's `query.Sort(_template, …)`).
- `sealed class EntityProperty<T, TValue> : EntityProperty<T>`, with constructor `(string name, Expression<Func<T, TValue>> template, Func<T, TValue> get, Action<T, TValue>? set, AdapterProtocol protocol)`.
  - Conversion: `protocol.TryConvert(value, typeof(TValue), out var c) ? (TValue)c! : throw protocol.BadValue(...)`.
  - The `BadValue` message is `$"The value '{Excerpt.Of(value)}' is not valid for property '{Name}' of type {TypeNames.Of(typeof(TValue))}."`.
- `abstract class EntityNavigation : INavigationDescriptor`: `string Name`, `abstract Type TargetType`, `abstract bool IsCollection`, `abstract bool CanProject`, `abstract LambdaExpression? ReferencePath`, `Access`, `Any`, `All`, `abstract object? GetValue(object item)`.
- `abstract class EntityNavigation<TParent> : EntityNavigation where TParent : class`, with `abstract TResult Accept<TResult>(IEntityNavigationVisitor<TParent, TResult> visitor)`.
- `sealed class EntityReference<TParent, [DAM] TChild>(string name, Expression<Func<TParent, TChild?>> template, Func<TParent, TChild?> get, AdapterProtocol protocol)`.
  - `Template` is public to the assembly.
  - `Any`/`All` throw `protocol.NotACollection(Name)`.
- `sealed class EntityCollection<TParent, [DAM] TChild>(string name, Expression<Func<TParent, IEnumerable<TChild>>> template, Func<TParent, IEnumerable<TChild>?> get)`.
- `CanProject` on both navigation types is GraphQL's `IsSettableRead`.
- `interface IEntitySetVisitor<out TResult>`, with `TResult Visit<[DAM] T>(EntitySet<T> set) where T : class`.
- `interface IEntityNavigationVisitor<TParent, out TResult> where TParent : class`, with `VisitReference<[DAM] TChild>(EntityReference<TParent, TChild>)` and `VisitCollection<[DAM] TChild>(EntityCollection<TParent, TChild>)`.
- `abstract class EntitySet : IEntitySetDescriptor<EntityProperty, EntityNavigation>`. Members:
  - `string Name`, `abstract Type ClrType`, `abstract NewExpression? CreateExpression`, `abstract bool CanCreate`;
  - `abstract EntityProperty? Property(string name)`, `abstract EntityNavigation? Navigation(string name)`;
  - `abstract bool CanProject(IEnumerable<string> keys)` (OData's `CanExpand`);
  - `abstract TResult Accept<TResult>(IEntitySetVisitor<TResult> visitor)`.
- `sealed class EntitySet<[DAM] T> : EntitySet`:
  - constructor `(string name, Expression<Func<T>>? create, Func<T>? createInstance, IReadOnlyList<EntityProperty<T>> properties, IReadOnlyList<EntityNavigation<T>> navigations)`, which never throws for a create that is not `new T()`;
  - `Func<T>? CreateInstance`, `IReadOnlyList<EntityProperty<T>> Properties`, `IReadOnlyList<EntityNavigation<T>> Navigations`;
  - `EntityProperty<T>? FindProperty(string name)`, `EntityNavigation<T>? FindNavigation(string name)`;
  - `ArgumentException` on two descriptors of one name.
- `static class EntitySets`:
  - `IReadOnlyList<EntitySet> Build(IReadOnlyList<EntitySetEntry> entries, AdapterProtocol protocol)`;
  - `EntitySet<T> Of<[DAM] T>(EntitySetEntry<T> entry, AdapterProtocol protocol) where T : class`;
  - the factory is `entry.CreateInstance ?? entry.Create?.Compile()`.

- [ ] **Step 1: Write the failing tests.**
  - `TestProtocol`: converts `null`, an instance of the target, and numbers through `NumberConversion`. `BadValue` and `NotACollection` return a test-local `TestProtocolException`; the latter's message is `"not a collection: " + navigation`.
  - `EntityDescriptorTests`. Moved from `OData.Tests/DescriptorTests` and `GraphQL.Tests/DescriptorTests`, with their assertions kept:
    - `Set_exposes_name_type_and_factory`;
    - `Create_expression_is_kept_only_for_a_parameterless_constructor_call`, which also asserts that `CreateInstance` is kept for `() => new Product { Name = "x" }`;
    - `Two_descriptors_of_one_name_fail`;
    - `Property_can_project_only_a_settable_property_read_on_its_parameter`, merged with GraphQL `Templates_are_what_a_selection_accepts`;
    - `Navigation_can_project_only_a_settable_property_read_on_its_parameter`: a collection read as `IEnumerable<T>` can project; a getter-only navigation cannot;
    - `Collection_navigation_reports_its_target`;
    - `Access_inlines_the_template`, merged from both;
    - `Literal_is_a_member_read_on_a_closure_constant`, merged with GraphQL `Literal_converts_to_the_property_type_as_a_parameter`;
    - `Get_and_set_use_the_typed_delegates`, `Property_without_setter_cannot_be_written` (`InvalidOperationException`), `Order_refuses_a_path_that_does_not_lead_to_the_declaring_type`, `Collections_test_any_and_all`.
  - `EntityDescriptorTests`, new:
    - `Value_the_protocol_cannot_convert_is_refused_with_the_protocols_exception`: `Literal("x")` on an `int` property throws `TestProtocolException` with the message `"The value 'x' is not valid for property 'Id' of type Int32."`;
    - `Reference_any_and_all_throw_the_protocols_not_a_collection`;
    - `Reference_has_a_path_and_a_collection_none`: `ReferencePath` is the template for a reference and `null` for a collection.
  - `EntitySetsTests`. Moved and merged from both `DescriptorBuilderTests`:
    - `Builds_one_set_per_entry_in_order_at_its_entity_type`;
    - `Takes_the_factory_for_inserts_and_the_expression_for_projections`;
    - `Factory_without_expression_inserts_but_does_not_project`;
    - `Expression_without_factory_is_compiled_for_inserts`;
    - `Properties_keep_value_type_and_writability`;
    - `Navigations_keep_their_kind_target_and_getter`.
  - `EntitySetsTests`, new:
    - `Factory_that_is_not_a_parameterless_constructor_call_inserts_but_does_not_project`: an entry with `() => Make()`. `CanCreate` is true, `CreateInstance()` gives `Make()`'s entity, `CreateExpression` is null, `CanProject(["Id"])` is false, and no exception is thrown;
    - `Every_descriptor_converts_with_the_protocol_it_was_built_with`;
    - `Set_visitor_closes_the_entity_type`: a visitor returning `typeof(T)` gives `typeof(Product)`;
    - `Navigation_visitor_closes_the_target_type`.
- [ ] **Step 2: Run** `dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*EntityDescriptorTests"`, then the same for `"*EntitySetsTests"`. Expected: build error, because `EntitySet` does not exist yet.
- [ ] **Step 3: Implement** the interfaces. Nothing outside the tests uses them yet.
- [ ] **Step 4: Run** `dotnet test --project tests/LittleMonkeyGene.Core.Tests`. Expected: all pass, including `CoreFolderDependencyTests` with the new layer and no new known edge.
- [ ] **Step 5: Commit** `core: entity sets, properties and navigations are described once, for both adapters` (Part of #35).

### Task 3: Core's entity set writes and finds through `IApiCaller` without its type

**Files:**
- Modify: `src/LittleMonkeyGene.Core/Sets/EntitySet.cs` and `EntitySet{T}.cs`, which take over GraphQL's bridge. Their bodies are `GraphQLEntitySet<T>`'s `CreateItem`, `InsertAsync`, `UpdateAsync` closure, `DeleteAsync`, `FindAsync` and `WithoutNavigations`/`Copier`.
- Create: `src/LittleMonkeyGene.Core/Sets/EntityKeys.cs`.
- Test: `tests/LittleMonkeyGene.Core.Tests/Sets/EntitySetFacadeTests.cs` and `EntityKeysTests.cs` (new). Build the caller as `InProcessUpdateDeleteTests` does, for Shop and Ledger.

**Interfaces:**
- Consumes the Task 2 types.
- Produces on `EntitySet` (abstract; `EntitySet<T>` implements; an argument of another entity type is `ArgumentException`):
  - `object CreateItem(IReadOnlyList<(EntityProperty Property, object? Value)> values)`: a new entity from the factory, each value set through its property (converted). Without a factory, `InvalidOperationException($"Entity set '{Name}' cannot create entities.")`.
  - `Task<ApiResult<object>> InsertAsync(IApiCaller caller, object item, CancellationToken cancellationToken)`.
  - `Task<ApiResult<Versioned<object>>> UpdateAsync(IApiCaller caller, object key, IReadOnlyList<PropertyChange> changes, ConcurrencyToken? expected, CancellationToken cancellationToken)`. Each change becomes `c.Add(change.Path, change.Value)`. The values are already converted. An empty list still runs the update.
  - `Task<ApiResult> DeleteAsync(IApiCaller caller, object key, ConcurrencyToken? expected, CancellationToken cancellationToken)`.
  - `Task<ApiResult<object?>> FindAsync(IApiCaller caller, IReadOnlyList<(EntityProperty Property, object? Value)> key, EntitySelection selection, int? collectionLimit, CancellationToken cancellationToken)`.
  - `IReadOnlyList<object> WithoutNavigations(IReadOnlyList<object> rows)`: moved unchanged from GraphQL, `TokenTable.Copy` included.
- Produces `static object EntityKeys.Pack(IReadOnlyList<(EntityProperty Property, object? Value)> parts, string setName)`:
  - the parts come in primary-key order;
  - each part is converted with `ClrValue`;
  - a `null` after conversion is `InvalidOperationException($"The key of '{setName}' has no value for '{property.Name}'.")`;
  - one part gives the value, more give an `object[]`.

- [ ] **Step 1: Write the failing tests.**
  - `EntitySetFacadeTests`:
    - `CreateItem_sets_the_given_values_converted_and_keeps_the_rest`: `Price` given as `11` (`int`) becomes `11m`; `Name` keeps the constructor's value.
    - `CreateItem_without_a_factory_throws`.
    - `CreateItem_refuses_a_property_of_another_set`.
    - `Insert_through_the_set_returns_the_new_entity`: Shop `Category`; the row exists afterwards.
    - `Update_through_the_set_applies_each_change_and_gives_the_token`: Ledger `Account` 1 with `LedgerDb.FirstVersion`. `Name` changes, and `Token` is not `null` and differs from the first.
    - `Update_with_no_changes_still_runs_the_update`: with no changes, a stale token still fails with `ProblemKind.PreconditionFailed`.
    - `Delete_through_the_set_removes_the_row`.
    - `Find_reads_the_entity_with_a_key_shaped_by_the_selection`: `Product` Hammer with `{ Id, Name }` gives `Price` 0.
    - `Find_of_a_missing_key_is_null`.
    - `WithoutNavigations_copies_scalars_and_tokens_but_no_navigations`.
  - `EntityKeysTests`:
    - `Single_key_is_one_value`;
    - `Composite_key_is_an_array_in_the_given_order`;
    - `Parts_are_converted_by_their_property` (`long` 1 for an `int` key gives `int` 1);
    - `Part_without_a_value_is_refused` (the message above).
- [ ] **Step 2: Run** `dotnet test --project tests/LittleMonkeyGene.Core.Tests --filter-class "*EntitySetFacadeTests"`, then `--filter-class "*EntityKeysTests"`. Expected: build error.
- [ ] **Step 3: Implement** as above.
- [ ] **Step 4: Run** `dotnet test --project tests/LittleMonkeyGene.Core.Tests`. Expected: all pass.
- [ ] **Step 5: Commit** `core: an entity set inserts, updates, deletes and finds through IApiCaller without its type` (Part of #35). In the body, name accepted change 4.

### Task 4: GraphQL reads and writes through Core's entity sets

**Files:**
- Delete: in `src/LittleMonkeyGene.GraphQL/Descriptors/`, `GraphQLCollection.cs`, `GraphQLDescriptorBuilder.cs`, `GraphQLEntitySet.cs`, `GraphQLEntitySet{T}.cs`, `GraphQLNavigation.cs`, `GraphQLProperty{T}.cs`, `GraphQLProperty{T,TValue}.cs`, `GraphQLReference.cs`, `IGraphQLNavigation.cs`, `IGraphQLProperty.cs` and `IGraphQLSetVisitor.cs`.
- Create: in `src/LittleMonkeyGene.GraphQL/Descriptors/`, `GraphQLProtocol.cs`, `GraphQLSetReads.cs` and `GraphQLSetReads{T}.cs`. The latter gets `GraphQLEntitySet<T>`'s `ListAsync` (both overloads), `CountAsync`, `Filtered` and `Where`.
- Modify: `GraphQLComposedSet{T}.cs` (takes `GraphQLSetReads<T>`) and `IGraphQLListSource.cs` (`columns` is `(EntityProperty Property, bool Descending)`).
- Modify: `GraphQLApiServiceCollectionExtensions.cs`. The internal overload takes `Func<IReadOnlyList<EntitySetEntry>> entries`. The table path becomes `EntitySets.Build(table.Sets, GraphQLProtocol.Instance)`.
- Modify: `Execution/GraphQLService{TContext}.cs`; `Schema/GraphQLExposureRules.cs` (`ExposureRules<EntityProperty, EntityNavigation>`; `RefuseSet` reads `((EntitySet)set).CreateExpression`); `GraphQLSchemaBuilder.cs`; `GraphQLSchemaModel.cs`.
- Modify `Execution/`:
  - `InsertResolver.cs`, `DeleteResolver.cs`, `MutationInputs.cs`, `MutationPayloads.cs`, `SelectionBuilder.cs`, `KeysetPredicate.cs` (`EntityProperty<T>`);
  - `UpdateResolver.cs`: builds `PropertyChange([scalar.Name], scalar.Descriptor.ClrValue(value))` before calling, so a bad value is refused before anything runs, as today. It answers `result.Value.Item`;
  - `OperationInputs.cs`: `KeyOf` becomes `EntityKeys.Pack(parts, bound.Set.Name)`;
  - `OperationResolver.cs`: `Composed : IEntitySetVisitor<Task<object?>>`;
  - `ReadResolvers.cs`: `ListAsync<T>` takes `EntitySet<T>`; pages read `entity.Reads`; `Where` is `entity.Reads.Where`.
- Test: delete `tests/LittleMonkeyGene.GraphQL.Tests/DescriptorTests.cs` and `DescriptorBuilderTests.cs`; create `GraphQLProtocolTests.cs`.
- Test fixtures: `Models/DescriptorTables.cs` and `Models/Ledger.cs` become `EntitySetEntry<T>` lists. Rewrite mechanically:
  - `GraphQLProperty<` → `PropertyEntry<`, `GraphQLReference<` → `ReferenceEntry<`, `GraphQLCollection<` → `CollectionEntry<` (same arguments);
  - `new GraphQLEntitySet<T>(…)` → `new EntitySetEntry<T>(…)`;
  - typed access in a test goes through `EntitySets.Of(entry, GraphQLProtocol.Instance)`.
- Test fixtures, other files: `SchemaModelTests.cs` and `Http/StartupValidationTests.cs`.

**Interfaces:**
- Consumes `EntitySet`, `EntitySet<T>`, `EntityProperty`, `EntityNavigation`, `EntitySets.Build`/`Of`, `EntityKeys.Pack` and the facade (Tasks 2–3), and `ExposedProperty.CanInsert`/`CanUpdate` (Task 1).
- Produces `sealed class GraphQLProtocol : AdapterProtocol`, with `static readonly GraphQLProtocol Instance`:
  - `TryConvert` is `GraphQLValueConverter.TryConvert`;
  - `BadValue(m)` is `new GraphQLBadRequestException(m)`;
  - `NotACollection(n)` is `new GraphQLBadRequestException($"The navigation '{n}' leads to a single entity, not a collection.")`.
- Produces `abstract class GraphQLSetReads : IGraphQLListSource`, with `abstract LambdaExpression Where(GraphQLSchemaModel.Entity entity, IValueNode where, GraphQLOptions options)`.
- Produces `sealed class GraphQLSetReads<[DAM] T>(EntitySet<T> set) : GraphQLSetReads`, which also has `ListAsync(Func<IApiCaller, ApiQuery<T>> root, …)` and `CountAsync(root, …)` for `GraphQLComposedSet<T>`.
- `GraphQLSchemaModel.Entity` gets:
  - `EntitySet Set`;
  - `GraphQLSetReads Reads`, built in `BuildEntity` with `set.Accept(ReadsBuilder.Instance)` (a private `IEntitySetVisitor<GraphQLSetReads>`);
  - `Scalar.Descriptor : EntityProperty` and `Navigation.Descriptor : EntityNavigation`.
- `CanInsert` becomes `set.CanCreate && insertInputs.Count > 0`.

- [ ] **Step 1: Write the failing tests.**
  - `GraphQLProtocolTests`. Moved from `GraphQL.Tests/DescriptorTests`, each run against a property built with `GraphQLProtocol.Instance`:
    - `Literal_refuses_a_value_that_does_not_fit` (its `InlineData` kept);
    - `Literal_refuses_an_undefined_enum_name`;
    - `Get_and_set_convert_values` (enum by GraphQL name).
  - `GraphQLProtocolTests`, new: `Reference_any_is_a_bad_request_naming_the_navigation`.
  - `SchemaModelTests.Entity_whose_create_is_not_a_parameterless_constructor_call_is_left_out_with_a_warning`: a `Category` entry with `() => Make()` gives no `Categories` entity and the exact warning of accepted change 1.
  - The other tests deleted with the two files, and where each goes:
    - `Templates_are_what_a_selection_accepts` → Core `EntityDescriptorTests.Property_can_project_only_*` (merged);
    - `Two_descriptors_of_one_name_fail`, `Literal_converts_to_the_property_type_as_a_parameter`, `Access_inlines_the_template` and `Collections_test_any_and_all` → Core (moved or merged in Task 2);
    - every `DescriptorBuilderTests` test → Core `EntitySetsTests`;
    - `Create_must_call_the_parameterless_constructor` is obsolete: it pinned the startup throw that accepted change 1 removes, and the new `SchemaModelTests` test pins the replacement.
- [ ] **Step 2: Run** `dotnet test --project tests/LittleMonkeyGene.GraphQL.Tests --filter-class "*GraphQLProtocolTests"`. Expected: build error.
- [ ] **Step 3: Implement.** Rewrite the fixtures, then the source. `grep -rn "GraphQLEntitySet\|GraphQLProperty\|GraphQLNavigation\|IGraphQLSetVisitor\|GraphQLDescriptorBuilder" src tests` has no match. Build with zero warnings.
- [ ] **Step 4: Run** `dotnet test --project tests/LittleMonkeyGene.GraphQL.Tests`, then `dotnet test --project tests/LittleMonkeyGene.EndToEnd.Tests`. Expected: all pass. These pin what is kept:
  - `InsertTests`, `UpdateTests`, `DeleteTests` (`Composite_key_deletes_the_right_row`, `Malformed_token_is_invalid_argument`), `IdentityKeyTests`;
  - `CommittedFallbackTests`, the three `ActionFieldTests.Committed_*`, `FunctionFieldTests`, `PagingTests`, `WhereTests`, `QuerySourceTests`, `ScalarTests`;
  - `SchemaModelTests` (`Entity_without_a_template_is_left_out_with_a_warning`, `Hand_written_entry_with_only_the_expression_can_be_inserted`, `Scalars_and_navigations_carry_their_descriptors`);
  - `StartupValidationTests.AddGraphQLApi_builds_the_sets_from_the_entity_table`;
  - the `Parity` tests.
- [ ] **Step 5: Commit** `graphql: the adapter reads and writes through Core's entity sets` (Part of #35). In the body, name accepted change 1 and the obsolete test.

### Task 5: OData reads through Core's entity sets

**Files:**
- Delete: in `src/LittleMonkeyGene.OData/Descriptors/`, `IODataNavigationVisitor.cs`, `IODataNavigationVisitor{TParent,TResult}.cs`, `IODataSetVisitor.cs`, `IODataSetVisitor{TResult}.cs`, `ODataCollection.cs`, `ODataDescriptorBuilder.cs`, `ODataEntitySet.cs`, `ODataEntitySet{T}.cs`, `ODataNavigation.cs`, `ODataProperty{T}.cs`, `ODataProperty{T,TValue}.cs` and `ODataReference.cs`. `ODataOperation.cs` and `ValueConverter.cs` stay.
- Create: `src/LittleMonkeyGene.OData/Descriptors/ODataProtocol.cs`.
- Modify: `ODataServiceCollectionExtensions.cs` (the internal overload takes `Func<IReadOnlyList<EntitySetEntry>>`; the table path is `EntitySets.Build(table.Sets, ODataProtocol.Instance)`) and `Http/ODataService.cs`.
- Modify: `Edm/ODataSchema.cs`, `EdmModelFactory.cs`, `CapabilityAnnotations.cs` and `ODataExposureRules.cs`. These switch to `ExposedModel<EntityProperty, EntityNavigation>` and `ExposureRules<EntityProperty, EntityNavigation>`, and from `ODataEntitySet` to `EntitySet`.
- Modify: `Http/ODataRequestException.cs`: add `CannotCreate(EntitySet set)`, which has `ODataEntitySet<T>.CannotCreate`'s message.
- Modify: `Query/OrderByTranslator.cs`: a private `Order<TRoot>(EntitySet set, ApiQuery<TRoot> query, LambdaExpression path, string property, bool descending, bool then)` and `OrderingKey<TRoot>(EntitySet set, LambdaExpression path, string property, bool descending)`. Both throw today's `$orderby: '{property}' is not a property of {T}.`, which now names `set.ClrType.Name`.
- Modify `Http/`, renames and the Core visitors only:
  - `PathWalker.cs`: `IEntitySetVisitor<Task>`, and `Hop<TParent> : IEntityNavigationVisitor<TParent, Task>`;
  - `OperationHandler.cs`: `Composed` and `EntityResult` are `IEntitySetVisitor<Task>`; `KeyReader` becomes `IEntitySetVisitor<object>` until Task 6;
  - `ExpandLinks.cs`: `KeyValue` becomes `IEntitySetVisitor<object?>` until Task 6;
  - `ReadHandler.cs`, `ReadBack.cs`, `ResourceReader.cs`, `ResourceWriter.cs`, `ETags.cs`, `ODataReadTarget.cs`;
  - `InsertHandler.cs`, `UpdateHandler.cs` and `DeleteHandler.cs`: their visitors become `IEntitySetVisitor<Task>` until Task 6.
- Modify `Query/`: `ExpandTranslator.cs` (`BranchBuilder<TParent> : IEntityNavigationVisitor<TParent, ExpandBranch>`), `ExpandTree.cs`, `FilterTranslator.cs` and `ODataQueryOptions.cs`.
- Test: delete `tests/LittleMonkeyGene.OData.Tests/DescriptorTests.cs` and `DescriptorBuilderTests.cs`; create `ODataProtocolTests.cs`.
- Test fixtures: `Models/Sales.cs`, `Models/Ledger.cs`, `Models/DescriptorTables.cs`, `Http/DerivedBindingTests.cs`, `Http/ExpandPagingTests.cs`, `Http/StartupValidationTests.cs`, `Http/SkeletonTests.cs` and `Query/FilterTranslatorTests.cs` become entries. Rewrite as in Task 4, with two additions:
  - an `ODataCollection<A, B>("X", e => e.X)` or `ODataReference` without a getter gets `e => e.X` as its getter;
  - the four-argument `ODataEntitySet<T>(name, create, props, navs)` becomes `new EntitySetEntry<T>(name, create, null, props, navs)`.

**Interfaces:**
- Consumes the Task 2–3 types.
- Produces `sealed class ODataProtocol : AdapterProtocol`, with `static readonly ODataProtocol Instance`:
  - `TryConvert` is `ValueConverter.TryConvert`;
  - `BadValue(m)` is `ODataRequestException.BadRequest(m)`;
  - `NotACollection(n)` is `ODataRequestException.BadRequest($"$filter: the navigation '{n}' leads to a single entity, not a collection.")`.
- `ODataSchema`:
  - `FindSet(IEdmEntitySet)` and `FindSet(Type)` return `EntitySet?`;
  - `Property(EntitySet, string)` returns `EntityProperty?`, and `Navigation(EntitySet, string)` returns `EntityNavigation?`;
  - `ExposedProperties<T>(EntitySet<T>)` returns `IReadOnlyList<EntityProperty<T>>`, and `ExposedNavigations<T>(EntitySet<T>)` returns `IReadOnlyList<EntityNavigation<T>>`;
  - `CanInsert`/`CanUpdate`/`IsComputed` take `EntitySet`.
- `ODataEntitySet.CanExpand` callers use `EntitySet.CanProject`, and `GetBoxed` callers use `GetValue`.

- [ ] **Step 1: Write the failing tests.**
  - `ODataProtocolTests`. Moved from `OData.Tests/DescriptorTests`, each against a property built with `ODataProtocol.Instance`, assertions and `InlineData` kept:
    - `Literal_converts_to_the_enum`, `Literal_accepts_an_odata_enum_value`, `Literal_null_on_a_nullable_property`, `Bad_literal_names_the_property`;
    - `Integer_out_of_range_of_the_enum_underlying_type_is_refused`;
    - `Flags_combination_of_defined_members_is_accepted`, `Flags_value_with_undefined_bits_or_names_is_refused`, `Enum_name_must_be_a_single_defined_name`;
    - `Integer_refuses_a_double_that_is_not_exactly_whole`, `Integer_accepts_a_whole_double`, `Finite_value_too_large_for_a_float_is_refused`;
    - `Message_names_the_underlying_type_of_a_nullable_property`.
  - `ODataProtocolTests`, new: `Reference_any_is_a_bad_request_naming_filter`, which checks that the message starts with `"$filter: the navigation"`.
  - The other tests deleted with the two files, and where each goes:
    - `Set_exposes_name_type_and_factory`, `Create_expression_is_kept_only_for_a_parameterless_constructor_call`, `Property_can_project_only_a_settable_property_read_on_its_parameter`, `Collection_navigation_reports_its_target`, `Access_replaces_the_template_parameter`, `Literal_is_a_member_read_on_a_closure_constant`, `Get_and_set_use_the_typed_delegates`, `Property_without_setter_cannot_be_written` and `Order_refuses_a_path_that_does_not_lead_to_the_declaring_type` → Core `EntityDescriptorTests` (Task 2);
    - every `DescriptorBuilderTests` test → Core `EntitySetsTests`;
    - `Navigation_reads_its_value_through_its_template_when_given_no_getter` is obsolete: the getter is no longer optional, because `ReferenceEntry`/`CollectionEntry` require one and the builder always passed it.
- [ ] **Step 2: Run** `dotnet test --project tests/LittleMonkeyGene.OData.Tests --filter-class "*ODataProtocolTests"`. Expected: build error.
- [ ] **Step 3: Implement.** Rewrite the fixtures, then the source. `grep -rn "ODataEntitySet\|ODataProperty<\|ODataNavigation<\|ODataReference<\|ODataCollection<\|IODataSetVisitor\|IODataNavigationVisitor\|ODataDescriptorBuilder" src tests` has no match. Build with zero warnings.
- [ ] **Step 4: Run** `dotnet test --project tests/LittleMonkeyGene.OData.Tests`, then `dotnet test --project tests/LittleMonkeyGene.EndToEnd.Tests`. Expected: all pass. These pin what is kept:
  - `ReadTests`, `NavigationPathTests`, `ExpandTests`, `ExpandRefusalTests` (`$expand` into a type without `new T()`), `ExpandPagingTests`;
  - `FunctionTests`, `OperationPathTests`, `DerivedBindingTests`, `SkeletonTests`, `StartupValidationTests`;
  - `FilterTranslatorTests`, the `Query` `$orderby` tests;
  - `EdmModelFactoryTests` (`A_set_without_a_constructible_type_is_not_insertable`, `Exposed_descriptors_are_those_in_the_model`, `Schema_lookups_return_exposed_descriptors_only`);
  - the `OpenApi` tests.
- [ ] **Step 5: Commit** `odata: the adapter reads through Core's entity sets` (Part of #35). In the body, name the obsolete test.

### Task 6: OData writes go through Core's entity sets; every key is packed in primary-key order

**Files:**
- Modify: `src/LittleMonkeyGene.OData/Edm/ODataSchema.cs`:
  - `KeyOf` is erased (`EntitySet`) and is `EntityKeys.Pack(KeyParts(set, key), set.Name)`;
  - add `KeyParts`;
  - add `UpdatableProperties(EntitySet set)` for `AddDefaults`.
- Modify: `src/LittleMonkeyGene.OData/Http/InsertHandler.cs`, `UpdateHandler.cs` and `DeleteHandler.cs`.
  - They are not generic. `Inserter`, `Updater` and `Deleter` are deleted.
  - Insert:
    1. checks `set.CanCreate` (else `ODataRequestException.CannotCreate(set)`) before the body is read;
    2. reads the values with `ResourceReader.ReadValuesAsync` (now erased);
    3. calls `set.CreateItem(values)`, then `set.InsertAsync`.
  - The location key is EDM key order through `set.Property(name)!.GetValue(item)` (EDM order equals EF order).
  - Update builds `PropertyChange([name], value)` and calls `set.UpdateAsync`.
  - Delete calls `set.DeleteAsync`.
- Modify: `Http/ResourceReader.cs`: `ReadAsync<T>` goes. `ReadValuesAsync` takes `EntitySet` and returns `IReadOnlyList<(EntityProperty Property, object? Value)>`.
- Modify: `Http/ReadBack.cs`: the erased `WriteAsync(ODataRequest, EntitySet, IEdmEntitySet, KeySegment, ODataUri, Answer)` closes `T` with one private `Reader : IEntitySetVisitor<Task>`. This is the only write-side visitor left.
- Modify: `Http/ReadHandler.cs`: `ByKey<T>` is `KeyPredicate.Of<T>(schema.KeyParts(set, key))`, which is accepted change 3.
- Modify: `Http/OperationHandler.cs` (delete `KeyReader`; `Bind` uses `request.Schema.KeyOf(set, key)`) and `Http/ExpandLinks.cs`.
  - In `ExpandLinks`, delete `KeyValue`.
  - `KeySegment` reads `set.Property(key.Name)?.GetValue(entity)`, with today's `InvalidOperationException` when the property is missing.
- Modify: `.github/workflows/ci.yml` (the minimum and its comment).
- Test: `tests/LittleMonkeyGene.OData.Tests/Http/PatchTests.cs` and `ReadTests.cs`. Use `LedgerHost` and its `LineItems(OrderNo, LineNo)`, as `DeleteTests.Composite_key_in_any_order_deletes_the_same_row` does. A bound operation shares `ODataSchema.KeyOf` with DELETE and PATCH, so no operation test is added.

**Interfaces:**
- Produces `internal IReadOnlyList<(EntityProperty Property, object? Value)> ODataSchema.KeyParts(EntitySet set, KeySegment key)`:
  - the parts are in `ExposedEntity.Keys` order, each matched by name in `key.Keys`;
  - the values are raw, for `KeyPredicate.Of` and `EntityKeys.Pack` to convert;
  - a set that is not in the schema, or a key property without a descriptor, is `InvalidOperationException` with today's texts.
- Produces `internal object ODataSchema.KeyOf(EntitySet set, KeySegment key)`.
- Produces `internal IReadOnlyList<EntityProperty> ODataSchema.UpdatableProperties(EntitySet set)`: the exposed properties with `CanUpdate`, in descriptor order (today's `ExposedProperties` order), so a `PUT` still names the same first property without a default.

- [ ] **Step 1: Write the tests.**
  - `PatchTests.Composite_key_in_any_order_patches_the_same_row`: PATCH `/odata/LineItems(LineNo=2,OrderNo=1)` with `{"Text":"changed"}` is `204`. In the database, the row `(1,2)` has `Text` "changed" and the other rows are unchanged.
  - `ReadTests.Composite_key_in_any_order_reads_the_same_row`: `LineItems(OrderNo=1,LineNo=2)` and `LineItems(LineNo=2,OrderNo=1)` give equal bodies.
  - These pin kept behaviour and pass before and after.
- [ ] **Step 2: Run** `dotnet test --project tests/LittleMonkeyGene.OData.Tests --filter-class "*PatchTests"`, then the same for `"*ReadTests"`. Expected: PASS (pins).
- [ ] **Step 3: Implement** as above. Build with zero warnings.
- [ ] **Step 4: Check** with grep:
  - `class Inserter`, `class Updater`, `class Deleter`, `class KeyReader` and `class KeyValue` have no match in `src/`;
  - `parts.Length == 1 ? parts[0] : parts` and `key.Count == 1 ?` match only `src/LittleMonkeyGene.Core/Sets/EntityKeys.cs`;
  - `IsIgnoredOnUpdate` has no match;
  - `docs/api` names none of the deleted types (no guide changes are expected).
- [ ] **Step 5: Run** the full `dotnet build` and `dotnet test`. Expected: 0 warnings and 0 failed. Pinned by:
  - `InsertTests` (`Composite_key_location`, `String_key_location_is_quoted_and_escaped`, `Failed_read_back_after_commit_is_201_without_body_and_logged`, `Bad_bodies_are_400_naming_the_property`);
  - all `PatchTests` and `PutTests` (`Put_sets_absent_nullable_and_value_properties_to_their_defaults`, `Put_without_a_required_string_is_400`);
  - all `DeleteTests` and `IdentityKeyTests`;
  - `ExpandTests` (next links with composite keys);
  - the GraphQL `Parity/WriteParityTests`.
  Set `--minimum-expected-tests` to the new total − 10, and update the total in the comment.
- [ ] **Step 6: Commit** `odata: writes go through Core's entity sets and every key is packed in primary-key order` (Fixes #35). In the body, name accepted change 3 and the new CI numbers.
