# ADR 0027: Semdis does not key the scope fingerprint

**What this is:** the decision that `CacheScope.Fingerprint` stays a plain SHA-256, and that an application that needs a keyed hash (HMAC) applies it to the scope fields itself. Read it before you add a key to scoping, or when someone who can read your database must not learn your tenant ids.

- **Status:** Accepted.

## Context

The fingerprint is an unkeyed hash over all six scope fields ([ADR 0005](0005-cache-scope-partitions-and-sha256-fingerprint.md)). Whoever can read it can guess a tenant id such as `acme`, compute the fingerprint, and see if it matches (issue #29).

Where the scope can be seen today:

- **The database stores hold only the fingerprint.** `PgVectorStore` writes `CacheScope.Fingerprint`, and `SemdisStoreBase` gives the other six stores nothing else, so none of the text fields of a scope is written. In DynamoDB the partition key also holds a hash of the cache name. The fingerprint is in two places: on each entry, and on the version or state record of the scope, which a store never deletes ([ADR 0021](0021-store-base-and-scope-ledger.md)). *Since [ADR 0032](0032-erasing-a-tenant-refuses-first-and-deletes-after.md), the database stores also hold a hash of the tenant id alone on each entry, and on the version or state record of a tenant that was removed. It has no key either, and is easier to guess.*
- **The in-memory store holds the fields** as plain strings, in the memory of the process. It does not use the fingerprint.
- **Semdis's logs, metrics and traces hold neither by default** (`PrivacyTests` checks the chat middleware). With `CaptureFailureDetail` on, an exception is logged with its own text, which can hold anything.

So the problem is a person who can read the database or a backup of it.

A key in Semdis would mean that Semdis reads it, protects it, and has a plan for changing it. Changing it changes every fingerprint. In a durable store every entry would then be orphaned without a word: never matched again, and still there. A store cannot compute the new fingerprint of an old entry, because it does not have the fields.

## Decision

- **No key, and no option for one, in Semdis.** The fingerprint stays as it is.
- **The application keys the fields.** They are opaque strings that Semdis only compares and hashes, so an HMAC of the tenant id works as `TenantId`, and the same goes for any other field that is easy to guess. `HMACSHA256.HashData` is in the .NET library, and the application can use the place where it already keeps its secrets. The [privacy guide](../guides/privacy-and-isolation.md#hide-tenant-ids-from-someone-who-reads-the-database) has the code.

What this protects: someone who reads the database without the key can no longer test guesses. The fingerprint covers all fields together, so one field with a value they do not know is enough. *For the hash of the tenant id, that field has to be the tenant id.*

What it does not protect:

- Questions, answers, tags, sources and vectors. They are stored as before, and may name the tenant.
- The fact that entries belong to the same scope, how many there are, and when they expire.
- Anything from someone who has the key, or who can run code in the process.

## Consequences

- An unkeyed tenant id can still be guessed from a database. The guide says so.
- **A new key means a cold cache.** The same happens once when an application starts to use a key.
- **The old fingerprints stay in the database.** An old entry is deleted only by an invalidation, or by `CompactAsync` after it has expired. The version or state record of its scope stays even then, and an invalidation writes one if there is none. So an application that starts to use a key leaves fingerprints that can be guessed until it clears the whole cache, entries and versions or states, while no process uses it. The guide says how.
- Every process that shares a store must use the same key.
- An application that keys its tenant ids passes the keyed id to `RemoveTenantAsync` ([ADR 0032](0032-erasing-a-tenant-refuses-first-and-deletes-after.md)). For the plain id it finds nothing and returns `0`.
- We would look at this again if a user cannot key the fields in the application, or must have a key that can change without losing the entries. The second needs more than a keyed hash: a way to move entries to a new fingerprint, in every store.

## Related

- [Privacy and data isolation](../guides/privacy-and-isolation.md)
- [Abstractions: the fingerprint](../components/abstractions/README.md#fingerprint)
- [ADR 0005: scope partitions and the fingerprint](0005-cache-scope-partitions-and-sha256-fingerprint.md)
- [Decisions index](README.md)
