# Generator Consolidation Implementation Plan (issue #42)

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** `LittleMonkeyGene.Generators` states each rule once. That covers Core names, the file header, "a class generated code can wire", the entity hierarchy, the source-type walk and the referenced-hook diagnostics. The generated text and every diagnostic a user sees today stay the same, except where this plan names a deliberate change.

**Architecture:**
- **Names and text.**
  - A name-based `CoreTypes` helper replaces the three `IsCore` copies, the six `ApiContextAttribute` string checks and the two namespace-check styles.
  - Every Core and framework name moves into `KnownNames`.
  - `SourceText` owns the file header and the `GeneratedCode` attribute text.
- **One model of the compilation.**
  - `SourceTypes` walks the source types once.
  - `EntityHierarchy` is built only from contexts that get generated code. The generator, `EntityTypes` and `HookClassAnalyzer` all read it.
  - `Wiring.Fault` is the single structural test for "generated code can wire this class". Each analyzer keeps its own wording for the fault.
- **Referenced classes once.**
  - `ReferencedClasses.Read` is cached per compilation. The generator, `CallerChainAnalyzer` and `HookClassAnalyzer` share it.
  - LMG035, and the referenced variants of LMG009 and LMG036, move from three diagnostic-only generator outputs into `HookClassAnalyzer`.
- **A cheap operation type check.** `OperationTypeChecker.Passes` answers the bool the generator needs without building diagnostics.

**Tech Stack:** C# Roslyn incremental generator and analyzers (netstandard2.0), xUnit v3 on Microsoft.Testing.Platform, AwesomeAssertions.

**Spec:** GitHub issue #42 (`gh issue view 42 -R NocoreNL/little-monkey-gene`). Some of its line numbers predate #36: `ApiGenerator.BaseTypes` is now `ContextReader.BaseTypes`. Line numbers below are approximate at main 174dc83; the code is the authority. All paths are relative to `src/LittleMonkeyGene.Generators/` unless they say otherwise. "TG" means `tests/LittleMonkeyGene.Generators.Tests/`.

## Global Constraints

- **Generated text is byte-identical.** This covers every hint name and every file. Keep the literal `"1.0"` version in `GeneratedCode("LittleMonkeyGene.Generators", "1.0")`; do not switch to the assembly version. Keep the hooks-attribute file's header without the `#nullable enable annotations` line. `ContextReader`'s entity base types keep `object`; `EntityTypes`' entity-like test does not.
- **Diagnostics keep their IDs, categories, severities, messages and locations.** The two exceptions are named in Task 3 (filtered contexts) and Task 4 (LMG035 becomes compilation-end). `AnalyzerReleases.Shipped.md` and `Unshipped.md` need no change.
- **The generator's operation predicate does not gain a sealed or public-constructor check.** Those stay LMG026 policy in `OperationAnalyzer`. Adding them would change generated output for code that has a suppressed LMG026.
- **Core types are recognised by name, not by `GetTypeByMetadataName`.** That lookup returns null when two assemblies define the name, which would silently turn checks off.
- **Generator incrementality.** Every caching test keeps passing, `ReferencedHooksTests.Hook_body_edit_keeps_outputs_cached` included. Model records keep value equality.
- **Build rules.** netstandard2.0 for the generator. Warnings are errors, StyleCop applies, and `EnforceExtendedAnalyzerRules` is on. Use one type per file, named after the type. Give XML docs to every new member, as the surrounding code does.
- **Tests and commits.** Tests use AwesomeAssertions. Commits end with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. CI `--minimum-expected-tests` is the total minus 10, and the comment above it names the total (3249 at plan time, floor 3239).

## Review Focus

1. **A project whose only `[ApiContext]` is generic or private (LMG011/LMG019).** Today the generator reports no referenced diagnostics for it, and `HookClassAnalyzer` counts its entities. After Task 3 the analyzer uses the filtered contexts. After Task 4 the referenced diagnostics stay silent for this project. Tests in Task 3 and Task 4 pin both.
2. **One entity with two local sources and one referenced source.** Today the analyzer reports LMG036 at each local source, naming the locals, and the generator reports it once at `Location.None`, naming all three. Task 1 pins today's behaviour, and Task 4 keeps it: two reports from the analyzer path, same texts. Merging them into one report is a separate decision.
3. **A type listed by two referenced assemblies.** It counts once, for the alphabetically first assembly (`Merge`). `ReferencedClasses` must keep that. A test in Task 4 covers it.
4. **An operation whose types fail only deep in a nested record.** `Passes` must return false exactly when `Check` reports anything, because `TypesChecked` changes the generated text. A theory in Task 2 compares the two over every LMG023 and LMG024 case.
5. **A hook class that is a struct and also private.** Today it gets LMG005 ("a struct") and LMG010. A caller context like that gets one LMG013 ("a struct"), and an operation one LMG026 ("is a struct"). Task 3 keeps each analyzer's result. Message pins land first.

---

### Task 1: Names, text and small duplicates (bullets 4 and 6)

**Files:**
- Create: `CoreTypes.cs`, `Models/HookKinds.cs` (static, next to `HookKind`) and `Analyzers/OperationChain.cs`
- Modify: `KnownNames.cs`, `SourceText.cs`, `Emitter.cs`, `AdapterEmitter.cs`, `HooksAttributeEmitter.cs`, `OperationTypeChecker.cs`, `OperationReader.cs`, `ReferencedListings.cs`, `SymbolExtensions.cs`, `ApiGenerator.cs`, `EntityTypes.cs`, and in `Analyzers/`: `CallerChainAnalyzer.cs`, `OperationAnalyzer.cs`, `HookClassAnalyzer.cs`, `ConfigureApiAnalyzer.cs`, `ProjectWithoutContextAnalyzer.cs`, `RestierNameAnalyzer.cs`, `ScopeAnalyzer.cs`
- Test: TG `EmitterSnapshotTests.cs` (new), `ReferencedHooksTests.cs` (LMG036 case), `CoreTypesTests.cs` (new)

**Interfaces:**
- Produces:
  - `internal static class CoreTypes`:
    - `bool IsCore(ITypeSymbol? type, string name)` matches by `OriginalDefinition.Name` plus namespace `LittleMonkeyGene` directly under global, as today.
    - `bool IsCoreNamespace(INamespaceSymbol? ns)`
    - `bool HasCoreAttribute(ISymbol symbol, string metadataName)`
    - `bool IsApiContext(INamedTypeSymbol type)` means the type carries `[ApiContext]`.
    - `bool IsDbSet(ITypeSymbol type)`
  - `KnownNames` gains every inline name listed under bullet 4 of the issue: `IApi`, `ApiQuery`, `VersionedQuery`, `ApiCaller`, `IApiCaller`, `ApiResult`, `IApiQuery`, the two adapter marker types, `Microsoft.EntityFrameworkCore`, `System.Threading.Tasks`, `System.FlagsAttribute` and `System.Linq.IQueryable<T>`.
  - `SourceText.GeneratorName` is `"LittleMonkeyGene.Generators"`. `SourceText.GeneratedCodeAttribute` is the exact attribute line text, used by the three emitters and matched by `CallerChainAnalyzer`. `SourceText.AppendHeader(StringBuilder, bool nullableAnnotations)`.
  - `HookKinds.IsWrite(HookKind)` is an explicit list of the 13 write kinds, BeforeInsert..AfterDeleteCommitted with Validate.
  - `OperationChain.Receiver(IInvocationOperation)` and `OperationChain.Strip(IOperation, bool throughAwait)`. `OperationAnalyzer` passes `true` and `CallerChainAnalyzer` passes `false`; `CallerChainAnalyzer` keeps its unstripped receiver for the conditional-access check.

- [ ] **Step 1: Pin today's output and today's LMG036 behaviour.**
  - `EmitterSnapshotTests.Snapshot_of_a_context_api`: one context that exercises a direct hook, a base-type hook, a hook on a derived type, a scoped hook, several write kinds with `[HookOrder]`, a caller context, an operation with and without `TypesChecked`, an unused referenced hook (through `BuildLibrary`/`RunWithReferences`) and `ConfigureApi`. Assert the whole `{Ctx}Api.g.cs` text equals a verbatim string literal in the test, the way `GraphQLGeneratorTests.Snapshot_of_the_shop_context` does. Generate the expected text from main and paste it.
  - `ReferencedHooksTests.Two_local_and_one_referenced_source_report_LMG036_at_each_local_and_once_for_all`: two local query sources and one referenced one for the same entity.
    - The analyzer reports LMG036 at each local source, naming the two locals. Use the existing `AnalyzeWithReferences`; these reports have locations.
    - The generator reports one LMG036 at `Location.None`, naming all three with assemblies. Use `Diagnostics(run)`.
    - Assert the exact messages. `AnalyzeDiagnostics` cannot be used here: it asserts the generator reported no errors, and this LMG036 is one.
- [ ] **Step 2: Run both; expect PASS.** They pin today's behaviour.

  Run: `dotnet test --project tests/LittleMonkeyGene.Generators.Tests --filter-class "*EmitterSnapshotTests"` and `--filter-class "*ReferencedHooksTests"`
- [ ] **Step 3: Write `CoreTypesTests`.** Cover `IsCore` for a Core type and for a same-named type in another namespace, `IsApiContext` for a marked and an unmarked class, and `IsDbSet` for `DbSet<T>` and for a same-named type outside EF Core. Run them and expect FAIL: the type does not exist.
- [ ] **Step 4: Implement.**
  - Add `CoreTypes` and the `KnownNames` constants, then replace every site listed in the issue's bullet 4: the three `IsCore` copies, the six attribute checks, the structural and string namespace checks, and the inline names.
  - Fold `ConfigureApiAnalyzer.ConfigureApiMethod`'s loop into `SymbolExtensions.ConfiguresApi`, or the other way round, keeping one.
  - Add the `SourceText` constants and `AppendHeader`, used by `Emitter`, `AdapterEmitter` and `HooksAttributeEmitter` (the last with `nullableAnnotations: false`).
  - Add `HookKinds.IsWrite` and use it for both lists in `Emitter.Registration`.
  - Split `Emitter.Emit` into private `Append…` methods along its current sections: entity hook calls, caller contexts, operations, unused referenced classes, header and shell, tail.
  - Move `Receiver`/`Strip` into `OperationChain`.
  - Replace the inline condition in `OperationAnalyzer.AnalyzeBinding` with `OperationEmitter.BelongsTo`.
- [ ] **Step 5: Run the generator test project.** Expected: all pass, the snapshots unchanged.

  Run: `dotnet test --project tests/LittleMonkeyGene.Generators.Tests`
- [ ] **Step 6: Commit.** Use `generators: Core names, the file header and small helpers are written once`.

---

### Task 2: A cheap operation type check (bullet 2)

**Files:**
- Modify: `OperationTypeChecker.cs`, `OperationReader.cs`
- Test: TG `OperationTypeCheckerTests.cs` (new)

**Interfaces:**
- Produces: `internal static bool OperationTypeChecker.Passes(INamedTypeSymbol operation, INamedTypeSymbol implemented, bool isFunction, EntityTypes entities)`. It takes the same parameters as `Check`.
  - It runs the same walker in a first-failure mode. `Report` records the failure instead of creating a `Diagnostic`, `TypeArgumentLocation` is never called, and the record and entity recursions stop once a failure is recorded.
  - Every failure path already goes through `Report`, so `Passes == (Check(...).Count == 0)` by construction.
- `OperationReader.Read` uses `Passes`. `OperationAnalyzer.AnalyzeType` keeps calling `Check` for its diagnostics.

- [ ] **Step 1: Write `Passes_agrees_with_Check`.** Make it a theory over the source snippets of every LMG023 and LMG024 case in `AnalyzerTests`, moved into shared data rather than copied, plus three passing operations: entity result, scalar result, nested record. For each one, find the operation symbol in a compilation and assert `Passes(...) == (Check(...).Count == 0)`.
- [ ] **Step 2: Run it; expect FAIL** (`Passes` does not exist).

  Run: `dotnet test --project tests/LittleMonkeyGene.Generators.Tests --filter-class "*OperationTypeCheckerTests"`
- [ ] **Step 3: Implement `Passes`, and switch `OperationReader.Read` to it.**
- [ ] **Step 4: Run the generator test project.** Expected: all pass, including the `TypesChecked` emission tests in `OperationGeneratorTests` and the Task 1 snapshot.
- [ ] **Step 5: Commit.** Use `generators: the generator asks whether an operation's types pass without building diagnostics`.

---

### Task 3: One source walk, one entity hierarchy, one wiring test (bullets 3 and 5)

**Files:**
- Create: `SourceTypes.cs`, `EntityHierarchy.cs`, `Wiring.cs` and `WiringFault.cs`
- Modify: `EntityTypes.cs`, `ContextReader.cs`, `SymbolExtensions.cs`, `OperationReader.cs`, `ModelReader.cs`, and in `Analyzers/`: `HookClassAnalyzer.cs`, `CallerContextAnalyzer.cs`, `OperationAnalyzer.cs`, `OperationIndex.cs`, `CallerChainAnalyzer.cs`
- Test: TG `AnalyzerTests.cs` (message pins and the filtered-context case), `EntityHierarchyTests.cs` (new)

**Interfaces:**
- Consumes: `CoreTypes` (Task 1).
- Produces:
  - `SourceTypes.All(Compilation)`: every named type declared in the compilation's assembly, nested types included. It replaces the walks in `CallerChainAnalyzer.FindRequired`, `EntityTypes` and `OperationIndex.Build`.
  - `EntityHierarchy.For(Compilation)`: cached per compilation with a `ConditionalWeakTable`, as `EntityTypes` is today. It is built only from contexts that pass `ModelReader.GetsGeneratedCode`. It exposes:
    - `Contexts`
    - `Entities` (symbols)
    - `EntityNames`
    - `BaseTypesIncludingObject(INamedTypeSymbol entity)`, for the generator's per-entity list and for LMG001
    - `IsEntityLike(ITypeSymbol)`, excluding `object`

    `EntityTypes` either becomes a view over it or is replaced by it; either way, keep one source of truth.
  - `enum WiringFault { Struct, Abstract, Static, Generic, NotNameable }`, checked in that order.
  - `Wiring.Fault(INamedTypeSymbol type) → WiringFault?`.
    - `IsRegistrableHook` and `IsRegistrableCallerContext` become `Fault(type) is null && <interface test>`.
    - The guard in `OperationReader.Read` becomes the same test, still without a sealed or constructor check.
    - `IsRecordCandidate` uses `Fault` for its shared subset.
    - `ModelReader.GetsGeneratedCode` stays a context-specific test, generic or not nameable, and may use `Fault`.
  - `HookClassAnalyzer`, `CallerContextAnalyzer` and `OperationAnalyzer.CannotBeRegistered` each map a `WiringFault` to their **current** wording. LMG005 with a separate LMG010 for hooks. A single LMG013 for caller contexts. LMG026 with its "is …" phrasing, plus its own sealed, constructor and interface-count checks for operations.

- [ ] **Step 1: Pin the reason texts.** Today no test checks them.
  - Add `AnalyzerTests` cases asserting the exact LMG005, LMG013 and LMG026 messages for a struct, an abstract class, a generic class and a private nested class.
  - Add one case each for a struct that is also private: LMG005 + LMG010, a single LMG013, and a single LMG026.
  - Run them; expect PASS.
- [ ] **Step 2: Pin the deliberate change.** Write `LMG001_for_a_hook_on_an_entity_of_a_generic_context_only`: a project whose only `[ApiContext]` is generic, so it already has LMG011, with a hook class for one of its entities. After the change the hook gets LMG001, because the generator wires nothing for it. Today it gets none.
- [ ] **Step 3: Write `EntityHierarchyTests`.**
  - `BaseTypesIncludingObject` lists `object`, every base class and every interface.
  - `IsEntityLike(object)` is false.
  - A private context's entities are absent.
- [ ] **Step 4: Run Steps 2 and 3; expect FAIL.**
- [ ] **Step 5: Implement.** Add `SourceTypes`, `EntityHierarchy` and `Wiring`. Switch the generator, `HookClassAnalyzer.AnalyzeEntities` and the other analyzers to them.
- [ ] **Step 6: Run the generator test project.** Expected: all pass, the Task 1 snapshot and the Step 1 pins unchanged.
- [ ] **Step 7: Commit.** Use `generators: one walk of the source types, one entity hierarchy from the contexts that get code, and one test for what generated code can wire`.

---

### Task 4: Referenced-hook diagnostics move into `HookClassAnalyzer` (bullet 1); finish

**Files:**
- Create: `ReferencedClasses.cs`
- Modify:
  - `ApiGenerator.cs`: delete the three diagnostic-only `RegisterSourceOutput` blocks (~92-162) and move `ReadReferenced`, `Merge` and `ReadHook` out.
  - `ModelReader.cs` (receives `ReadHook` if that is the natural home), `DerivedTypeRule.cs`, `Analyzers/HookClassAnalyzer.cs`, `Analyzers/CallerChainAnalyzer.cs` and `Analyzers/DiagnosticDescriptors.cs`.
  - TG `GeneratorHarness.cs`, `ReferencedHooksTests.cs` and `AnalyzerTests.cs`.
  - `CHANGELOG.md` (Unreleased; the referenced-hook lines near :54 and :59 that say "the generator reports") and `.github/workflows/ci.yml` (floor and comment).

**Interfaces:**
- Consumes: `EntityHierarchy` (Task 3) and `ReferencedListings.Read`.
- Produces:
  - `ReferencedClasses.Read(Compilation, CancellationToken) → ImmutableArray<ReferencedClass>`, cached per compilation. It contains what `ApiGenerator.ReadReferenced` and `Merge` do today: a type counts once, for the alphabetically first assembly, ordered by type and then assembly. It also offers a helper that drops the types declared locally (by full name).
  - The generator uses it for wiring and emitted text only. `CallerChainAnalyzer.FindRequired` uses it in place of its own `ReferencedListings.Read` loop.
  - `HookClassAnalyzer` reports these in its compilation-end action, gated on `EntityHierarchy.Contexts` being non-empty:
    - **LMG035** at `Location.None` with today's arguments. Add `WellKnownDiagnosticTags.CompilationEnd` to the descriptor and add it to `SupportedDiagnostics`.
    - **LMG009 for referenced hooks** at `Location.None` with namespace-qualified names and the assembly.
    - **LMG036 when at least one source is referenced**, at `Location.None`, naming local sources first and then referenced ones with assemblies.

    The messages are exactly today's. The local LMG009 and LMG036 reports are unchanged, so the case pinned in Task 1 still yields its two local reports plus the one at `Location.None`.
  - `GeneratorHarness.AnalyzeDiagnosticsWithReferences(IEnumerable<MetadataReference> references, params string[] sources) → Diagnostic[]` runs the generator and then all analyzers. It must not dereference `Location.SourceTree` for `Location.None` diagnostics.

- [ ] **Step 1: Move the tests to the analyzer harness.**
  - Add `AnalyzeDiagnosticsWithReferences`.
  - Rewrite these `ReferencedHooksTests` to assert the same IDs, severities, `Location.None` and exact messages through it:
    - `Stale_listing_reports_LMG035`
    - `Referenced_authorizer_on_a_type_between_two_entities_reports_LMG009`
    - `Referenced_validator_on_a_derived_type_without_a_set_reports_LMG009`
    - `Referenced_filter_on_a_derived_type_reports_nothing`
    - `Local_and_referenced_sources_for_one_entity_report_LMG036`
    - `Sources_for_one_entity_from_two_referenced_assemblies_report_LMG036`
    - `Referenced_source_not_on_an_exposed_entity_is_only_logged`
    - `Referenced_source_on_a_derived_or_base_type_reports_nothing_and_is_only_logged`
  - Add `The_generator_reports_no_referenced_hook_diagnostics`: the generator's own diagnostics are empty for the LMG035, LMG009 and LMG036 scenarios.
  - Add `A_type_listed_by_two_assemblies_counts_once_for_the_first`.
  - Add `Referenced_diagnostics_are_silent_when_the_only_context_is_generic`.
- [ ] **Step 2: Run them; expect FAIL.** The analyzer does not report these yet, and the generator still does.

  Run: `dotnet test --project tests/LittleMonkeyGene.Generators.Tests --filter-class "*ReferencedHooksTests"`
- [ ] **Step 3: Implement.**
  - Add `ReferencedClasses`.
  - Switch the generator and `CallerChainAnalyzer` to it, delete the three generator outputs, and report the three rules from `HookClassAnalyzer`.
  - `DerivedTypeRule` stays, or folds into `EntityHierarchy`; its only caller is now `HookClassAnalyzer`.
  - Update the comments that say the generator reports these: `DiagnosticDescriptors` ~291, ~300 and ~320, and `DerivedTypeRule`'s remarks.
- [ ] **Step 4: Run the whole solution with coverage, as CI does.** Expected: all pass. That includes the caching tests, `Hook_body_edit_keeps_outputs_cached` and the Task 1 snapshot.

  Run: `dotnet test -c Release --coverage --coverage-output-format cobertura --results-directory /private/tmp/lmg-cov`

  Then build `samples/LittleMonkeyGene.Samples.Shop -c Release` with `-p:EmitCompilerGeneratedFiles=true --no-incremental`. Its generated files must be byte-identical to main's.
- [ ] **Step 5: Update the CI floor and the CHANGELOG.**
  - Set the floor to the total minus 10, and set the comment's total.
  - Fix the CHANGELOG lines that say the generator reports a referenced hook diagnostic.
  - Add under Unreleased: "Generators: the analyzers report LMG035, and LMG009 and LMG036 for hooks from referenced projects, as compilation-end diagnostics, so in the IDE they appear with full-solution analysis, as the other cross-type rules do; the messages are unchanged. A hook for an entity of a context that gets no generated code (LMG011, LMG019) now gets LMG001. Core names, the wiring rules and the entity hierarchy are each written once ([issue 42](https://github.com/NocoreNL/little-monkey-gene/issues/42))."
- [ ] **Step 6: Commit.** Use `generators: the analyzer reports referenced-hook rules from the same referenced classes the generator wires`.
