# Steps, Wrappers and Authorizers on Base Types Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A write step, wrapper or authorizer declared on a base class or interface of an entity applies to every exposed entity that derives from or implements it, as filters already do. For example, `IBeforeInsert<IAuditable>` stamps every auditable entity, and `IAuthorize<ITenantOwned>` guards every tenant-owned set. A scope declared on a base-type filter is honoured. LMG009 is retired.

**Architecture:**
- The hook interfaces are invariant, and the steps and wrappers take `WriteContext<T>`, so a hook for `IAuditable` cannot be registered as `IBeforeInsert<Product>` directly. Instead, `EntityBuilder<T>` gains `Base{Kind}<TBase, THook>()` registration methods that wrap the hook in a small typed adapter.
  - **The adapter** implements the entity's interface (`IBeforeInsert<T>`), builds a `WriteContext<TBase>` view of the `WriteContext<T>`, and calls the hook with the entity as `TBase`.
  - **Authorizers** need no context view: `AuthorizeContext` is not generic, so the adapter only forwards.
- The generator emits `Base{Kind}` where it emits `BaseFilter` today.
- Order: base hooks join the same `OrderedHooks` list as direct hooks, ordered by `[HookOrder]` and then by full name, so a host can interleave them.

**Tech Stack:** .NET 11, Roslyn generators.

**Spec:** the vault note *Hook Pipeline Design*, section "Base types and interfaces (decided)": "The same rule is intended for the other hook kinds (`IBeforeInsert<IAuditable>`). Only filters are built so far; a step, wrapper or authorizer on a base type is reported by LMG009 and not applied", and "A scope declared on a base-type filter (`IFilter<ITenantOwned>, IScoped<ITenantOwned>`) is not honoured yet". Background: `docs/spike-3-findings.md` lines 42 and 76.

## Global Constraints

- Branch `feature/base-type-hooks` from `main` after the `IConfigureApi` plan.
- Derived-type steps (`IBeforeInsert<SavingsAccount>` applying through the `Accounts` set) are **not** in scope. Only base types and interfaces of an entity are. A step on a derived type that has no set of its own stays reported, by a narrowed LMG009 (see task 3).
- `WriteContext<TBase>` given to a base hook is a **view**:
  - `User`, `DbContext`, `CancellationToken`, `Items`, `Invocation`, `Operation`, `OriginalValues` and `ChangedProperties` are the same objects;
  - `EntityType` is the entity's type (`typeof(T)`), not `TBase`, so a shared hook knows what it is serving.
- The adapters are generic classes closed by the generated registration. No `MakeGenericType`, and a clean trimmed and AOT publish.
- 0 warnings, StyleCop, XML docs, commit style with the trailer.

## Review Focus

1. **The same hook class implementing `IBeforeInsert<IAuditable>` and `IBeforeInsert<Product>`.** It runs twice for a product, once per registration, in order. Document this, and make sure `TryAddScoped` registers it once. Pinned in task 2.
2. **A base-type authorizer denying, with a direct authorizer allowing.** The first rejection wins, in registration order, as today. Pinned in task 1.
3. **A base-type wrapper that does not call `next`** (a soft delete through `IAroundDelete<ISoftDeletable>`). The entity is never staged for deletion, the flag is saved, and the concurrency token is still checked. Pinned in task 1.
4. **A base-type scoped filter whose scope names a navigation that only some derived entities have.** On entities without it, the scope must not match silently. Validation fails, naming the entity. Pinned in task 4.

---

### Task 1: Core adapters and `EntityBuilder<T>` methods

**Interfaces:**
- On `EntityBuilder<T>`, with constraints `TBase : class` and `THook : class, I{Kind}<TBase>`. Each calls `EnsureAssignableTo<TBase>()` and adds an adapter to the same list the direct method uses, with the same `order` parameter where the direct method has one.
  - `BaseAuthorize<TBase, THook>()`
  - `BaseBeforeInsert`, `BaseValidate`, `BaseAroundInsert`, `BaseAfterInsert`, `BaseAfterInsertCommitted`
  - the same five for Update and for Delete
- Internal adapters such as `BaseBeforeInsert<T, TBase, THook> : IBeforeInsert<T>`, holding the resolved `THook`. Each converts `WriteContext<T>` to `WriteContext<TBase>` through an internal `WriteContext<T>.As<TBase>()`.

- [ ] **Step 1: Write the failing tests** (Core.Tests, Shop fixture; `Product : ITenantOwned`; add `IAuditable` to `Product` in the test model if needed):
  - `Base_before_insert_runs_for_every_implementing_entity`
  - `Base_validator_rejects`
  - `Base_around_delete_soft_deletes` (Review Focus 3)
  - `Base_after_update_committed_runs_after_commit`
  - `Base_authorizer_denies_with_its_problem` (Review Focus 2)
  - `Context_view_shares_items_and_reports_the_entity_type`
  - `Base_and_direct_hooks_interleave_by_order`
- [ ] **Step 2: Run, implement, run.**
- [ ] **Step 3: Commit:** `core: steps, wrappers and authorizers registered through a base type or interface`.

### Task 2: The generator emits them

- `Emitter.Registration`: when `entity.BaseTypes.Contains(implementation.Argument)`, emit `.Base{Kind}<{Arg}, {Hook}>({order})` for every non-filter kind, and `.BaseAuthorize<{Arg}, {Hook}>()`.
- The hook type is added to the `TryAddScoped` set once, however many registrations it gets.

- [ ] **Step 1: Write the failing generator tests:**
  - `Base_step_is_registered_on_each_entity`
  - `Base_authorizer_is_registered`
  - `Hook_with_direct_and_base_registrations_is_added_once` (Review Focus 1)
  - `Output_compiles_and_runs`: load the output and run an insert through a base hook.
- [ ] **Step 2: Run, implement, run.**
- [ ] **Step 3: Commit:** `generators: emit base-type steps, wrappers and authorizers`.

### Task 3: LMG009 narrowed

- LMG009 now covers a non-filter hook on a type that **derives** from an entity but has no set of its own. That is still not applied. New message: `"'{0}' implements {1} for '{2}', a type derived from an entity; only filters are applied to derived types"`.
- Base types and interfaces of entities no longer report.

- [ ] **Step 1: Update the analyzer tests:** the old LMG009 cases become negative cases, and add the derived-type case.
- [ ] **Step 2: Implement.** Update the title in `AnalyzerReleases.Unshipped.md` (the rule changes meaning before its first release).
- [ ] **Step 3: Commit:** `generators: LMG009 covers only hooks on derived types`.

### Task 4: Scopes on base-type filters

- `EntityBuilder<T>` gains `ScopedBaseFilter<TBase, THook>()` and `ScopedBaseAsyncFilter<TBase, THook>()`, with `THook : IFilter<TBase>, IScoped<TBase>`. They use `ScopeDefinition.For<THook, TBase>()`.
- The scope's hops name navigations declared on `TBase`, or reached through it. Applied to entity `T`, a hop matches the same navigation name on `T`.
- The generator emits the scoped variant when `hook.ScopedFor` contains the base argument.
- `ApiModelValidator` checks every scope hop against each entity the filter is registered on. A hop that `T` does not have is a startup error naming the hook, the entity and the hop (Review Focus 4).

- [ ] **Step 1: Write the failing tests:**
  - `Base_scoped_filter_applies_only_at_its_places`
  - `Base_scope_hop_missing_on_an_entity_fails_validation`
  - generator: `Scoped_base_filter_is_emitted`
- [ ] **Step 2: Run, implement, run.**
- [ ] **Step 3: Update `docs/spike-3-findings.md`** with a dated note that the gap is closed.
- [ ] **Step 4: Commit:** `core: honour scopes on filters declared on a base type or interface`.

### Task 5: Sample and docs

- [ ] **Step 1: Sample.** The sample's tenant stamp (`TenantStamp : IBeforeInsert<Product>`) becomes `IBeforeInsert<ITenantOwned>`, so it covers every tenant-owned set, and the sample gains a second tenant-owned set's insert test. `ProductAuthorizer` stays direct.
- [ ] **Step 2: Docs.** README "Hooks on base types": what applies and what doesn't (derived types). CHANGELOG entry, with a heads-up that LMG009 changed meaning.
- [ ] **Step 3: Run** the full suite, the providers and the publish checks. Update the totals.
- [ ] **Step 4: Vault.** Update the *Hook Pipeline Design* status row (outside the repository).
- [ ] **Step 5: Commit:** `samples: a tenant stamp for every tenant-owned set; docs`.
