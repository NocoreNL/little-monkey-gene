# Hidden Properties — Design

**Status:** approved by the owner on 2026-12-10, after the builder check. For 0.1.0, on `docs/v1-plans` (PR #23).

## Intent
A host must be able to keep a scalar property of an exposed entity out of the API without removing it from the EF Core model. Typical cases are `PasswordHash`, `InternalNotes` and `CostPrice`. Today `IConfigureApi` can hide sets and navigations but not properties, so such a column is readable, filterable and writable by every client. That is a security gap. The vault left property hiding to the DTO design ("Hide covers sets and navigations. Hiding ordinary properties belongs with the DTO design"). The owner decided on 2026-12-10 to build it now, apart from DTOs.

## Decisions by the owner
- Property hiding ships in 0.1.0.
- **Hidden means hidden on every surface, including the in-process API** (option b). Operations' `ctx.Api` is an in-process caller, so it doesn't see the property either. `ctx.Query` hands an operation its own EF queryable, like `ctx.Db`: lambdas written on it are host code and are not guarded. What an operation hands back to its caller is reset (see "Operations"). **(controller's call after task 4)**

## Goals
- `api.Hide<Product>(p => p.CostPrice)` in `ConfigureApi` hides one scalar property.
- No surface reveals that a hidden property exists:
  - `$metadata`
  - `$openapi`
  - the GraphQL schema and SDL
  - responses of every kind
  - refusal messages: a hidden property is refused exactly as an unknown property is
- No caller can read, filter, order, select or write a hidden property through OData, GraphQL or the in-process API.
- Hooks and direct database access are unaffected. Filters, scopes, steps, validators, wrappers, authorizers and `ctx.Db` see and may use the property.

## Non-goals
- DTOs, renaming or reshaping. These stay in the deferred domain-model design.
- Property-level authorization (visible to some callers only) and masking.
- Hiding members of operation parameter or result records, or of complex types that are not EF properties.

## Anti-goals
- A hidden value leaking through any path:
  - an error message
  - a refusal that differs from the one for an unknown name
  - an ETag
  - a `$count` with a `$filter` on the property
  - a GraphQL `where` or `order`
  - an `$expand` projection
  - an OpenAPI schema
  - the value a write returns
- A hidden property silently making every insert fail.

## Approach
Use one rule, held by the exposed model that every surface already reads. The adapters build their schemas from `ExposedModelBuilder`, and the in-process caller's guard decides what a lambda may touch. Each consults the same omission set. **(controller's call)**

Rejected alternatives:
- **Per-adapter attribute or option.** Rejected: it is three lists to keep in step, and the in-process API would have none.
- **EF `Ignore`.** Rejected: it removes the property from the host's own code.

## The design

### Configuration
- `ApiConfiguration<TContext>.Hide<TEntity>(Expression<Func<TEntity, object?>> member)` already hides a navigation. It now accepts a scalar property as well, with the same plain-property-read rule and analyzer LMG032. **(controller's call: one method, no new overload)**
- A hidden property declared on a base type is hidden on every derived registration, as navigations are.

### Refused at startup
Each refusal is an error that names the property:
- a key property;
- a property that is part of a foreign key;
- a concurrency token;
- a property of an owned type, reached through the owner. The owned reference as a whole is a navigation, and is hidden as one.
- a property declared on a base type, hidden through `Hide<Derived>(...)`. A property declared on a base type is hidden on the base, as navigations are.
- a property of a keyless entity type. The reset of a hidden value needs an entry of the context, and EF Core gives a keyless row none.

These errors come from the startup validation, which the adapters run when the host starts and `Validate{Context}Api` runs for in-process hosts. A host that uses only the in-process API and never calls it still gets them: the first in-process call checks the hidden members against the context's model (`OperationRunner` calls `ApiModel.ThrowIfHiddenMembersInvalid`), after the caller context classes and before any lambda is analysed or hook runs, and throws `InvalidOperationException` with every fault.

### Warned at startup
- A hidden property that is required has no database default or value generation, and has no insert step on its entity type, gets a warning. The warning says that an insert through the API stores the default, or fails for a non-nullable reference type, unless a step sets it. **(controller's call after the builder check: this covers every required hidden property, worded as "stored as the default")**
- The sample's hidden `CostPrice` is `decimal?`, so it gets no warning.

### Reading
- OData: `$metadata` and `$openapi` leave the property out. Responses never contain it. `$select`, `$filter`, `$orderby` and nested options naming it get the same answer as an unknown property.
- GraphQL: the object type has no field for it, and the `where`, `order` and input types leave it out.
- The projection never reads its column for clients.
- In-process:
  - `Query<T>()` results carry the property's sentinel (the CLR default unless the host configures `HasSentinel`) in the hidden property. The column isn't read where the projection allows it. **(left to the builder: how to guarantee the default without reading the column, with the guarantee pinned by a test that spies on the SQL)**
  - A lambda that touches the property (`Where`, `OrderBy`, `Select`) is refused like a hidden navigation, with a message that doesn't name it as hidden: "is not part of the API".
  - Every object the in-process API hands out (reads, write results, operation results, `ctx.Api` reads) carries the default. A host that passes one to EF's `Update` (`db.Update(obj)`, or `ctx.Db.Update(row)` in an action) and saves stores the default over the real value; before hiding existed, this pattern lost nothing. **Rule:** never `Update` such an object through EF; use `UpdateAsync`/`ReplaceAsync`, which keep hidden values, or read through `ctx.Db` to change it directly. The guide, the in-process and operations guides and the XML remarks on `ApiCaller` and the operation contexts' `Api` say so.

### Writing
- OData `POST` and `PATCH`, and GraphQL inputs: naming the property is refused like an unknown property.
- OData `PUT` keeps the database value of a hidden property. It doesn't reset it.
- In-process:
  - `InsertAsync`: the caller's value is replaced by the property's sentinel (the CLR default unless the host configures `HasSentinel`) before the steps run, so a step can set it.
  - `UpdateAsync`: a change to it is refused as `Invalid`.
  - `ReplaceAsync`: keeps the database value.
- Results returned from writes carry the property's sentinel (the CLR default unless the host configures `HasSentinel`), reset in place as described under "Instances".

### Instances: who sees what
**(controller's call, revised after the plan review)** Nothing is copied. Each hidden property is reset in place at the point where an object leaves the pipeline for a caller. This keeps object identity, the token table used for ETags and `concurrencyToken`, the key written back on insert, and derived runtime types.
- **Insert.** The caller's value is reset on the caller's object, which EF then tracks as today, before the steps run, so a step can set it. All hooks, the after-insert and committed hooks included, see the real value. After the last committed hook, the hidden properties are reset on that object before it is returned. The caller's object therefore ends with the key filled in and the hidden properties at their default.
- **Update and replace.** The tracked entity is reset in place after the last committed hook. `ReplaceAsync` leaves hidden properties out of the replace copy, so the database value is kept.
- **Reads.** `AsNoTracking` reads give fresh instances. The in-process reads (`Query<T>()`, `WithConcurrencyTokens`) reset them in place before returning them, and so do re-reads of operation results (`EntityReread`). In-process reads may fetch the column. The adapters' projected reads (`$expand`, GraphQL selections) must not fetch it. Plain OData reads without `$expand` load whole entities through the in-process query and fetch the column, but the serializer writes EDM properties only. **(controller's call after task 2)**
- **The copy and reset helper.** It is built from EF metadata (property getters and setters, as `InsertOperation` and `ReplaceOperation` already use) and dispatches on the runtime type. There is no reflection on a request path, and it is trim/AOT-safe with a compiled model.

### After a write (controller's call after task 7)
- The hidden properties are reset only after the context's last commit. After the reset, the entity is detached, so no later `SaveChanges` can store the default.
- Inside an action, the reset is deferred until the action has committed and its committed hooks and callbacks have run. Until then, a `ctx.Api` write result inside the action body still shows the real value. The body is host code, and the action's results reach the caller reset.
- For entity types with hidden properties, the entity is no longer tracked after an in-process write. A host that tracked the same entity in a reused context finds its object detached and reset.
- Detaching does not clear navigations. A graph the host loaded in the same context (`Customer.Items`) still holds the reset entity. A plain `SaveChanges` stores nothing. `db.Update(customer)` tracks the entity as modified and stores the default. `db.Attach(customer)` tracks it as unchanged, so it stores nothing, but the tracked instance holds the default and identity resolution hands it to later `ctx.Db` and hook reads in that context. **Rule:** after an in-process write of a type with hidden properties in a shared context, don't re-attach graphs that hold that entity; reload them.
- The same hazard holds for any object the API hands out, not only graphs: reads, write results, operation results and `ctx.Api` reads all carry the default, and `db.Update(obj)` or `ctx.Db.Update(row)` followed by a save stores it over the real value. Before hiding existed, this lost nothing. **Rule:** never `Update` such an object through EF; use `UpdateAsync`/`ReplaceAsync`, which keep hidden values, or read through `ctx.Db` to change it directly. **(final review)** **(controller's call after the task 7 review: document, don't redesign; task 8 puts it in the guide)**
- An insert refused by the pending-changes check leaves the caller's object untouched: no step ran, and it may be the host's own pending entity.
- The reset entity is the context's tracked instance. An after-commit hook that invokes an action writing the same entity on the same context has it reset by that action's write, so the hooks after it see the default. Nothing is stored.

### Operations (owner's decision: hide here too; corrected after the plan review)
For in-process callers, an operation's entity results, single or in a list, and the rows of a composable result, have their hidden properties reset before they are returned (`EntityReread` and the composable read path). Code inside the operation still sees real values through `ctx.Db` and hooks.

Entities inside result or parameter records cannot occur: the model build refuses them (`EntityCarriage.Check`), and so does the generator (`EntityInOperationRecord`). An entity cannot be an operation parameter. The tests pin these refusals instead.

### ETags and tokens
- Concurrency tokens can't be hidden.
- ETag values are computed from tokens only, so nothing changes there. **(builder to confirm)**

### Hooks
- Hooks receive the full entity. For writes it is the tracked entity, so a step sees the database value on update and can set the value on insert.
- Hook-supplied filter and scope predicates may use hidden properties. Only caller lambdas are refused.

### Analyzer
- LMG032 already checks the lambda.
- No new rule. **(controller's call)**

## Testing
- **Parity across OData, GraphQL and in-process:** for each read and write path in the lists above, the answer for a hidden property is the same as for an unknown property.
- **No-leak tests:**
  - SQL spy: the column is never selected for client reads, `$expand` included.
  - `$metadata`, `$openapi` and SDL don't contain the name.
  - Responses don't contain the value.
- **Startup:** the errors and the warning.
- **Hooks:** a filter on a hidden property applies. A step sets a hidden required property on insert. `ctx.Db` reads it.
- **Sample:** `Product.CostPrice` (new, decimal, seeded) is hidden. A step or the seed sets it. The guide "Shaping the API" gets a section on it.

## Left to the builder
- Exactly how in-process reads guarantee the default (projection versus materialise-then-reset), within the SQL-spy test.
- The exact text of the startup errors and the warning.
- Whether `$select=*` and the default select need any change beyond the exposed model.
