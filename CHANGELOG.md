# Changelog

The library has no release yet; see `docs/release-process.md` for how one is cut.

## Unreleased

- Core and the in-process API: update, replace and delete by key (`UpdateAsync`, `ReplaceAsync`, `DeleteAsync`) through the same hook pipeline as insert, with optimistic concurrency on any EF Core concurrency token, shadow tokens included (`ConcurrencyTokenOf<T>`, `WithConcurrencyTokens()`, `expected`); a changed row is `PreconditionFailed`, a hidden or missing one `NotFound`.
- OData: `PATCH`, `PUT` and `DELETE` by key; weak ETags on every entity of a set with a concurrency token, `If-Match` (one tag or `*`, a stale tag `412`, `*` on a hidden or missing row `412`), and `$metadata` annotations: `Core.OptimisticConcurrency` on such sets, `Core.Computed` on tokens, generated keys and properties generated on insert and update or computed, `Core.ComputedDefaultValue` and `Core.Immutable` on properties with a database default, `Core.Immutable` on properties generated only on update, and `Core.Permissions` `Read` on properties without a setter. A key no visible row has is `404` with the same message for a read and a write.
- GraphQL: `update{T}(input:)` and `delete{T}(input:)` mutations, and a `concurrencyToken: String!` field on every entity type with a concurrency token, which the mutations take as an optional `concurrencyToken: String`. Token properties are not fields of `Create{T}Input` or `Update{T}Input`.
- Core: guarded ordering ranks null itself: first ascending and last descending on every provider, as OData requires, including a key that reads through a missing reference. On PostgreSQL, which sorted null last ascending, this changes the order of such rows. Ordering by a nullable key now adds a `CASE WHEN ... IS NULL` term to ORDER BY on every provider, which can keep an index on that column from serving the sort.

### Heads-up

- Every exposed OData entity set now accepts `PATCH`, `PUT` and `DELETE`, and every GraphQL entity type gets `delete{T}` (and `update{T}` where it has a property an update can change). Limit them with `Operation.Update` and `Operation.Delete` authorizers.
- OData ignores, rather than refuses, the values a body gives for computed and read-only properties, and for the key and every generated property in a `PATCH` or `PUT`, as OData 4.01 §11.4.2 and §11.4.3 require; a generated key in a `POST` body is ignored too. An ignored value is not read at all, so a `null` or a placeholder of another type there does not refuse the body.
- Consequences of that rule: a property with a database default (`HasDefaultValue`, `HasDefaultValueSql`) or generated only on update keeps the value a `POST` body or a `create{T}` input gives (the default applies when it gives none, or gives the CLR default, as in EF Core), but an update cannot change it: OData ignores a value in a `PATCH` or `PUT` body, and `Update{T}Input` has no field for it; and a concurrency token can no longer be set through OData or GraphQL on insert, so a client-managed token needs a default or an insert hook that sets it (the sample's `SupplierVersionStamp` shows one).
- Every non-key property the database generates only on insert (`ValueGenerated.OnAdd`) counts as a database default and is taken on insert, a non-key identity or sequence column included, whose given value the database may then refuse.
