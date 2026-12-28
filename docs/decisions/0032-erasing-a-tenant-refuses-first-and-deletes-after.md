# ADR 0032: Erasing a tenant refuses late writes first and deletes after

**What this is:** the decision to add one call that removes every cached answer of a tenant, over all its scopes, and what that call promises. Read it before you change `RemoveTenantAsync`, or before you add it to a store.

- **Status:** Accepted. Every store in this repository does it.

## Context

A customer leaves, or asks for its data to be deleted. The application has to remove what the cache holds for that tenant. Until now it could not:

- `InvalidateScopeAsync` works on one scope. An application would need a list of every scope it ever used.
- The scope of a chat entry holds a fingerprint of the request, so an application cannot rebuild it at all.

The hard part is not the deletion. It is an answer that is being computed at that moment. The model call started before the erase, and its answer must not be stored after it.

## Decision

`RemoveTenantAsync(tenantId)` is a member of `ISemdisStore` and of `ISemdisCache`. It removes the entries of every scope whose `TenantId` is exactly that text.

- **Refuse first, delete after.** The version of every scope of the tenant changes, also of a scope that the store has never seen, and no scope is cleared while an older version still works for it. A write that carries an older version is refused, as after `RemoveScopeAsync`. So when the call returns, no entry from before it can be read, and no late answer brings one back.
- **It is not one atomic step.** Lookups that run meanwhile can still find an entry that is not deleted yet. When the call throws, a part can be gone and the rest can still be read. A second call finishes it.
- **It returns the number of deleted entries**, expired ones included. `0` can mean that the tenant had nothing, or that the id is wrong. An application that [keys its tenant ids](../guides/privacy-and-isolation.md#hide-tenant-ids-from-someone-who-reads-the-database) and passes the plain id gets `0` and no error, because Semdis cannot know the difference.
- **A store that cannot do it says so.** The member has a default implementation that throws `NotSupportedException`, so a store, decorator or cache of your own still compiles, and never looks like one that found nothing. A store factory reports `StoreCapabilities.TenantRemoval`, and the conformance kit checks both cases.
- **The decorators pass it on.** An open circuit does not stop it ([ADR 0023](0023-circuit-breakers-count-cancelled-calls.md)). With metrics on, it counts as a removal with the reason `tenant`. The tenant id is never recorded.
- **`CacheScope.FingerprintOfTenant` is the key for a database.** A database store holds only the fingerprint of a scope, which mixes all six fields, so it cannot find the entries of a tenant. This gives such a store a value to keep beside it: `t1:` and a SHA-256 of the tenant id. It is a hash and not the plain id, to stay with [ADR 0027](0027-semdis-does-not-key-the-scope-fingerprint.md), but it is easier to guess than the fingerprint of a scope. An application that must hide its tenant ids has to key them itself.

### In the in-memory store

The store knows only the scopes that have a partition. A caller can hold a token for a scope that has none, for example for the first question in it. So `InMemoryStore.RemoveTenant` first raises the version floor of the whole store, under the lock that also publishes new partitions. Then it clears each partition of the tenant with `RemoveScope`.

- A partition that was published before the raise is found, and its version changes under its own lock.
- A partition that is published after it starts at the new floor or above, so it matches no older token.

The change to the engine is this one method. Lookups and writes run the same code as before, so there are no numbers for them. The call goes through the list of scopes once.

Rejected:

- **A list of the scopes of each tenant.** It would have to hold scopes that have no entries yet, and grows without a bound.
- **A second version for each tenant, checked on every write.** It would not touch the tokens of other tenants, but costs memory for each tenant and work on every write, for a call that is rare.
- **A reserved tag with the tenant.** Removal by tag works inside one scope.
- **Returning `0` from a store that cannot do it.** The application would report an erase that did not happen.

### In the stores on `SemdisStoreBase`

Each record gets two more texts. `Tenant` is the fingerprint of the tenant. `Details` belongs to the base: a format number, the version of the tenant that the writer read, and the token usage. The removed tenant has a state of its own, of the same kind as a scope ([ADR 0021](0021-store-base-and-scope-ledger.md)), under its fingerprint. A provider needs no new member for that, because it treats the name of a state as opaque.

- **The version token is the sum** of the version of the scope and that of the tenant. Both only rise, so the sum is the same only when neither moved.
- **A lookup shows a record** when the state of its scope shows it and the record is not older than the last removal of its tenant. The two states are read at once, after the record.
- **The erase is one write of the tenant's state.** From then on no older record can be read, also when the process dies. After it, the whole cache is listed and the records are deleted. A write that passed its check before and lands later is hidden for good, and `CompactAsync` deletes it.
- **A record without a tenant is deleted by every erase**, whoever it belongs to. An older version of a provider wrote it, so nobody can say that it is not the tenant's. Keeping it would mean reporting an erase that may not have happened.
- **What it costs:** one more small read, at the same time as another, for each hit, write and read of the version. A miss costs nothing more.

Rejected:

- **A list of the scopes of a tenant in one state.** It grows without a bound, and every first write of a scope would have to change it.
- **One state for each tenant in place of each scope.** All writers and removals of a tenant would compete for it.
- **The plain tenant id on the record.** See ADR 0027.
- **An option for providers to list by tenant in the database.** An erase is rare, and listing the cache is what compaction does already. The field makes it possible later.

### In the PostgreSQL store

Each entry gets the columns `tenant`, the fingerprint, and `usage`. The versions table gets a row for a tenant when it is first removed, and the version token is the same sum as above.

- **First a short transaction.** It takes an advisory lock for the tenant, raises its version, and reads the largest entry id in the table. A write with a version token holds the same lock in shared mode while it checks and stores. So each such write is either in the table before the raise, or reads the new version and is refused.
- **Then the deletion, in batches outside that lock.** It goes once through the rows up to that id, 1,000 at a time, so writers do not wait for the erase and no single statement runs into the command timeout on a large table. The call returns only when all of them are gone. It skips a row that another session has locked and comes back to it alone, so it cannot be part of a deadlock.
- **Unlike in a base store, the version does not hide the rows.** A lookup stays one read of one table. So when the call throws, the rows that are left can be read until it is repeated.
- **A row without a tenant is deleted**, for the same reason as above. In a table from before the upgrade that is every row, so the first erase clears it.
- **The columns are added in the background, never by a request.** `ALTER TABLE` needs an exclusive lock, and every query that comes after a waiting one waits too. So the store gives up on the lock after a millisecond and tries again, for about 5 seconds. Then it looks once a minute, and at the next erase. That also finds columns that somebody else added. Until then it reads and writes without them. Only an erase waits for the columns, and fails when they are not there.
- **An instance of an earlier version** checks only the version of the scope, so it can store a late answer after the erase. All instances have to be upgraded first.

Rejected:

- **One transaction for the raise and the deletion.** Writers of the tenant would wait for all of it, also `GetOrCreateAsync` with an answer that is already paid for. A large table would run into the command timeout, roll back, and could never be erased.
- **Raising the version of each scope of the tenant.** The rows from before the upgrade do not say whose they are, so it would be every scope in the table.
- **An index on `tenant`.** Every write would pay for a call that is rare.

## Consequences

- **Other tenants can lose a cache fill.** Raising the floor also changes the tokens of their scopes that hold no entries. An answer that is on its way to such a scope is not stored, once. No entry of theirs is touched.
- **A chat request that has only just begun can still be stored.** In Observe mode the model call starts at the same time as the probe, and the probe reads the scope version only after the scope resolver. An erase between the two is not seen. An application that must be sure stops the traffic of the tenant first, or makes the call again when those requests have ended. In Serve mode the model call waits for the probe, so this cannot happen.
- **Each cache and each process is separate.** The call covers one named cache. In-memory caches are one for each process, so every process has to make the call.
- **`InMemoryStore.RemoveScope` clears a scope in one step**, so lookups of that scope wait until it is done.
- The tenant id itself can stay in the memory of the process, in the names of empty scopes. In a database the hash of an erased tenant stays, with its version.
- **A stale writer can replace a newer answer in a base store.** The guard of a record write compares versions of the scope only. The record it leaves is hidden, so that is a miss and never a wrong answer.
- There is no erase for one user or author. The authorization scope would need the same treatment as the tenant.

`LateWritesNeverSurviveConcurrentTenantRemoval` in the conformance kit races writes against the call, and `TenantRemovalTests` in `tests/Semdis.InMemory.Tests` stops a write while it is making its scope. `SemdisStoreBaseTests` stops single calls of a base store and fails them halfway, and `SemdisStoreBaseScheduleTests` erases the tenant in random schedules. `PgVectorStoreTests.Tenants.cs` races writes and other removals against the call on many connections to a real PostgreSQL.

## Related

- [Removing cached answers](../guides/privacy-and-isolation.md#removing-cached-answers)
- [Cache engine: invalidation and late writes](../components/cache-engine/README.md#invalidation-and-late-writes)
- [ADR 0021: a store base class with one guarded state per scope](0021-store-base-and-scope-ledger.md)
- [Decisions index](README.md)
