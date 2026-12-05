# Changelog

The library has no release yet; see `docs/release-process.md` for how one is cut.

## Unreleased

- Core and the in-process API: update, replace and delete by key (`UpdateAsync`, `ReplaceAsync`, `DeleteAsync`) through the same hook pipeline as insert, with optimistic concurrency on any EF Core concurrency token, shadow tokens included (`ConcurrencyTokenOf<T>`, `WithConcurrencyTokens()`, `expected`); a changed row is `PreconditionFailed`, a hidden or missing one `NotFound`.
- OData: `PATCH`, `PUT` and `DELETE` by key; weak ETags on every entity of a set with a concurrency token, `If-Match` (one tag or `*`, a stale tag `412`), and `$metadata` annotations: `Core.OptimisticConcurrency` on such sets, `Core.Computed` on tokens and on generated or computed properties (generated keys included), and `Core.Permissions` `Read` on properties without a setter. A key no visible row has is `404` with the same message for a read and a write.
- GraphQL: `update{T}(input:)` and `delete{T}(input:)` mutations, and a `concurrencyToken: String!` field on every entity type with a concurrency token, which the mutations take as an optional `concurrencyToken: String`. Token properties are not fields of `Create{T}Input` or `Update{T}Input`.

### Heads-up

- Every exposed OData entity set now accepts `PATCH`, `PUT` and `DELETE`, and every GraphQL entity type gets `delete{T}` (and `update{T}` where it has a property an update can change). Limit them with `Operation.Update` and `Operation.Delete` authorizers.
- OData ignores, rather than refuses, the values a body gives for computed and read-only properties, and for the key in a `PATCH` or `PUT`, as OData 4.01 §11.4.2 and §11.4.3 require; a generated key in a `POST` body is ignored too. An ignored value is not read at all, so a `null` or a placeholder of another type there does not refuse the body.
- Consequences of that rule: a property with a database default (`HasDefaultValue`, `HasDefaultValueSql`) counts as generated, so a value a `POST` body gives for it is dropped without an error; and a concurrency token can no longer be set through OData or GraphQL on insert, so a client-managed token needs a default or an insert hook that sets it (the sample's `SupplierVersionStamp` shows one).
