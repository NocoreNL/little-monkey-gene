# Generator Consolidation Implementation Plan (issue #42)

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** `LittleMonkeyGene.Generators` states each rule once: Core names, the file header, "a class generated code can wire", the entity hierarchy, the source-type walk and the referenced-hook diagnostics. The generated text and every diagnostic a user sees today stay the same, except for the deliberate changes this plan names.

**Architecture:**
- **Names and text.**
  - A name-based `CoreTypes` helper replaces the three `IsCore` copies, the six `ApiContextAttribute` string checks and the two styles of namespace check.
  - Every Core and framework name moves into `KnownNames`.
  - `SourceText` owns the file header, the generator name and the `GeneratedCode` attribute text.
- **One model of the compilation.**
  - `SourceTypes` walks the source types once.
  - `Wiring.Fault` is the single structural test for "generated code can wire this class". Each analyzer keeps its own wording.
  - `EntityHierarchy` replaces `EntityTypes`. It is built only from contexts that get generated code, and `HookClassAnalyzer` reads it too.
- **Referenced classes, read once.**
  - `ReferencedClasses` is cached per compilation, and `HookClassAnalyzer`, `CallerChainAnalyzer` and the generator share it.
  - LMG035, and the referenced variants of LMG009 and LMG036, move from three diagnostic-only generator outputs into `HookClassAnalyzer`.
- **A cheap operation type check.** `OperationTypeChecker.Passes` answers the bool the generator needs without building diagnostics.

**Tech Stack:** C# Roslyn incremental generator and analyzers (netstandard2.0), xUnit v3 on Microsoft.Testing.Platform, AwesomeAssertions.

**Spec:** GitHub issue #42 (`gh issue view 42 -R NocoreNL/little-monkey-gene`).
- Some of the issue's line numbers predate #36. `ApiGenerator.BaseTypes` is now `ContextReader.BaseTypes`.
- Line numbers below are approximate at main 174dc83. The code is the authority.
- Paths are relative to `src/LittleMonkeyGene.Generators/` unless stated. "TG" means `tests/LittleMonkeyGene.Generators.Tests/`.
- An independent review checked this plan against the code before execution. Its corrections are folded in.

## Global Constraints

- **Generated text stays byte-identical**, for every hint name and every file.
  - Keep the literal `"1.0"` in `GeneratedCode("LittleMonkeyGene.Generators", "1.0")`; do not switch to the assembly version.
  - Keep the hooks-attribute file's header without the `#nullable enable annotations` line.
  - `ContextReader`'s entity base types keep `object`. The entity-like test excludes it.
- **Diagnostics keep their IDs, categories, severities, messages and locations.** The exceptions are the deliberate changes named in Task 4 (filtered contexts) and Task 5 (moving rules to the analyzer). `AnalyzerReleases.Shipped.md` and `Unshipped.md` need no change.
- **The generator's operation predicate gains no sealed or public-constructor check.** Those stay as LMG026 policy in `OperationAnalyzer`.
- **Core types are recognised by name, not by `GetTypeByMetadataName`.** That call returns null when two assemblies define the name, and the checks would silently stop.
- **No symbol enters the generator pipeline.** Per-compilation caches may hold symbols. Whatever the generator takes from them is projected to the existing string models (`EquatableArray`) before it becomes a pipeline value.
- **Generator incrementality.** Every caching test keeps passing, `ReferencedHooksTests.Hook_body_edit_keeps_outputs_cached` included.
- **Build rules.**
  - The generator targets netstandard2.0, with warnings as errors, StyleCop and `EnforceExtendedAnalyzerRules`.
  - One type per file, named after the type.
  - XML docs on every new member, as the surrounding code has them.
- **Tests and commits.**
  - Tests use AwesomeAssertions.
  - Commits end with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
  - CI `--minimum-expected-tests` is the total minus 10, and the comment above it names the total. At plan time the total is 3249 and the floor 3239. The floor changes only in Task 5.

## Review Focus

1. **A project with one valid context and one private (LMG019) context.** A hook or query source for an entity that only the private context exposes gets no generated wiring. After Task 4 it gets LMG001 or LMG038. A project whose *only* context is generic or private stays silent, as the referenced diagnostics do today. Both cases are pinned in Task 4.
2. **One entity with two local sources and one referenced source.** Today the analyzer reports LMG036 at each local source, naming the locals. The generator reports it once at `Location.None`, naming all three. Task 1 pins this, and Task 5 keeps all three reports with the same texts. Merging them is a separate decision.
3. **A stale type listed by two referenced assemblies.** Today it gets one LMG035 per listing, while wiring counts it once, for the alphabetically first assembly. Task 5 keeps both behaviours, and a test pins each.
4. **An operation whose types fail only deep inside a nested record.** `Passes` must be false exactly when `Check` reports anything, because `TypesChecked` changes the generated text. A theory in Task 2 compares the two.
5. **A hook class that is both a struct and private.** Today it gets LMG005 ("a struct") plus LMG010. A caller context gets one LMG013, and an operation one LMG026 ("is a struct"). Task 3 pins the messages first and keeps each result.

---

### Task 1: Names, text and small duplicates (bullets 4 and 6)

Make two commits: the helpers and names first, then the `Emitter.Emit` split on its own.

**Files:**
- Create: `CoreTypes.cs`, `HookKinds.cs` and `Analyzers/OperationChain.cs`
- Modify:
  - Root: `KnownNames.cs`, `SourceText.cs`, `Emitter.cs`, `AdapterEmitter.cs`, `HooksAttributeEmitter.cs`, `OperationTypeChecker.cs`, `OperationReader.cs`, `ReferencedListings.cs`, `SymbolExtensions.cs`, `ApiGenerator.cs`, `EntityTypes.cs`
  - `Analyzers/`: `CallerChainAnalyzer.cs`, `OperationAnalyzer.cs`, `HookClassAnalyzer.cs`, `ConfigureApiAnalyzer.cs`, `ProjectWithoutContextAnalyzer.cs`, `RestierNameAnalyzer.cs`, `ScopeAnalyzer.cs`
- Test:
  - TG `EmitterSnapshotTests.cs` (new)
  - `ReferencedHooksTests.cs`: the LMG036 pin
  - `CoreTypesTests.cs` (new)
  - `GeneratorHarness.cs`: the new analyzer helper

**Interfaces:**
- Produces `internal static class CoreTypes`:
  - `IsCore(ITypeSymbol? type, string name)` matches by `OriginalDefinition.Name`, with the namespace `LittleMonkeyGene` directly under global, as today.
  - `IsCoreNamespace(INamespaceSymbol? ns)`
  - `HasCoreAttribute(ISymbol symbol, string metadataName)`
  - `IsApiContext(INamedTypeSymbol type)`
  - `IsDbSet(ITypeSymbol type)` is an **exact** match on `Microsoft.EntityFrameworkCore.DbSet<T>`, as `SymbolExtensions.EntitySets` does. `OperationAnalyzer.IsDbSet` keeps its own walk over base types, which calls `CoreTypes.IsDbSet` at each step.
- Produces in `KnownNames`: every inline name in the issue's bullet 4. That is `IApi`, `ApiQuery`, `VersionedQuery`, `ApiCaller`, `IApiCaller`, `ApiResult`, `IApiQuery`, the two adapter marker types, `Microsoft.EntityFrameworkCore`, `System.Threading.Tasks` and `System.FlagsAttribute`. Also `System.Linq.IQueryable<T>`, spelled exactly as `IsQueryable` compares it today.
- Produces in `SourceText`:
  - `GeneratorName = "LittleMonkeyGene.Generators"`. `CallerChainAnalyzer`'s check on the attribute's first constructor argument uses it.
  - `GeneratedCodeAttribute`: the bare attribute text without indentation, used by `Emitter` and `AdapterEmitter`.
  - `AppendHeader(StringBuilder, bool nullableAnnotations)`, used by all three emitters. `HooksAttributeEmitter` passes `false`.
- Produces `HookKinds.IsWrite(HookKind)`: an explicit list of the 13 write kinds, `BeforeInsert` through `AfterDeleteCommitted`, including `Validate`.
- Produces `OperationChain`:
  - `Receiver(IInvocationOperation)` returns the **unstripped** receiver.
  - `Strip(IOperation, bool throughAwait)`.
  - `OperationAnalyzer` calls `Strip(Receiver(x), throughAwait: true)` wherever it uses its current stripped `Receiver`. `CallerChainAnalyzer` passes `false`, and keeps the unstripped receiver for its conditional-access check.
- Produces `GeneratorHarness.AnalyzeWithGeneratorDiagnostics(IEnumerable<MetadataReference> references, params string[] sources) → Diagnostic[]`:
  - It runs the generator, then all analyzers on the output.
  - It does **not** assert that the generator reported no errors.
  - It returns the analyzer diagnostics ordered by ID, then message.
  - It never dereferences `Location.SourceTree` on a `Location.None` diagnostic.
- `ConfigureApiAnalyzer.ConfigureApiMethod` and `SymbolExtensions.ConfiguresApi` merge into **`ConfiguresApi`**. Keep its behaviour, including its handling when `FindImplementationForInterfaceMember` returns null, so the generated output cannot change.

- [ ] **Step 1: Pin today's output and today's LMG036 behaviour.**
  - Add `EmitterSnapshotTests.Snapshot_of_a_context_api`.
    - Use one context that exercises: a direct hook, a base-type hook, a hook on a derived type, a scoped hook, several write kinds with `[HookOrder]`, a caller context, an operation with `TypesChecked` and one without, an unused referenced hook (through `BuildLibrary`/`RunWithReferences`), and `ConfigureApi`.
    - Assert that the whole `{Ctx}Api.g.cs` text equals a verbatim literal, the way `GraphQLGeneratorTests.Snapshot_of_the_shop_context` does. Paste the text main generates.
  - Add `AnalyzeWithGeneratorDiagnostics` to the harness.
  - Add `ReferencedHooksTests.Two_local_and_one_referenced_source_report_LMG036_at_each_local_and_once_for_all`, with two local query sources and one referenced one for the same entity. Assert the exact messages:
    - Through the new helper, the analyzer reports LMG036 at each local source, naming the two locals.
    - Through `Diagnostics(run)`, the generator reports one LMG036 at `Location.None`, naming all three with assemblies.
- [ ] **Step 2: Run both; expect PASS.** They pin today's behaviour.

  Run: `dotnet test --project tests/LittleMonkeyGene.Generators.Tests --filter-class "*EmitterSnapshotTests"` and `--filter-class "*ReferencedHooksTests"`
- [ ] **Step 3: Write `CoreTypesTests`; expect FAIL**, because `CoreTypes` does not exist. Cover:
  - `IsCore` for a Core type and for a same-named type in another namespace.
  - `IsApiContext` for a marked class and an unmarked one.
  - `IsDbSet` for `DbSet<T>`, for a same-named type outside EF Core, and for a class *derived* from `DbSet<T>`, which is false.
- [ ] **Step 4: Implement the helpers and names.**
  - Replace every site the issue lists under bullet 4 with `CoreTypes` and the `KnownNames` constants.
  - Merge the two `ConfiguresApi` loops.
  - Use the `SourceText` constants and `AppendHeader`.
  - Use `HookKinds.IsWrite` in both lists in `Emitter.Registration`.
  - Move `Receiver` and `Strip` into `OperationChain`.
  - Replace the inline condition in `OperationAnalyzer.AnalyzeBinding` with `OperationEmitter.BelongsTo`.
- [ ] **Step 5: Run the generator test project; expect all to pass with the snapshots unchanged.** Then commit:

  Run: `dotnet test --project tests/LittleMonkeyGene.Generators.Tests`

  Commit message: `generators: Core names, the file header and small helpers are written once`
- [ ] **Step 6: Split `Emitter.Emit`.** Move each current section into its own private `Append…` method: entity hook calls, caller contexts, operations, unused referenced classes, header and shell, and the tail. Run the project again (snapshot unchanged), then commit:

  Commit message: `generators: the API emitter writes each section in its own method`

---

### Task 2: A cheap operation type check (bullet 2)

**Files:**
- Modify: `OperationTypeChecker.cs`, `OperationReader.cs`
- Test: TG `OperationTypeCheckerTests.cs` (new)

**Interfaces:**
- Produces `internal static bool OperationTypeChecker.Passes(...)`, with the same parameters as `Check`.
  - It runs the same walker in a first-failure mode. `Report` records that a failure happened instead of creating a `Diagnostic`.
  - `TypeArgumentLocation` is never called.
  - The record and entity recursions return once a failure is recorded.
  - Every failure already goes through `Report`, so `Passes == (Check(...).Count == 0)` holds by construction.
- `OperationReader.Read` uses `Passes`. `OperationAnalyzer.AnalyzeType` keeps `Check`.

- [ ] **Step 1: Write `Passes_agrees_with_Check`.** It is a theory over a curated `TheoryData` of about 12 snippets, written in the test file; do not move the existing analyzer theories.
  - Failing cases: deep inside a nested record, at a field, at a generic argument, at an entity in a record, at an unsupported scalar, at a `[Flags]` enum if it is refused, and at a queryable of a non-entity.
  - Passing cases: an entity result, a scalar result and a nested record.
  - For each, find the operation symbol and assert `Passes(...) == (Check(...).Count == 0)`, and assert the expected bool.
- [ ] **Step 2: Run it; expect FAIL**, because `Passes` does not exist.

  Run: `dotnet test --project tests/LittleMonkeyGene.Generators.Tests --filter-class "*OperationTypeCheckerTests"`
- [ ] **Step 3: Implement `Passes`, and switch `OperationReader.Read` to it.**
- [ ] **Step 4: Run the generator test project; expect all to pass**, including the `TypesChecked` emission tests and the Task 1 snapshot.
- [ ] **Step 5: Commit** `generators: the generator asks whether an operation's types pass without building diagnostics`.

---

### Task 3: One source walk and one wiring test (bullet 3; bullet 5's walk). A pure refactor.

**Files:**
- Create: `SourceTypes.cs`, `Wiring.cs`, `WiringFault.cs`
- Modify:
  - Root: `EntityTypes.cs`, `SymbolExtensions.cs`, `OperationReader.cs`, `ModelReader.cs`
  - `Analyzers/`: `HookClassAnalyzer.cs`, `CallerContextAnalyzer.cs`, `OperationAnalyzer.cs`, `OperationIndex.cs`, `CallerChainAnalyzer.cs`
- Test: TG `AnalyzerTests.cs` (message pins)

**Interfaces:**
- Produces `SourceTypes.All(Compilation)`: every named type declared in the compilation's assembly, nested types included. It replaces the walks in `CallerChainAnalyzer.FindRequired`, `EntityTypes` and `OperationIndex.Build`. The output is unchanged, because all three already walk `compilation.Assembly.GlobalNamespace`.
- Produces `enum WiringFault { NotAClass, Struct, Abstract, Static, Generic, NotNameable }`, tested in that order.
  - `NotAClass` covers interfaces, enums and delegates, explicitly; do not rely on interfaces happening to be abstract.
  - `Struct` comes before `NotAClass` for value types, as today.
- Produces `Wiring.Fault(INamedTypeSymbol type) → WiringFault?`, first failure only.
  - `IsRegistrableHook` and `IsRegistrableCallerContext` become `Fault(type) is null && <interface test>`.
  - `OperationReader.Read`'s guard uses the same test, still without sealed or constructor checks.
  - `IsRecordCandidate` uses `Fault` for the subset they share.
- The analyzers map `WiringFault` to their **current** wording:
  - `HookClassAnalyzer` keeps LMG005 from the fault. It keeps its own accessibility test for LMG010, so a struct that is also private still gets both.
  - `CallerContextAnalyzer` reports one LMG013 with the first reason.
  - `OperationAnalyzer.CannotBeRegistered` keeps LMG026's "is …" wording plus its own sealed, constructor and interface-count checks.

- [ ] **Step 1: Pin the reason texts; expect PASS.** Add `AnalyzerTests` cases asserting the exact LMG005, LMG013 and LMG026 messages:
  - For a struct, an abstract class, a generic class and a private nested class.
  - For a struct that is also private: LMG005 plus LMG010, a single LMG013, and a single LMG026.
- [ ] **Step 2: Implement `SourceTypes` and `Wiring`, and switch the sites to them.**
- [ ] **Step 3: Run the generator test project; expect all to pass**, with the pins and the snapshot unchanged.
- [ ] **Step 4: Commit** `generators: one walk of the source types and one test for what generated code can wire`.

---

### Task 4: One entity hierarchy from the contexts that get code (bullet 5)

**Files:**
- Create: `EntityHierarchy.cs`
- Delete: `EntityTypes.cs` (replaced)
- Modify:
  - Root: `ContextReader.cs`, `OperationTypeChecker.cs`, `OperationReader.cs`
  - `Analyzers/`: `OperationIndex.cs`, `OperationAnalyzer.cs`, `HookClassAnalyzer.cs`, and every other `EntityTypes` user
- Test: TG `EntityHierarchyTests.cs` (new), `AnalyzerTests.cs`

**Interfaces:**
- Produces `EntityHierarchy.For(Compilation)`, which **replaces** `EntityTypes`.
  - It is cached per compilation with a `ConditionalWeakTable`.
  - It is built only from contexts that pass `ModelReader.GetsGeneratedCode`, found through `SourceTypes`.
  - It exposes `Contexts`, `Entities` (symbols), `EntityNames` and `IsEntityLike(ITypeSymbol)`. `IsEntityLike` excludes `object`, as today.
  - Contexts declared in generated-code files now count for `HookClassAnalyzer`, as they already do for the generator. Name this in the report.
- Produces `EntityHierarchy.BaseTypesIncludingObject(INamedTypeSymbol entity)`: **static**, a pure function of the entity.
  - It returns `object`, every base class and every interface.
  - `ContextReader` calls it per entity, never `For(compilation)`, so a context edit does not walk the source types.
- `HookClassAnalyzer.AnalyzeEntities` gates on `EntityHierarchy.For(c).Contexts`, so a project whose only context is generic or private stays silent. It takes its entities and base types from the hierarchy.

- [ ] **Step 1: Write the tests; expect FAIL.**
  - `EntityHierarchyTests`:
    - `BaseTypesIncludingObject` lists `object`, the base classes and the interfaces.
    - `IsEntityLike(object)` is false.
    - A private context's entities are absent.
    - A generic context's entities are absent.
  - `AnalyzerTests.LMG001_for_a_hook_on_an_entity_only_a_private_context_exposes`: one valid context plus one private, nested (LMG019) context exposing another entity. A hook for that entity gets LMG001. Today it gets none.
  - `AnalyzerTests.LMG038_for_a_query_source_on_an_entity_only_a_private_context_exposes`: the same setup with a local `IQuerySource`.
  - `AnalyzerTests.A_project_whose_only_context_is_generic_gets_no_hook_diagnostics`: this one passes before and after the change. It pins the gate.
- [ ] **Step 2: Implement `EntityHierarchy`, delete `EntityTypes`, and switch its users and `HookClassAnalyzer`.**
- [ ] **Step 3: Run the generator test project; expect all to pass**, with the snapshot unchanged.
- [ ] **Step 4: Commit** `generators: the analyzers see the same entities the generator wires`.

---

### Task 5: Referenced-hook diagnostics move into `HookClassAnalyzer` (bullet 1); finish

**Files:**
- Create: `ReferencedClasses.cs`
- Modify:
  - `ApiGenerator.cs`: delete the three diagnostic-only `RegisterSourceOutput` blocks (~92-162), and move `ReadReferenced`, `Merge` and `ReadHook` out.
  - `ModelReader.cs`: the home for `ReadHook`.
  - `DerivedTypeRule.cs`
  - `Analyzers/`: `HookClassAnalyzer.cs`, `CallerChainAnalyzer.cs`, `DiagnosticDescriptors.cs`
  - TG: `ReferencedHooksTests.cs`
  - `CHANGELOG.md`: Unreleased, plus the lines near 53 and 59 that say the generator reports LMG009 and LMG036 for referenced hooks.
  - `.github/workflows/ci.yml`

**Interfaces:**
- Produces `ReferencedClasses.For(Compilation, CancellationToken)`, cached per compilation. Its entries hold the resolved `INamedTypeSymbol`, the assembly name, and the registrability from `ReferencedListings.IsRegistrable`. It exposes:
  - `Listed`: every listed type, **unmerged**, ordered by type and then assembly. LMG035 iterates this list, so a stale type listed twice keeps its two reports.
  - `Merged`: one entry per type, for the alphabetically first assembly. This is today's `Merge`.
  - `NotDeclaredLocally(IEnumerable<string> localFullNames)`: drops types by `FullName()`, which carries `global::`, as `ApiGenerator.cs:75-77` does today.
  - The cache is shared only between analyzers. The generator's compilation differs from the analyzer driver's, so caching in the generator buys nothing; do not rely on it.
- The generator calls `ReferencedClasses`, then projects to `ReferencedClass` string models (`ReadHook` and `ReadCallerContext`) in an `EquatableArray` before the result becomes a pipeline value.
- `CallerChainAnalyzer.FindRequired` uses `ReferencedClasses.For(...).Merged` symbols in place of its own `ReferencedListings.Read` loop. LMG017 keeps comparing symbols.
- `HookClassAnalyzer`'s compilation-end action, gated on `EntityHierarchy.For(c).Contexts` being non-empty, reports these at `Location.None` with today's exact messages:
  - **LMG035** for each `Listed` entry that is not available, with today's arguments. The descriptor gains `WellKnownDiagnosticTags.CompilationEnd` (RS1037) and joins `SupportedDiagnostics`.
  - **LMG009 for referenced hooks**, with namespace-qualified names and the assembly.
  - **LMG036 when at least one source is referenced.** Locals come first, ordered ordinally by full name, with the assembly `compilation.AssemblyName ?? ""`. Referenced sources follow, by type and then assembly. This matches `ApiGenerator.cs:138-159`.
  - The local LMG009 and LMG036 reports are unchanged, so the Task 1 pin keeps its three reports. That pin moves to asserting all three through `AnalyzeWithGeneratorDiagnostics`.
- `DerivedTypeRule` stays. Its only callers are now in `HookClassAnalyzer`.
- Reword the comments that say the generator reports these: `DiagnosticDescriptors` ~291, ~300 and ~320, the remarks in `DerivedTypeRule`, and the LMG035 comment that claims only the context's project reads listings.

- [ ] **Step 1: Move the tests to the analyzer harness.**
  - These are expected to **FAIL** before implementation, because the analyzer does not report the rules yet:
    - `Stale_listing_reports_LMG035`
    - `Referenced_authorizer_on_a_type_between_two_entities_reports_LMG009`
    - `Referenced_validator_on_a_derived_type_without_a_set_reports_LMG009`
    - `Local_and_referenced_sources_for_one_entity_report_LMG036`
    - `Sources_for_one_entity_from_two_referenced_assemblies_report_LMG036`
    - the updated Task 1 pin
    - `The_generator_reports_no_referenced_hook_diagnostics`: generator diagnostics are empty in the LMG035, LMG009 and LMG036 scenarios.
    - `A_stale_type_listed_by_two_assemblies_reports_LMG035_twice`

    Each asserts the ID, severity, `Location.None` and the exact message, through `AnalyzeWithGeneratorDiagnostics`, sorted by message.
  - These **PASS** before and after the change. They are pins:
    - `Referenced_filter_on_a_derived_type_reports_nothing`
    - `Referenced_source_not_on_an_exposed_entity_is_only_logged`
    - `Referenced_source_on_a_derived_or_base_type_reports_nothing_and_is_only_logged`
    - `Referenced_diagnostics_are_silent_when_the_only_context_is_generic`

    These now assert both harnesses. The existing `Class_listed_by_two_assemblies_registers_once` already covers merged wiring.
- [ ] **Step 2: Run them; expect exactly the first group to fail.**

  Run: `dotnet test --project tests/LittleMonkeyGene.Generators.Tests --filter-class "*ReferencedHooksTests"`
- [ ] **Step 3: Implement.** Add `ReferencedClasses`. Switch the generator and `CallerChainAnalyzer` to it. Delete the three generator outputs. Report the rules from `HookClassAnalyzer`. Fix the comments.
- [ ] **Step 4: Run the whole solution with coverage, as CI does.** Expect everything to pass, including the caching tests and the snapshot.

  Run: `dotnet test -c Release --coverage --coverage-output-format cobertura --results-directory /private/tmp/lmg-cov`

  Then build `samples/LittleMonkeyGene.Samples.Shop -c Release -p:EmitCompilerGeneratedFiles=true --no-incremental` and confirm its generated files are byte-identical to main's.
- [ ] **Step 5: Update the CI floor and the CHANGELOG.**
  - Set the floor to the total minus 10, and the comment's total to the total.
  - Fix the CHANGELOG lines near 53 and 59.
  - Add under Unreleased:

    "Generators: LMG035, and LMG009 and LMG036 for hooks from referenced projects, are reported by the analyzers instead of the generator. They are compilation-end diagnostics, so in the IDE they appear with full-solution analysis, as the other cross-type rules do. A build that turns analyzers off (`RunAnalyzers=false`) no longer reports them. The messages are unchanged. A hook or query source for an entity that only a context without generated code exposes (LMG011, LMG019) now gets LMG001 or LMG038, in a project that also has a context that does get code. Core names, the wiring rules and the entity hierarchy are each written once ([issue 42](https://github.com/NocoreNL/little-monkey-gene/issues/42))."
- [ ] **Step 6: Commit** `generators: the analyzer reports referenced-hook rules from the same referenced classes the generator wires`.
