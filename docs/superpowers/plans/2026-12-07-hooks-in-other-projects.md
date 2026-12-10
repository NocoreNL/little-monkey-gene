# Hooks in Other Projects Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Hook classes and caller context classes may live in projects other than the one with the `[ApiContext]` context. The context's project wires them all into its single generated `Add{Ctx}Api()`, so a host can't forget a registration and silently lose a security filter.

**Architecture:** Per the design, aggregation happens through an assembly-level attribute.
- **Projects without a marked context.** The generator emits `[assembly: LittleMonkeyGeneHooks(typeof(A), typeof(B), …)]`, listing the project's public hook classes and caller context classes.
- **The context's project.** Its generator reads that attribute from every referenced assembly (metadata references), reads the listed types' symbols, and emits their registrations exactly as for local classes. It is the same `HookModel` and `CallerContextModel` reading, just from metadata symbols.
- **Startup.** It checks that every listed hook's entity type belongs to the model, as the design requires.

**Tech Stack:** .NET 11, Roslyn incremental generators (netstandard2.0).

**Spec:** the vault note *Hook Pipeline Design*, section "Hooks in other projects (decided)":
- each project with hooks gets generated wiring plus an assembly-level attribute that points at it;
- the context's project reads that attribute from every referenced assembly and emits one registration method;
- whether a hook's entity type belongs to the model is checked at startup for hooks from other projects.

## Global Constraints

- Branch `feature/hooks-in-other-projects` from `main` after the base-type hooks plan, because cross-project hooks are often on interfaces.
- **Scope:** hooks (every `HookKind`) and caller context classes. Operations stay in the context's project, and LMG030 stays as is.
- **Visibility:**
  - A hook or caller context in another project must be `public`, and its constructor must be accessible from the context's project.
  - **LMG034**, Warning, `HookNotVisibleToContext`: `"'{0}' is in a project without a marked context but is not public; the context's project cannot register it"`.
  - LMG018 changes meaning. A caller context class in a project without a marked context is now listed in the attribute and no longer warned about, unless it is not public; then LMG034 applies.
- **Incremental caching:** reading referenced assemblies must not make every keystroke rerun the emitter. Use `MetadataReferencesProvider`, project the referenced assemblies' attribute contents into equatable models, and combine those with the existing pipeline. An edit to a hook body in the context's project keeps the outputs cached, as today. A `Rerun` test pins this.
- **Order:** referenced hooks are registered after local ones, ordered by `[HookOrder]` then full name within their list, exactly like local hooks. One ordering for all.
- 0 warnings, StyleCop, XML docs, a clean trimmed and AOT publish, commit style with the trailer.

## Review Focus

1. **A referenced assembly listing a hook for an entity this context does not have** (a shared library used by two contexts). The generator skips it silently, and startup logs it at Information, not as an error. The design's startup check is about types missing from the model the hook was registered on, not about other contexts' entities. Pinned in task 3.
2. **The same hook class reachable twice** (listed by a referenced assembly, and also declared locally through a linked file). It is registered once. Pinned in task 2.
3. **A referenced assembly built with an older generator** whose attribute lists a type that no longer exists. A clear generator diagnostic, not a crash. Pinned in task 2.

---

### Task 1: The attribute and its emission

**Interfaces:**
- `[AttributeUsage(Assembly, AllowMultiple = false)] public sealed class LittleMonkeyGeneHooksAttribute(params Type[] types) : Attribute { public IReadOnlyList<Type> Types { get; } }`, in Core, with `[EditorBrowsable(Never)]`.
- The generator, in a project with hook or caller context classes and no `[ApiContext]`, emits `LittleMonkeyGeneHooks.g.cs` containing `[assembly: global::LittleMonkeyGene.LittleMonkeyGeneHooks(typeof(global::X.TenantFilter), …)]`. Types are sorted by full name; only public, registrable classes are listed.

- [ ] **Step 1: Write the failing generator tests:**
  - `Project_without_context_lists_its_hooks`
  - `Non_public_hook_is_not_listed_and_gets_LMG034`
  - `Project_with_context_emits_no_attribute`
- [ ] **Step 2: Run, implement, run.**
- [ ] **Step 3: Commit:** `generators: projects without a marked context list their hooks in an assembly attribute`.

### Task 2: The context's project wires referenced hooks

- The context's generator reads `LittleMonkeyGeneHooksAttribute` from every metadata reference.
- For each listed type, it reads a `HookModel` or `CallerContextModel` with the existing readers, which take an `INamedTypeSymbol` and so work on metadata symbols too, and merges them with the local lists before `Emitter.Emit`.
- A listed type that cannot be resolved, or is no longer a hook, reports **LMG035**, Warning, `ReferencedHookUnavailable`: `"'{0}' is listed by assembly '{1}' but is not a hook or caller context class that can be registered; rebuild '{1}'"` (Review Focus 3).

- [ ] **Step 1: Write the failing tests.** They use the harness to compile a "Hooks" assembly to a `MetadataReference`, then the context project.
  - `Referenced_filter_is_registered`
  - `Referenced_base_type_step_is_registered` (depends on the base-type plan)
  - `Referenced_caller_context_is_registered`
  - `Duplicate_listing_registers_once` (Review Focus 2)
  - `Stale_listing_reports_LMG035`
  - `Hook_body_edit_keeps_outputs_cached` (`Rerun`)
  - `Output_compiles_and_runs`: load both assemblies, and run a read through a referenced filter.
- [ ] **Step 2: Run, implement, run.**
- [ ] **Step 3: Commit:** `generators: the context's project registers hooks listed by referenced assemblies`.

### Task 3: Startup check and LMG001 for referenced hooks

- `ApiModelValidator` notes, per registered hook from a referenced assembly, whether its entity type (or base type) matched any entity.
  - A hook that matched nothing is logged at Information, event 6: `"Hook {Hook} from {Assembly} matches no entity of {Context}; it is not used."` (Review Focus 1).
- LMG001 behaviour in projects without a context is unchanged: still silent, because there is nothing to compare against. In the context's project it now also covers referenced hooks, reported on the context class, since the hook has no source location there.

- [ ] **Step 1: Write the failing tests**, the startup log and the LMG001 case.
- [ ] **Step 2: Run, implement, run.**
- [ ] **Step 3: Commit:** `core: startup reports referenced hooks that match no entity`.

### Task 4: Sample and docs

- [ ] **Step 1: Sample.** Move the sample's tenant hooks (`TenantFilter`, `TenantStamp`, `TenantContext`, `CurrentTenant`) into a new project `samples/LittleMonkeyGene.Samples.Tenancy`, referenced by the Shop sample. Every test still passes unchanged, which proves the wiring.
- [ ] **Step 2: Publish.** `build/check-publish-warnings.sh` on the trimmed and AOT publish of the sample, which now spans two assemblies.
- [ ] **Step 3: Docs.** README "Hooks in other projects"; CHANGELOG entry, with a heads-up that LMG018 changed meaning and that LMG034 and LMG035 are new. Update `AnalyzerReleases.Unshipped.md`.
- [ ] **Step 4: Run** the full suite, the providers and the publish checks. Update the totals.
- [ ] **Step 5: Vault.** Update the *Hook Pipeline Design* status row (outside the repository).
- [ ] **Step 6: Commit:** `samples: tenancy hooks in their own project; docs`.
