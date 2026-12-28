# ADR 0021: A store base class with one guarded state per scope

**What this is:** the decision to write the database stores on one base class, `SemdisStoreBase`, that keeps one state for each scope and decides on every read what is still visible. Read it before you change the base class or a provider, or before you add a database.

- **Status:** Accepted.

## Context

`ISemdisStore` promises that a removed or outdated answer never comes back, also when a slow model call stores its answer after the scope was invalidated. The PostgreSQL store keeps that promise with transactions ([storage providers](../extending/storage-providers.md#how-the-compare-and-store-stays-race-free)). The other databases we wanted do not offer the same transaction, and some offer none. Writing the protocol once for each database would mean six race arguments to get right.

Every database we looked at can do two things atomically: change one record only if it has a given version, and upsert one record only if the stored one is not newer.

Rejected:

- **Native transactions in each store.** A separate proof for each, and Qdrant has no transactions.
- **Write, then check the version again, and delete on a mismatch.** A rejected replace destroys the old entry, which the contract forbids.
- **An adapter over a general vector-store abstraction.** It cannot ask for a fresh read or a conditional write, so it is not safe on eventually consistent services.

## Decision

`SemdisStoreBase` (`src/Semdis.Abstractions/Stores/`) implements the whole of `ISemdisStore`. A provider implements six abstract members and may override three virtual ones ([how](../extending/storage-providers.md#write-a-provider-on-semdisstorebase)).

- **One state for each scope**, changed only by compare-and-swap and never deleted. It holds a version, a *floor* (records written under an older version are invalid), a *mark* for each removed tag or key (the same, for those records only), and the ids of the last 16 state writes. A state of an unknown format is refused.
- **A tenant that was removed has a state of its own** of the same kind, when the provider keeps the tenant of each record ([ADR 0032](0032-erasing-a-tenant-refuses-first-and-deletes-after.md)). A version token is then the sum of the two versions.
- **One record for each scope and exact-match key**, stamped with the scope version its writer read.
- **Visibility is decided on read.** A record is shown when its version is at least the floor and every mark that applies to it. So an invalidation is one write of the state: atomic, and complete even if the process dies before anything is deleted.
- **The record write is guarded:** it never replaces a record with a greater version. A stale writer cannot destroy a newer answer.
- **A record is written once.** Nothing is read after it and it is never written again. A second write under a newer version could bring back an answer that was removed after the first one was applied.
- **The write ids make a lost reply detectable.** `RemoveAsync(id)` that cannot know whether it removed an entry throws; it never answers `false` for an entry it removed.
- **Search is exact.** The default lists the scope and scores it in .NET; a provider overrides it with its database's exact search.
- **Six packages ship:** `Semdis.Storage.CosmosDb`, `DynamoDb`, `Qdrant`, `Redis`, `MongoDb` and `Sqlite`. All their public types are `[Experimental("SEMDIS001")]`, like the base class.
- **A provider refuses a server that cannot keep the guarantees** where it can tell: a weakly consistent Cosmos DB account, a Redis that can lose acknowledged data or has replicas, a Qdrant that is older than 1.16 or replicates its collections, a sharded MongoDB collection, an eventually consistent DynamoDB global table. Some of these have an option that accepts the risk.

The database must give: linearizable state reads; atomic compare-and-swap and guarded upsert of one record; acknowledged writes that are never lost, expired or evicted; and completed writes that every later read and listing sees.

### Why a late write cannot come back

The floor, each live mark and the version only rise, because a state is only replaced by one made from it. An invalidation commits at one write, with version `w`. A writer that checked before it stamps a smaller version, so wherever its record lands, every later read hides it if it is targeted. A writer that checks after the commit is rejected if it holds an old token, and is otherwise newer. No timing assumption is needed. Deleting only ever removes records that are already invisible, and names them by entry id.

`tests/Semdis.Testing.Tests` pauses and fails single database calls to check these cases (`SemdisStoreBaseTests`) and runs 2,000 random schedules (`SemdisStoreBaseScheduleTests`).

## Consequences

- A new database needs a store, a factory and a kit class, not a new protocol.
- **A versioned write is ordered at its version check.** An invalidation that does not target the entry, and lands during the write, does not reject it. `InMemoryStore` and PostgreSQL would reject it.
- **A write in flight can land after a newer answer to the same question was stored and then deleted.** No record is left to guard against it, so it is stored. An invalidation that targeted it still hides it; one that only targeted the newer answer, such as by a tag only that one had, does not.
- A hit takes two round trips and a miss one. The state is read after the records, so a lookup never judges a late write by an older state.
- A removal whose reply is lost, and that 16 others then overtake, is applied a second time and also removes what was stored in between. That costs misses. Failing instead would make the caller repeat it, with the same effect.
- A lookup that runs while entries are replaced or removed may return a match that was not the nearest at any one moment. It never returns one that was removed before the lookup began.
- On MongoDB, a lookup during a change of primary can return an answer that was just replaced.
- The state is read on every hit and holds up to 128 marks.
- After very many removals by distinct tags or ids, the base raises the floor, so older untouched entries expire too. That costs misses, never wrong answers.
- The default search moves the whole scope to the application, so DynamoDB, MongoDB and SQLite suit small scopes.
- Without a version token, a write that meets a newer record reports `Stored` but is not kept. `RemoveAsync(id)` that races a rewrite of the same question also hides the rewrite.
- Records hidden by an interrupted removal stay until `CompactAsync`, and statistics count them.
- **Losing a scope state, or restoring an older copy, can make removed answers readable again** on any database.
- The repo has two protocols: this one, and the transactions of the PostgreSQL store, which did not change.
- The conformance kit is stricter (73 tests when this was decided), so a third-party store that passed before may newly fail.
- SQL Server has no store yet.
- The six stores are tested against containers and emulators, not managed services or clusters. Mutation testing has no leg for them yet.

## Related

- [Storage providers](../extending/storage-providers.md)
- [ADR 0011: store factory and capability flags](0011-store-factory-and-capabilities.md)
- [ADR 0014: the store contract is asynchronous](0014-async-store-contract.md)
- [ADR 0015: PostgreSQL semantic search is exact by default](0015-postgresql-search-is-exact-by-default.md)
- [Testing](../engineering/testing.md)
- [Decisions index](README.md)
