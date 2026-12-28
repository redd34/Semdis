# Storage providers

**What this is:** the guide to the database-backed stores of Semdis and to writing your own. It shows how to use each store that is in the repo ([PostgreSQL with pgvector](#postgresql-with-pgvector), [Azure Cosmos DB](#azure-cosmos-db), [DynamoDB](#dynamodb), [Qdrant](#qdrant), [Redis 8](#redis-8), [MongoDB](#mongodb) and [SQLite](#sqlite)), explains the contract a store must honour, and shows how to [write a provider on `SemdisStoreBase`](#write-a-provider-on-semdisstorebase). Read it before you put a cache on a database, or before you start a provider package.

> **Status:** the plug-in seam is built and the store contract is asynchronous ([ADR 0014](../decisions/0014-async-store-contract.md), `0.1.0-preview.2`; the published `0.1.0-preview.1` has the old synchronous contract). A provider implements `ISemdisStore`, usually by deriving from `SemdisStoreBase` ([ADR 0021](../decisions/0021-store-base-and-scope-ledger.md)), wraps it in an `ISemdisStoreFactory`, and registers it with `UseStore(...)`. A shared test kit (`Semdis.Testing`) checks the provider against the store contract. The repo has `InMemoryStore` and seven database stores. `SemdisStoreBase` and the six database stores built on it are not in a released version yet. Those six were tested against containers and emulators only, never against a managed cloud service.

![Where a database storage provider plugs in](../assets/images/extending/storage-provider-seam.svg)

*Figure 1. `SemdisCache` talks only to `ISemdisStore`. A provider implements that contract and may ignore the in-memory components. (The picture shows the store; the factory that creates it is described below.)*

> **Opt in to the experimental seam.** `ISemdisStoreFactory`, `SemdisStoreFactoryBase`, `StoreCapabilities`, `StoreCreationContext`, `StoreSettings` and `IQuestionNormalizer` (with `IQuestionNormalizerFactory` and `QuestionNormalizerBase`) are `[Experimental("SEMDIS001")]`. A provider project that uses them does not build until it opts in: add `<NoWarn>$(NoWarn);SEMDIS001</NoWarn>` to the project. `ISemdisStore` itself is not experimental. The marker stays until the first 1.0 release candidate; [ADR 0028](../decisions/0028-the-store-seam-stays-experimental-until-the-1-0-candidate.md) says what must be true before it comes off.

## Why a provider is a store, not a cache

`SemdisCache` (`src/Semdis/SemdisCache.cs`) is the facade your code calls. It embeds the question, builds a `CacheScope`, and then asks an `ISemdisStore` to find or save entries. The store owns everything about data: where it lives, how exact and semantic lookup run, expiry, tags and versions. So adding a database means adding an `ISemdisStore` implementation. The facade, the chat middleware and the embedders keep working unchanged.

## The contract you must honour

`ISemdisStore` is in `src/Semdis.Abstractions/Interfaces/ISemdisStore.cs`. A store built on `SemdisStoreBase` gets the behaviour in the table from the base class; [writing one](#write-a-provider-on-semdisstorebase) needs much less of this page. Every operation returns a `ValueTask`, takes the embedding as `ReadOnlyMemory<float>` and ends with a `CancellationToken`, so a network store never has to block a thread. `SimilarityThreshold` stays a plain property. The behaviours below are what `InMemoryStore` does and what its tests assert. A provider must behave the same, or document where it differs.

| Behaviour | What `InMemoryStore` does | What a provider must do |
|---|---|---|
| **Scope isolation** | Each `CacheScope` (6 fields: tenant, authorization scope, knowledge revision, request context, embedding model, embedding dimensions) is its own partition. Nothing is compared across scopes. | Key or partition every row by `CacheScope.Fingerprint` (a stable `v1:` plus SHA-256 hex, `src/Semdis.Abstractions/Scoping/CacheScope.cs`). Never return a row from another scope. |
| **Exact lookup** | Looks up the canonical key made by `IQuestionNormalizer.Canonicalize(question)` in the scope, compared with the normalizer's `KeyComparer` (ordinal, or ordinal ignore-case for `ExactMatchMode.NormalizedIgnoreCase`). No embedding needed. | Build the normalizer with `new QuestionNormalizerFactory().Create(settings.ExactMatch)` (`Semdis.Abstractions.Matching`) and compute the key with `IQuestionNormalizer.GetStorageKey(question)`, on write and on read. Two questions get equal storage keys exactly when the in-memory store would match them, so compare the key column with plain equality (`=`). Never use `lower()`, `citext` or a collation: they match questions the in-memory store does not. Keep the question as given in its own column, because a hit returns it, not the key. |
| **Replace on same key** | A second store with the same canonical key in the same scope replaces the entry, with its tags and time to live (`StoreStatus.Replaced`). | Use a unique index on (scope, storage key) and an upsert. Report `Replaced` versus `Stored`. |
| **Semantic lookup** | Returns the single best live entry in the scope whose cosine similarity is at least the threshold (inclusive). Threshold must be in (0, 1]; `FindSimilarAsync` takes it as `float?`, and `null` means `SimilarityThreshold`. Scores within 1e-5 of 1 count as 1. | Run a top-1 nearest-neighbour query filtered to the scope and to non-expired rows, then compare the cosine score against the threshold yourself. Report a score of at least `1 - 1e-5` as exactly `1`, as `CacheLookupResult.Similarity` promises. Throw `ArgumentOutOfRangeException` for a bad threshold. |
| **Several candidates** | `FindCandidatesAsync` returns up to `count` live entries at or above the threshold, best first, each once. | Optional. The default implementation returns the one entry of `FindSimilarAsync`. If you implement it, run the same query with a larger limit and make every check of the single lookup on every row, then return `true` from `FindsSeveralCandidates` in your kit class. `SemdisStoreBase` implements it. **A decorator should pass it on**, with its own checks on every result. |
| **Embedding checks** | `EmbeddingValidator` rejects wrong length, NaN, infinity and zero or subnormal norms with `ArgumentException`. The store keeps a unit-length copy; the query is not modified. | Call the public `EmbeddingValidator` (`Semdis.Abstractions.Embeddings`, `src/Semdis.Abstractions/Embeddings/EmbeddingValidator.cs`): `GetValidatedNorm` checks a vector and `CreateNormalizedCopy` returns the unit-length copy. Every store then rejects the same vectors with the same messages. |
| **TTL** | Entry TTL, else the store default. `null` or `Timeout.InfiniteTimeSpan` means never. Expired entries are never returned; they are removed lazily or by `CompactAsync`. | Never return an expired row. Use the database's native expiry if it has one, or an `expires_at` column filtered on read plus a cleanup in `CompactAsync`. |
| **Tags** | Up to 16 tags, each up to 128 characters (`AbstractionsConstants.Limits`). `RemoveByTagAsync(scope, tag)` deletes by exact tag and always bumps the scope version, even when nothing matched. | Index tags (join table, array column, set, or payload filter). Keep the "bump even if nothing matched" rule: a late write may still carry that tag. |
| **Scope version** | `GetScopeVersionAsync` returns a number that rises on `RemoveScopeAsync`, `RemoveByTagAsync` and a successful `RemoveAsync`. `TryStoreAsync` with `CacheEntryOptions.ExpectedScopeVersion` returns `RejectedStaleScope` if the number moved. | Keep a **durable, monotonic** counter per scope and do the compare-and-store atomically. See "Version tokens" below. |
| **Tenant removal** | `RemoveTenantAsync(tenantId)` removes the entries of every scope with that `TenantId` and changes the versions of all scopes of the tenant, also of a scope with no entries. | Optional (`StoreCapabilities.TenantRemoval`). The default implementation throws `NotSupportedException`. The scope fingerprint does not say whose it is, so keep `CacheScope.FingerprintOfTenant(scope.TenantId)` with each entry. A late write must be refused or never readable, also in a scope the store has not seen ([ADR 0032](../decisions/0032-erasing-a-tenant-refuses-first-and-deletes-after.md)). |
| **Ids** | The store assigns a v7 `Guid` per entry. The only remove on the contract is `RemoveAsync(scope, id)`. It removes the entry only if it belongs to that scope; otherwise it returns `false` and changes nothing, not even a version. (`InMemoryStore` also has a store-wide `Remove(Guid)` as its own admin method; it is not part of `ISemdisStore`.) The scope handle's `RemoveAsync(id)` calls it. | Generate `Guid.CreateVersion7(now)` with `now` from your clock (see "Time"): `CacheEntry.CreatedAt` reads it from the id. Filter the delete by scope and id together (for example `WHERE scope = @scope AND id = @id`), and bump the version only when a row was deleted. |
| **Size limits** | `ISizeEstimator`, `MaxEntryBytes`, `MaxBytes`, `MaxEntries`, `MaxTenantShare`, eviction. Too-large entries give `RejectedTooLarge` (`StoreAsync` throws `CacheEntryTooLargeException`). | Optional (`StoreCapabilities.SizeLimits`). If you do not report it, a startup check refuses a cache that sets `MaxEntries`, `MaxBytes` or `MaxTenantShare`, and the cache itself checks `MaxEntryBytes` before it calls you. |
| **Sources** | `CachedResponse.Sources` is kept and returned with the answer. | Optional (`StoreCapabilities.Sources`). Keep the text of `CachedResponse.SerializeSources()` in one field and rebuild the answer with `CachedResponse.TryRestore`; when that fails, report a miss. A replacing write must also replace or clear the field. `StoreSettings.KeepSources` says whether the cache can have any. |
| **Results** | `StoreAsync` returns a `CacheEntry`. `TryStoreAsync` returns a `StoreResult` with a `StoreStatus`. Lookups return `CacheLookupResult.ExactHit`, `SemanticHit` or `Miss`. | Same. Build results with `StoreResult.Stored`, `Replaced`, `RejectedTooLarge` and `RejectedStaleScope`, entries with the public `CacheEntry` constructor, and throw `CacheEntryTooLargeException(estimatedBytes, limitBytes)` from `StoreAsync`. See [Building results and entries](#building-results-and-entries). |
| **Counters** | `GetStatsAsync` returns a `StoreStats` (`EntryCount`, `EstimatedBytes`). The count includes expired-but-not-removed entries. | Approximate values are acceptable for a remote store. Document the cost. |
| **Cancellation** | Each async member checks its token first and returns a completed `ValueTask`. | Pass the token to your driver. Honour it before you start work, so a cancelled call changes nothing. The chat middleware cancels it when a stage deadline passes (see gap 6 below). |
| **Time** | Takes the time from the `TimeProvider` it was built with. | Take every timestamp (expiry, entry ids) from `StoreCreationContext.TimeProvider`, never from `DateTimeOffset.UtcNow`. The conformance kit moves a fake clock and checks expiry against it. |
| **Concurrency** | Per-partition reader-writer locks. Lookups allocate nothing. | Your store is called by many threads. Do not hold a lock across a network call that could stall readers. |

A database store may differ from `InMemoryStore` in five ways, and no other:

- **Text is kept exactly or refused.** A database that cannot hold a character (U+0000, an unpaired surrogate) throws and stores nothing. It never changes the text.
- **Removal counts and statistics may be approximate** when other calls run at the same time.
- **A database item limit** may give `RejectedTooLarge` (`StoreAsync` throws `CacheEntryTooLargeException`) from a store that does not report `SizeLimits`.
- **A versioned write is ordered at its version check.** In a store built on `SemdisStoreBase`, an invalidation that lands while the write is in flight and does not target the entry (another tag, another id) does not reject it. `InMemoryStore` and the PostgreSQL store reject such a write. A targeted entry is never readable in any store.
- **The status of writes that race on one question may be approximate.** Two of them may both report `Stored`, and one that was applied and then replaced at once by a newer one may report `RejectedStaleScope`.

## Several processes and concurrent misses

This holds for every database store on this page. [`ShareConcurrentMisses`](../components/hosting-and-di/README.md#sharing-concurrent-misses) shares a miss **inside one process only**. Processes that share a database do not wait for each other.

- **The cost.** When the same new question reaches several processes at the same moment, each of them embeds it and calls the factory. With sharing on, that is at most one extra factory call for each extra process, as long as no caller gives up early. The last write wins: it replaces the answers before it, and later lookups find that one.
- **Why it stays so.** Sharing across processes needs a lock or lease in every store, with a time limit for a process that dies while it holds one. That is too much for so small a gain ([ADR 0024](../decisions/0024-shared-misses-belong-to-all-their-callers.md)).
- **What would change it.** A user with several instances who reports the duplicate calls as a real cost. If that is you, open an issue with your numbers.

## PostgreSQL with pgvector

`Semdis.Storage.PostgreSql` (`src/Semdis.Storage.PostgreSql`) is the first database store. It references `Semdis.Abstractions` and Npgsql only, and reports `Baseline | Tags | TimeToLive | Sources | TenantRemoval`. It passes the conformance kit against a real PostgreSQL with pgvector (`tests/Semdis.Storage.PostgreSql.Tests`; the ten skipped kit tests are the two size-limit tests, the three refusal tests for capabilities it has, the four tests for stores built on `SemdisStoreBase`, and the second-instance test, which its kit class does not turn on). It implements `ISemdisStore` directly, with its own transaction design, not `SemdisStoreBase`. It needs **pgvector 0.8 or later**: the first call fails with a clear `InvalidOperationException` on an older version. Only the optional HNSW index relies on it (for iterative index scans), but the check always applies, so turning that index on never needs an upgrade.

### Register it

Without dependency injection, give the factory an `NpgsqlDataSource`:

```csharp
await using NpgsqlDataSource dataSource = NpgsqlDataSource.Create("Host=db;Database=app;Username=app;Password=...");
ISemdisCache cache = SemdisCache.Create("orders", b => b
    .Configure(o => o.SimilarityThreshold = 0.9f)
    .UseEmbeddingGenerator(generator)
    .UseStore(new PgVectorStoreFactory(dataSource)));
```

With dependency injection, register the data source (and, optionally, a `PgVectorStoreOptions`) and select the factory type; the container builds the factory with them:

```csharp
services.AddSingleton(NpgsqlDataSource.Create(connectionString));
services.AddSingleton(new PgVectorStoreOptions { Schema = "semdis" });   // optional
services.AddSemdis().AddCache("orders", c => c.UseStore<PgVectorStoreFactory>());
```

The factory never disposes the data source. One factory serves every cache that selects it, and each cache gets its own tables, named from the cache name. A cache name must be 1 to 42 ASCII letters, digits, `_` or `-` (a schema name 1 to 63), because PostgreSQL silently cuts longer names; anything else is refused with an `ArgumentException` when the cache is built. Names are quoted, so they are case-sensitive, and never concatenated without that check; every value is a parameter. The data source needs no extra setup: vectors are sent as `real[]` and cast to `vector` in SQL, so the pgvector .NET plug-in (`UseVector()`) is not needed.

`PgVectorStoreOptions` has three settings: `Schema` (default `public`), `CreateSchema` (default `true`) and `UseHnswIndex` (default `false`, see [exact search and the optional HNSW index](#exact-search-and-the-optional-hnsw-index)). On its first call each store reads the catalog, without taking locks, and checks that both tables exist as tables, that every index below exists and is valid (the HNSW index only with `UseHnswIndex`), that pgvector is 0.8 or later and that the vector length matches. Only when something is missing, and `CreateSchema` is on, does it run the DDL below (under an advisory lock, so several processes can start together) and check again. So once the schema exists, no DDL runs and nothing queues behind live writes. The one exception is a table of an earlier version, which gets two columns in the background; see [removing a tenant](#removing-a-tenant).

**Privileges.** To create the schema (`CreateSchema = true` and something missing) the role needs to create the extension (or have it installed already), `CREATE` on the database if the schema is new, and `CREATE` on the schema. It also needs `USAGE` on the language `plpgsql`, which every role has unless an administrator revoked it. Once everything exists, with either setting, the role needs only `USAGE` on the schema and `SELECT, INSERT, UPDATE, DELETE` on the two tables; the store then only reads the catalog. A table of an earlier version also needs its owner once, for [two new columns](#removing-a-tenant). Without those rights to create, run the DDL yourself (or let a deploy step run the store once with an owner role) and keep `CreateSchema` as it is, or set it to `false` to make a missing piece fail instead of being created.

### The tables

For a cache named `orders` in schema `public` with a 1536-dimension embedder:

```sql
CREATE EXTENSION IF NOT EXISTS vector;   -- 0.8 or later
CREATE TABLE IF NOT EXISTS "public"."semdis_orders" (
    id uuid NOT NULL,                    -- Guid v7 from the store's clock
    scope text STORAGE MAIN NOT NULL,    -- CacheScope.Fingerprint
    key_hash bytea NOT NULL,             -- SHA-256 of the exact-match mode and the question's storage key
    question text NOT NULL,              -- as given
    response text NOT NULL,
    embedding vector(1536) STORAGE MAIN NOT NULL,   -- unit length
    tags text[] NOT NULL,                -- validated, de-duplicated
    expires_at timestamptz,              -- NULL never expires
    created_at timestamptz NOT NULL,
    sources text,                        -- the entry id, a colon and the sources of the answer; NULL without any
    tenant text,                         -- CacheScope.FingerprintOfTenant; NULL when an earlier version wrote the row
    usage text,                          -- the entry id, a colon and the token usage of the answer; NULL without any
    CONSTRAINT "semdis_orders$pkey" PRIMARY KEY (id),
    CONSTRAINT "semdis_orders$key" UNIQUE (scope, key_hash));
CREATE INDEX IF NOT EXISTS "semdis_orders$tags" ON "public"."semdis_orders" USING gin (tags);
CREATE INDEX IF NOT EXISTS "semdis_orders$expiry" ON "public"."semdis_orders" (expires_at) WHERE expires_at IS NOT NULL;
CREATE TABLE IF NOT EXISTS "public"."semdis_orders$versions" (
    scope text NOT NULL,
    version bigint NOT NULL,
    CONSTRAINT "semdis_orders$versions_pkey" PRIMARY KEY (scope));

-- Only with UseHnswIndex = true:
CREATE INDEX IF NOT EXISTS "semdis_orders$hnsw" ON "public"."semdis_orders" USING hnsw (embedding vector_ip_ops);
```

`STORAGE MAIN` inside `CREATE TABLE` needs PostgreSQL 16 or later. On an older server leave both out and, on the new table only, run the `ALTER TABLE` from [storage of the vectors](#storage-of-the-vectors). The store itself creates the same table on every version.

Every name but the entries table ends in a suffix that starts with `$`, a character a cache name cannot contain, so the names of two caches never meet (caches `foo` and `foo_hnsw`, or `x` and `x_versions`, coexist with all their objects).
If the table exists with another vector length (the embedder changed), the first call fails with an `InvalidOperationException` that names both lengths; the store never migrates data. Use a new cache name, or drop both tables.

**`GetOrCreateAsync` does not throw this error.** It calls your factory every time and caches nothing. The same holds for a missing table and for a pgvector that is too old. Set `OnCacheFailure` to see the message, or `ThrowOnCacheFailure` to get the exception ([when the cache fails](../components/hosting-and-di/README.md#when-the-cache-fails)).

### Sources of answers

A table made by an earlier version has no `sources` column. A cache that saves no sources uses it unchanged. When a cache first saves sources ([`Sources:Save`](../components/configuration/README.md#semdissourceoptions-sources)), the store adds the column; with `CreateSchema = false` the first call fails with the statement to run:

```sql
ALTER TABLE "public"."semdis_orders" ADD COLUMN IF NOT EXISTS sources text;
```

- It changes only the catalog, but it needs the owner of the table and an exclusive lock for a moment. The store waits at most 5 seconds for it, and as long for another instance that is adding it. Then the call fails, and the next call tries again.
- **`GetOrCreateAsync` does not throw these errors either.** Set `OnCacheFailure` to see the statement to run.
- **Upgrade every instance before you set `Sources:Save`.** An earlier version works with the new column, but it cannot read an entry with more than 16 tags (its own and one for each document), and takes a list without an answer for an empty answer. When one of them replaces an answer it leaves the column, so the store keeps the entry's id with the sources and ignores sources of another entry.
- **An instance that is already running when another one adds the column** goes on without it until it restarts. It returns answers without sources, does not take a list for an answer, and leaves the old sources in the row of an answer it replaces, where they are ignored.
- On an Apple M4 Max with a local PostgreSQL 18 and 2,000 entries of 384 dimensions in one scope, sources of 2 KB did not change the lookup times (0.3 ms exact, 0.8 ms semantic). Sources of 64 KB, the default limit, made them 0.5 and 1.2 ms, and a write 2 ms instead of about 1.

### Removing a tenant

`RemoveTenantAsync` needs the column `tenant`. A table made by an earlier version has neither that one nor `usage`, which holds the [token usage](../components/abstractions/README.md#what-an-answer-cost-and-when-it-was-stored) of an answer. With `CreateSchema` on, the store adds both in the background after its first call. You can also run the statement yourself:

```sql
ALTER TABLE "public"."semdis_orders" ADD COLUMN IF NOT EXISTS tenant text, ADD COLUMN IF NOT EXISTS usage text;
```

- **No request waits for it.** The statement changes only the catalog, but it needs the owner of the table and an exclusive lock for a moment. The store waits a millisecond for that lock, and tries again for about 5 seconds. When something holds the table for longer, such as a dump, it tries again after a minute. A role that is not the owner tries once. Until the columns are there, lookups and writes work as before, without usage.
- **Columns that somebody else adds are noticed** within about a minute of use, with either setting of `CreateSchema`. No restart is needed.
- **While they are missing, `RemoveTenantAsync` tries at once to add them.** If it cannot, it throws an `InvalidOperationException` with the statement, and nothing is removed.
- **It deletes every row without a tenant, whoever it belongs to.** Those are the rows from before the upgrade, and nobody can say whose they are. So the first call after an upgrade clears them for all tenants.
- **Upgrade every instance first.** An instance of an earlier version does not know about the removal, and can still store an answer of the tenant afterwards. It also writes rows without a tenant. Call `RemoveTenantAsync` again when the last old one has stopped.
- **It goes through the whole table**, 1,000 rows at a time, without an index on `tenant`. Writers of the tenant wait only for its first short step. When it returns, every entry from before the call is gone. When it throws, a part is gone and the rest can still be read: call it again.

### Storage of the vectors

PostgreSQL moves large values out of the row (TOAST) once a row passes about 2 kB, and pgvector's default lets it move the vector first. An exact search then does extra reads for every entry in the scope. So the store sets `embedding` and `scope` to `MAIN` storage on the tables it creates, which keeps both in the row while they fit a page. The question and the answer move out instead, and only the winning row's are read. `scope` needs the setting too: with the vector alone, PostgreSQL makes room by moving the scope out, and a search that scans the table reads the scope of every row. A vector too wide for a page (above about 2,000 dimensions) still moves out, so those tables gain little.

What it costs, measured with 1,280-character answers:

- **Exact lookups** are about as fast while the table fits in memory. When it does not, the answer is an extra read: 0.05 ms became 0.11 ms on a fast disk, and 0.07 ms became 0.6 ms on a disk limited to 3,000 reads per second (1,536 dimensions).
- **Bulk inserts** take about 45% longer at 1,536 dimensions. Single stores changed by about 0.02 ms or less.
- **`EntryCount`** is about four times slower after many writes that vacuum has not processed yet (2.6 ms became 11 ms on 8,000 rows of 1,536 dimensions). On a vacuumed table that is in memory it is unchanged.
- **Disk space** can grow where only one row fits a page: by about 37% at 1,024 dimensions, and hardly at all at 384 or 1,536.

**Tables made by an older version keep their storage.** They work as before, only slower. The store never changes them, because the statement takes an exclusive lock. To change one, run this in a quiet moment; the lock is short, but it waits for running statements and blocks new ones while it waits:

```sql
ALTER TABLE "public"."semdis_orders" ALTER COLUMN embedding SET STORAGE MAIN, ALTER COLUMN scope SET STORAGE MAIN;
```

It applies to rows written from then on. An old row moves only when its vector is written again, for example when the store replaces the entry. A time to live alone changes nothing: an expired row keeps its old storage until it is replaced, or until `CompactAsync` deletes it. To move all rows at once, also run `VACUUM FULL "public"."semdis_orders"`. That rewrites the table, blocks every read and write until it is done, and needs free disk space for a second copy. A plain `VACUUM` and `UPDATE ... SET embedding = embedding` do **not** move the vectors.

### How it maps the contract

- **Exact lookup** reads by `(scope, key_hash)`. The key is `IQuestionNormalizer.GetStorageKey` for the cache's `ExactMatch` mode, hashed in .NET (SHA-256 of the UTF-16 code units of `<mode number>:<storage key>`), so a question of any length fits the unique index and the database never folds case or collates. The mode is part of the key, so after a change of `ExactMatch` old entries no longer match exactly (they still match semantically). Rows that older versions wrote for text on several lines were keyed with the lines joined into one, so an exact hit on a row whose question has a line break is checked against that question's key ([ADR 0019](../decisions/0019-multi-line-text-keeps-its-layout.md)).
- **Store** is one `INSERT ... ON CONFLICT (scope, key_hash) DO UPDATE`, which reports `Stored` for a new row and `Replaced` for an existing one.
- **Semantic lookup** stores and queries unit-length vectors (`EmbeddingValidator.CreateNormalizedCopy`), so the inner product (`<#>`) is the cosine similarity and is computed the same way as the in-memory dot product. It takes the top row of the scope among live rows, then checks the threshold in .NET on the score it read. By default it compares every live row of the scope, so it is exact.
- **Expiry** is computed in .NET from `StoreCreationContext.TimeProvider` (a huge time to live is clamped to the end of the calendar) and truncated to microseconds, the precision PostgreSQL keeps, so an entry can expire up to one microsecond early. Every read and delete compares `expires_at` with a `now` parameter from the same clock, never SQL `now()`. So the clock is each application instance's own: instances whose clocks disagree by a second disagree by a second about what has expired. Keep their clocks synchronised (NTP).
- **Versions** live in the versions table. A scope with no row has version 0; the first invalidation makes it 1. The version that a caller gets is that of the scope plus that of its tenant, which has a row once it was removed. Rows are never deleted by the store, so a version never goes backwards, across restarts and across processes. A versioned write creates its scope's row too, so the table keeps one small row for every scope ever written, and every new knowledge revision, tenant or embedding model is a new scope. With a chat [question selector](../components/chat-middleware/README.md#context-in-the-user-message-select-the-question), so is every distinct context around a question. A time to live removes entries, never version rows. To prune it, delete only rows of scopes that will never be written again (for example old knowledge revisions you retired) and only after no request that started before the retirement can still be running, because a deleted row reads as version 0 again: `DELETE FROM "public"."semdis_orders$versions" v WHERE v.scope NOT LIKE 't1:%' AND NOT EXISTS (SELECT 1 FROM "public"."semdis_orders" e WHERE e.scope = v.scope)` is safe only under those two conditions. A row whose name starts with `t1:` belongs to a tenant that was removed, and its version counts for every scope of that tenant, so keep it.
- **Stats**: `EntryCount` is an exact `count(*)` of the cache's table, expired rows included, so it scans the table; `EstimatedBytes` is `pg_total_relation_size` of the table (rows, indexes and TOAST data, dead rows included).
- **Errors** from the database (a lost connection, a missing privilege, a cancelled command) surface as the exceptions Npgsql throws, never as a miss.

### How the compare-and-store stays race-free

A late write (`TryStoreAsync` with `ExpectedScopeVersion`) checks and stores in one statement: a CTE upserts the scope's version row (`INSERT ... ON CONFLICT (scope) DO UPDATE SET version = version`), which takes a row lock held to the end of the transaction and returns the current version, and the entry insert runs only if that version equals the expected one. Every invalidation is one batch, two statements in one implicit transaction: the first locks the same row (and raises the version, except for `RemoveAsync(scope, id)`, which raises it only when its delete removed a row), the second deletes. Under PostgreSQL's default `READ COMMITTED`, the delete takes its snapshot after the lock is held, so it sees every write that held the lock before it; a write that waits for the lock reads the new version and is rejected. Deleting in the same statement as the bump would not be safe: that statement's snapshot is taken before it waits for the lock, so a write committed in between would survive. `tests/Semdis.Storage.PostgreSql.Tests` races 24 writers against invalidations on separate connections, and fails with that single-statement version.

The removal of a tenant cannot lock the version row of every scope, because it does not know them. So a late write first takes an advisory lock for its tenant in shared mode, in a statement before the one above, and the check adds the version of the tenant. The removal takes the same lock alone, and raises that version in the next statement. So it waits for the writes that hold the lock and sees their rows, and a write that comes later reads the new version. Writers do not wait for each other. The rows are deleted after that transaction. The tests race 24 writers against that too, and fail without the shared lock.

### Exact search and the optional HNSW index

**By default a semantic lookup is exact within its scope.** PostgreSQL finds the scope's rows, normally through the unique index on `(scope, key_hash)`, compares all of them and returns the nearest. A stored match above the threshold is always found, whatever other scopes hold. The lookup's time grows with the size of the scope, not of the table:

| Rows in the scope | 384 dimensions, median | 1,536 dimensions, median | Older tables, 384 | Older tables, 1,536 |
|---|---|---|---|---|
| 1,000 | 0.3 ms | 0.6 ms | 1.0 ms | 1.6 ms |
| 10,000 | 2.4 ms | 9 ms | 11 ms | 18 ms |
| 50,000 | 18 ms | 50 ms | 62 ms | 158 ms |

"Older tables" have pgvector's default storage, as tables made by `0.1.0-preview.4` and earlier do; see [storage of the vectors](#storage-of-the-vectors). These are rough numbers from one laptop (Apple M4 Max, PostgreSQL 18 with pgvector 1.0.0 in Docker with default settings), so measure your own. The lookup's SQL ran directly in the database, one lookup at a time, with the data in memory, one scope per table, random vectors and 1,280-character answers. Each number is the median of five rounds.

The chat middleware gives a semantic lookup 50 ms by default (`SemdisChatTimeouts.SemanticLookup`) and treats a slower one as a timeout, so the answer comes from the model. In the measurements above, 1,536 dimensions reach that limit at roughly 50,000 rows; 384 dimensions stay well below it there. A slower server, or data that is not in memory, reaches it much sooner. For larger scopes raise the timeout, use narrower scopes or shorter entry lifetimes, or consider the index below.

**`UseHnswIndex = true`** creates pgvector's HNSW index and lets lookups use it. It is meant for very large single scopes, where comparing every row is too slow. Know what you give up:

- **It can miss a stored match.** The index covers all scopes, and PostgreSQL filters by scope while it walks the index from the nearest row outwards. Rows of other scopes that are nearer to the question get in the way, and the walk can end before it reaches your scope. The worst case is the same question asked in many scopes, which gives identical vectors: with 1,000 other scopes holding the same question, 30 of 30 lookups for a match stored in a scope of 1,000 to 50,000 rows (384 dimensions) came back empty, and the exact search found all 30. Raising `hnsw.ef_search` and `hnsw.max_scan_tuples` did not fix it. Do not turn it on when you have many scopes that ask similar questions, for example one scope per user.
- **It never returns a wrong answer** or a row of another scope: the scope is always in the `WHERE` clause and the threshold is checked on the returned score.
- **It slows every write**, because each one also updates the index. If the table already has rows, build the index yourself before you turn the option on, with the DDL above and `CREATE INDEX CONCURRENTLY`; otherwise the first call builds it, which blocks writes and can run into the command timeout. See the pgvector documentation for `maintenance_work_mem`, `m` and `ef_construction`.
- PostgreSQL still chooses per lookup between the index and the exact scan. For index walks the store turns on pgvector's iterative scans (`hnsw.iterative_scan = strict_order`), for that transaction only, never for the pooled session.
- Above 2,000 dimensions pgvector cannot index a `vector` column, so the option does nothing and lookups stay exact.

**Tables made by `0.1.0-preview.2` have the HNSW index already.** They keep working and, with the default options, give exact results: the lookup is written so that PostgreSQL cannot use the index for it. The store never drops the index, but it still slows writes and takes disk space. If you do not turn `UseHnswIndex` on, drop it once no process runs preview.2 any more (preview.2 needs the index and would create it again, or fail without `CreateSchema`):

```sql
DROP INDEX CONCURRENTLY IF EXISTS "public"."semdis_orders$hnsw";
```

### Operational notes

- **Expiry cleanup.** Expired rows are never returned, but they stay on disk until `CompactAsync` deletes them. Turn on [`AddSweeper()`](../components/hosting-and-di/README.md#removing-expired-entries-on-a-timer), or call it on a schedule of your own, not on the request path. It deletes in batches of 1,000 rows in id order and skips rows another session holds (`FOR UPDATE SKIP LOCKED`), so several instances can compact at once and compaction never deadlocks with an invalidation; it checks cancellation between batches.
- **Connection pooling.** Every operation borrows a connection from the data source for one round trip (one statement, or one batch in an implicit transaction) and returns it; nothing is held across awaits. Size `Maximum Pool Size` for your concurrency. Versioned writes and invalidations of the same scope queue on that scope's version row, which is held only for one short statement.
- **Cancellation** is passed to Npgsql, which cancels a running command on the server.

### Not supported

- **Sharing a miss with other processes**: see [several processes and concurrent misses](#several-processes-and-concurrent-misses).
- **Size limits** (`MaxEntries`, `MaxBytes`) and the in-memory **component overrides**: the startup check refuses a cache that sets them. Use time to live and `AddSweeper()` instead.
- **Text PostgreSQL cannot store**: a question, answer or tag with U+0000 fails with a `PostgresException`, and one with an unpaired surrogate fails with Npgsql's `EncoderFallbackException`. Nothing is stored, and nothing is stored changed.
- **Schema migration**: a changed vector length fails clearly, it is not migrated. There is no table partitioning.

## The stores built on SemdisStoreBase

Six stores derive from [`SemdisStoreBase`](#write-a-provider-on-semdisstorebase). Each is its own package, `Semdis.Storage.<Db>`, that references `Semdis.Abstractions` and the database's driver only. They have this in common:

- The factory reports `Baseline | Tags | TimeToLive | Sources | TenantRemoval`: no size limits and no in-memory component overrides. It never disposes the client you give it.
- Their public types are `[Experimental("SEMDIS001")]`, like the base class, so add `<NoWarn>$(NoWarn);SEMDIS001</NoWarn>` to your project.
- A semantic lookup is **exact** within its scope. No store uses an approximate index.
- Expiry is decided with the cache's clock, never with the database's own time to live. Expired and invalidated entries that are still stored are deleted by `CompactAsync`; call it on a schedule. `GetStatsAsync` counts them too and reports a size of 0.
- An exact hit reads the database twice (the record, then the states of the scope and of the tenant, both at once), an exact miss once. A semantic lookup searches, and reads the states only when an entry matches. A write and a read of the scope version also read both states at once. The chat middleware's `Timeouts.ExactLookup` (25 ms) also covers its read of the scope version, so a database over a network usually needs a longer one.
- `RemoveTenantAsync` hides every entry of the tenant with one write, then lists the whole cache, as compaction does, and deletes them. When it is cut short, nothing of the tenant can be read; a second call or `CompactAsync` deletes the rest. The state of a tenant that was removed is never deleted.
- **Never restore the data of a cache to an older point in time while it is in use**, and never delete a scope state. A state that goes back can make removed answers readable again.
- Concurrent misses are shared [inside one process only](#several-processes-and-concurrent-misses).
- The cancellation token goes to the driver where the driver takes one.
- Each is tested against one container or emulator (SQLite against a file). Managed cloud services, clusters, failover and power loss were not tried.

Register any of them like the PostgreSQL store, with a factory:

```csharp
ISemdisCache cache = SemdisCache.Create("orders", b => b
    .Configure(o => o.SimilarityThreshold = 0.9f)
    .UseEmbeddingGenerator(generator)
    .UseStore(factory));   // one of the factories below
```

With dependency injection, register the client (and, if you want other settings, the options object), then select the factory type, for example `c.UseStore<CosmosDbStoreFactory>()`. The SQLite factory takes a connection string, so pass it the instance.

### Azure Cosmos DB

`Semdis.Storage.CosmosDb` (`src/Semdis.Storage.CosmosDb`), on `Microsoft.Azure.Cosmos`. Not AOT compatible.

```csharp
using Microsoft.Azure.Cosmos;
using Semdis.Storage.CosmosDb;

var client = new CosmosClient(connectionString);   // one for the application; you dispose it
var factory = new CosmosDbStoreFactory(client);
```

**Needs.**

- An account with **one write region**, and **strong consistency**, or bounded staleness with one region. The client must not ask for a weaker level. The store checks this on first use and throws otherwise. The default account level, session, is refused.
- `CosmosDbStoreOptions.AllowWeakConsistency` accepts a weaker level. An invalidated answer can then be served for a while, and a removal by id can miss a new entry. It does not allow several write regions.
- A database without shared throughput, which vector search does not support.
- Other options: `DatabaseId` (`semdis`), `ContainerPrefix` (`semdis_`) and `CreateIfNotExists` (`true`). Each cache has its own container, partitioned by `/pk` (the scope), with a float32 cosine vector policy on `/embedding`, no vector index and no default time to live.

**Cost.** A semantic lookup runs one query in one partition that compares every entry of the scope, so request units grow with the scope, and reads the scope's state when an entry matches. A write reads the state and creates the item; replacing one takes a second request. Statistics and compaction query every partition. Request units and latency were not measured on Azure. The store creates a container without a throughput setting, so create it yourself to choose one.

**Limits.** An item, so an entry with its vector, is at most 2 MB. A scope is one logical partition, at most 20 GB. At most 4096 dimensions. A cache name, database id or container prefix may not hold `/`, `\`, `?`, `#`, `%`, control characters or unpaired surrogates. In one database no `ContainerPrefix` may be the start of another, or two caches can share a container: the prefix and the cache name are joined with nothing between them.

Tested on the vNext emulator only, which does not report a container's vector policy.

### DynamoDB

`Semdis.Storage.DynamoDb` (`src/Semdis.Storage.DynamoDb`), on `AWSSDK.DynamoDBv2`. For **small scopes**.

```csharp
using Amazon.DynamoDBv2;
using Semdis.Storage.DynamoDb;

var client = new AmazonDynamoDBClient();   // you dispose it
var factory = new DynamoDbStoreFactory(client);
```

**Needs.**

- One table for every cache, with the string keys `pk` and `sk`. Options: `TableName` (`semdis`) and `CreateTable` (`true`, on-demand capacity).
- The permissions `dynamodb:DescribeTable`, `GetItem`, `PutItem`, `DeleteItem`, `Query` and `Scan`, and `CreateTable` when the store creates the table.
- One writing Region. A global table with multi-Region eventual consistency is refused unless `AllowEventuallyConsistentReplicas` is set; set it only when one Region does all reads and writes. It is checked on first use only.
- No time to live attribute on the table, no DAX or other cache in front of it, and no point-in-time restore while the caches are in use.
- The first operation waits up to about five minutes for a table that is not ready.

**Cost.** The store does not use DynamoDB's vector index, which is approximate and eventually consistent. A semantic lookup reads **the whole scope** and scores it in the application. With 1,000 entries of 1,536 dimensions and short answers, one lookup read about 1,700 read units and took about 100 ms against DynamoDB local. That is over the chat middleware's default `Timeouts.SemanticLookup` (50 ms), so raise it, or keep scopes to about a hundred entries. Removal by id, tag or scope reads the whole scope; statistics and compaction scan the whole table; a write reads the item it replaces first.

**Limits.** An entry must fit in one item of 400 KB. One partition, which is one scope, serves 3,000 read units a second (AWS's figure, not measured), unless DynamoDB splits it.

Tested against DynamoDB local only. One rare case is left: if the AWS SDK sends a write again after its reply was lost, and in between a newer record was written **and** deleted, the old record is written back. Removing its scope, or the newer entry's id, still hides it; a removal by a tag that only the newer entry had does not.

### Qdrant

`Semdis.Storage.Qdrant` (`src/Semdis.Storage.Qdrant`), on `Qdrant.Client`. The store holds its version counter in Qdrant itself; no second system is needed.

```csharp
using Qdrant.Client;
using Semdis.Storage.Qdrant;

var client = new QdrantClient(new Uri("http://localhost:6334"));   // the gRPC port; you dispose it
var factory = new QdrantStoreFactory(client);
```

**Needs.**

- **Qdrant 1.16 or later** (conditional writes). An older server is refused.
- Each cache has the collections `<prefix><cache>` and `<prefix><cache>$state`. Options: `CollectionPrefix` (`semdis_`) and `CreateCollections` (`true`). No prefix on a server may be the start of another, or two caches can meet.
- Strict mode, where it is on, must allow exact search, a query limit of at least 256 and at least 200 filter conditions.
- **One replica of each collection.** A replication factor above 1, or a shard copied to a second node, is refused on first use, because while replicas disagree Qdrant leaves a point out of a majority read, and a scope state that is left out looks like one that was never written: a removed answer can then be read. `QdrantStoreOptions.AllowReplication` accepts that risk. The store then raises each collection's write consistency factor to its replication factor, so a write fails when too few replicas are up; with `CreateCollections = false` a lower factor is refused.

**Cost.** A lookup searches the scope with `exact=true`, so it grows with the scope. A write reads the scope's state, reads the point it replaces, upserts and reads back.

**Limits.** A cache name holds ASCII letters, digits, `_` and `-`, and with the prefix at most 249 characters. Use names that differ in more than case. An entry must fit in one gRPC reply: over about 4 MB it can be stored but not read, unless you raise the client's receive limit.

**Your own collections as sources.** `QdrantSourceMapper` turns points of a collection of yours into the sources of an answer, for a cache in any store: see [the guide](../guides/source-caching.md#documents-you-search-for-yourself).

Tested on one node of Qdrant 1.20.0. **A cluster was not tested: do not rely on invalidation there without testing it.**

### Redis 8

`Semdis.Storage.Redis` (`src/Semdis.Storage.Redis`), on `StackExchange.Redis`, with the vector sets of Redis 8 and Lua scripts.

```csharp
using Semdis.Storage.Redis;
using StackExchange.Redis;

ConfigurationOptions configuration = ConfigurationOptions.Parse("localhost:6379");
configuration.AllowAdmin = true;   // the store reads the server's durability settings
ConnectionMultiplexer connection = await ConnectionMultiplexer.ConnectAsync(configuration);
var factory = new RedisStoreFactory(connection);
```

**Needs.**

- **Redis 8 or later** with vector sets (`VADD`). Servers without them are refused. Vector sets were introduced as beta.
- A server that keeps what it acknowledged: `appendonly yes`, `appendfsync always`, `no-appendfsync-on-rewrite no`, no `allkeys-*` eviction and **no replicas**. **The default Redis configuration is refused.** `RedisStoreOptions.AllowDataLoss` accepts such a server; a removed answer can then come back after a crash or a failover.
- `allowAdmin=true` and the right to run `CONFIG GET` and `INFO`, unless `AllowDataLoss` is set. The settings are read once. An ACL user's commands are listed in the XML documentation of `RedisStore`.
- `aof-use-rdb-preamble yes` (the default), or Redis cannot rewrite its append-only file once a vector set exists. The store does not check it.
- Options: `KeyPrefix` (`semdis`) and `AllowDataLoss` (`false`). All keys of a scope share one hash tag.

**Cost.** A semantic lookup scores every vector of the scope inside the server, which blocks the server for that time. Every acknowledged write waits for the disk. A full server (`noeviction`) refuses new entries but still invalidates and removes.

**Limits.** At most 65536 dimensions. A cache name may not hold `{`, `}` or `:`. The state of a scope is never removed. Replication is asynchronous, so **a failover can lose an acknowledged invalidation**. That is why replicas are refused by default. The store sees only a replica that is connected at its first use, so do not promote one that was disconnected then or added later.

Tested on a single server and a one-node cluster. Several nodes, Sentinel and managed Redis were not tried.

### MongoDB

`Semdis.Storage.MongoDb` (`src/Semdis.Storage.MongoDb`), on `MongoDB.Driver`. Not AOT compatible.

```csharp
using MongoDB.Driver;
using Semdis.Storage.MongoDb;

IMongoDatabase database = new MongoClient("mongodb://localhost:27017").GetDatabase("app");
var factory = new MongoDbStoreFactory(database);
```

**Needs.**

- A standalone server, a replica set or a sharded cluster, where the two collections stay **unsharded** (the store creates them so). No replica set, transactions or vector search index are required.
- Each cache has the collections `semdis_records_<cache>` and `semdis_state_<cache>`. The store has no options.
- Rights to find, insert, update and remove in them, to list collections and indexes, to run `collStats` and to create an index. The `readWrite` role has them all.
- Not the `local` database, and no capped or sharded collection, time to live index or extra unique index on the two collections. This is checked on first use.

**Cost.** The store writes with majority, journaled write concern, whatever the client is set to, and reads from the primary. On a replica set or a sharded cluster it reads scope states, and lists records for removal and compaction, with **linearizable** read concern, so a replaced primary cannot answer from old data; each such read costs a round trip to a majority, and fails when no majority answers in time (10 seconds for a state, 60 for a listing). A semantic lookup reads every record of the scope and scores it in the application, so it suits small scopes.

**Limits.** A document is at most 16 MB. A cache name may not hold `$`, a null character or `.system.`, and the namespace is at most 235 bytes. The kind of server is asked once, so restart the application after turning a standalone into a replica set. MongoDB promises linearizability for reads of one document, which a state read is; for listings the store relies on the server's check that it is still the primary. Lookups read the entries themselves with majority read concern, so while a primary is being replaced a lookup can return an answer that was **just replaced**, never one that was removed.

Tested on a standalone server and a single-node replica set of MongoDB 8. A network partition of a three-node replica set was checked once by hand. A sharded cluster was tried with one shard only.

### SQLite

`Semdis.Storage.Sqlite` (`src/Semdis.Storage.Sqlite`), on `Microsoft.Data.Sqlite`. Durable storage with no server, for **one host**.

```csharp
using Semdis.Storage.Sqlite;

var factory = new SqliteStoreFactory("Data Source=semdis.db");
```

**Needs.** A database file on a local disk; several processes of one host can share it. A network share does not work, and an in-memory or temporary database is refused. There are no options; each cache has two tables. The store commits with write-ahead logging, `synchronous=FULL` and `fullfsync=ON`.

**Cost.** A semantic lookup reads every entry of its scope and scores it, so it is exact and grows with the scope. Only one write runs at a time in the whole file. On macOS a commit takes milliseconds because of `fullfsync`.

**Limits.** The driver is synchronous: a call runs on the calling thread, and a wait for a lock does not observe cancellation. It lasts up to the connection string's `Default Timeout`, 30 seconds when it is not set, and then throws `SqliteException`. Writers are not served in turn, so **a burst of many writes can fail** and change nothing; with a wait of 5 seconds it happened with 50 or more concurrent writers on the test Mac, and with 16 on a Windows CI machine, where commits are slower. Raise `Default Timeout` for larger bursts, or lower it if a request must not wait that long. Removals take the same lock. An entry is at most 1,000,000,000 bytes.

## How each database meets the contract

| Database | Scope state compare-and-swap | Record write that never replaces a newer one | Semantic search | Item limit |
|---|---|---|---|---|
| PostgreSQL | A version row locked in a transaction | One upsert (its own design, see above) | SQL over the scope; optional HNSW | None checked by the store |
| Cosmos DB | Create, then a batch with a filtered patch and a replace | Create, then a batch conditional on the stored version | `ORDER BY VectorDistance` in one partition | 2 MB |
| DynamoDB | Conditional `PutItem` | `PutItem` conditional on the item read before it | The base's: read the scope, score in .NET | 400 KB |
| Qdrant | Upsert with an update filter, then read back | Upsert with an update filter, then read back | Exact query with a scope filter | None checked by the store |
| Redis 8 | Lua script | Lua script, with `VADD` | `VSIM ... TRUTH` with a filter | None checked by the store |
| MongoDB | Insert, or replace filtered on the version | Upsert filtered on the version | The base's | 16 MB |
| SQLite | `INSERT OR IGNORE`, or `UPDATE` filtered on the version | Upsert with a `WHERE` on the version | The base's | 1,000,000,000 bytes |

## Write a provider on SemdisStoreBase

`SemdisStoreBase` (`src/Semdis.Abstractions/Stores/SemdisStoreBase.cs`, experimental) implements the whole of `ISemdisStore`. You write how one database reads and writes two kinds of value:

- `StoreScopeState`: one for each scope, and one for each tenant that was removed, holding a version and text that only the base reads. It says what has been invalidated. The state of a tenant comes with the tenant's fingerprint in place of the scope's; treat both as the same opaque text.
- `StoreRecord`: one entry, at most one for each pair of scope and key, stamped with the scope version its writer read. `Sources` is an opaque text that may be `null`: keep it unchanged, and let a write without sources clear the old ones. `Tenant` and `Details` are two more texts like it, but a listing without content must return them too.

An invalidation is one write of the state, so it is atomic and survives a crash. Every read checks records against the state, and the hidden ones are deleted afterwards. No transactions are needed. The base does validation, exact-match keys, expiry, ids, scoring, the threshold, late-write rejection, removal and compaction. [ADR 0021](../decisions/0021-store-base-and-scope-ledger.md) says why it works.

The XML documentation of these members is the contract; read it before you write one.

| Member | What your database must do |
|---|---|
| `ReadStateAsync` | Return the scope's state, **linearizably**: it sees every state write that completed before it began. `null` when there is none. |
| `TryWriteStateAsync` | Write the state atomically, only if the stored version is `state.Version - 1` (none counts as 0). Return `true` only if it was written. |
| `ReadRecordAsync` | Return one record by scope and key, or `null`. |
| `WriteRecordAsync` | Upsert atomically, unless the stored record has a greater `ScopeVersion`; then change nothing and return `Superseded`. |
| `DeleteRecordsAsync` | Delete each record only if the stored one still has its `EntryId`. |
| `ListRecordsAsync` | Return every record of a scope, or of the cache when the scope is `null`: every page, each once, strongly consistent. |
| `KeepsTenants` (virtual) | Return `true` when you keep `Tenant` and `Details`, and report `TenantRemoval` from the factory. The default is `false`: then a tenant cannot be removed and a hit has no token usage. |
| `InitializeAsync` (virtual) | Check or create the schema, and refuse a server that cannot keep the guarantees. |
| `SearchRecordsAsync` (virtual) | Return the nearest qualifying records, exactly. The default lists the scope and scores it. |
| `CountRecordsAsync` (virtual) | Count the cache's records. The default lists them. |

The rules that are easy to get wrong:

- **Keep caches apart.** Every read, write, delete, listing, count and search is confined to `context.CacheName`. A scope fingerprint does not include the cache name.
- **Return `Superseded` only when a record with a greater `ScopeVersion` is stored.** The base writes a record once and never retries, so a wrong `Superseded` is a lost write that is reported as stored. A record that is gone when you read it back is not `Superseded`.
- **A listing must include every record whose write completed before it began.** `RemoveAsync(id)` finds its entry by listing, and an entry it misses stays readable. The base deletes records while it reads a listing, and that must not make the listing skip others.
- **One delete call can hold records of several scopes**, and only their scope, key and entry id may be read.
- **`SearchRecordsAsync` returns at most `limit` records, or every qualifying one.** Any other count tells the base there are no more.
- A state's `Data` is opaque text: return it unchanged. Return a record's vector bit for bit.
- Throw `CacheEntryTooLargeException` for a hard item limit, before anything changes.

### What the database must guarantee

1. A state read is linearizable.
2. A compare-and-swap of one record, and an upsert of one record guarded by a version, are each atomic.
3. An acknowledged write is not lost, rolled back, expired or evicted.
4. A completed record write is visible to every later read and listing. So is it to a search: one that lags misses answers, and can return one that was just replaced.

The first and third are what safety depends on. An eventually consistent service, such as a search service with a delayed index and no conditional write, cannot qualify alone.

### Add another database, such as SQL Server

SQL Server and Azure SQL have no store yet. One would follow the same steps as any database:

1. Create `src/Semdis.Storage.SqlServer` with a store, a factory deriving from `SemdisStoreFactoryBase`, `Constants/SqlServerConstants.cs`, options if it needs any, and the two `PublicAPI` files. It references `Semdis.Abstractions` and the driver. Add the driver to `Directory.Packages.props`.
2. Map the members. The likely mapping, **not built or tested**: the state is a row updated with `UPDATE ... WHERE version = @previous`; the record write is an update-else-insert under a key-range lock that keeps a newer version; the default search reads vectors stored as `varbinary`, which has no dimension limit.
3. Create `tests/Semdis.Storage.SqlServer.Tests` with a fixture that requires Docker when `SEMDIS_REQUIRE_DOCKER` is `true`, a kit class that returns `true` from `SharesDataBetweenStores`, and tests for what the kit cannot see.
4. Add both projects to `Semdis.slnx`, add the package to the lists in `tests/Semdis.Architecture.Tests`, and add its section to this page.

## Package naming and layout

- One package per database, `Semdis.Storage.<Db>`.
- Each references `Semdis.Abstractions` (which carries the base class, the normalizer and `EmbeddingValidator`) and the database's driver. It must not reference `Semdis.InMemory`, `Semdis` or another store, so users do not pull in engines they do not use. A test checks this.
- Follow the repo rules: namespace equals folder, one `Constants/<Db>Constants.cs`, public types behind interfaces or a `*Base` class, `sealed` only for value or result types.
- The shared conformance suite is the `Semdis.Testing` package. See [Run the conformance kit](#run-the-conformance-kit).

## The three parts of a provider

A provider is three small things.

| Part | Contract | Where |
|---|---|---|
| The store | `ISemdisStore`: the lookups, writes and invalidation described above. Derive from `SemdisStoreBase` unless your database needs its own design | `src/Semdis.Abstractions/Interfaces/ISemdisStore.cs`, `src/Semdis.Abstractions/Stores/SemdisStoreBase.cs` |
| The factory | `ISemdisStoreFactory`: builds one store per named cache and reports what the store can do | `src/Semdis.Abstractions/Interfaces/ISemdisStoreFactory.cs` |
| Its capabilities | `StoreCapabilities`: a flags value reported by the factory | `src/Semdis.Abstractions/Stores/StoreCapabilities.cs` |

Why a factory and not just a store? To build a store you need the cache name, the cache settings, the embedding model id and size (to size a vector column), the container and the clock. The factory receives them in one `StoreCreationContext`:

| Member | What it is for |
|---|---|
| `CacheName` | Name the table, collection or key prefix. |
| `Settings` | A `StoreSettings` record: `SimilarityThreshold`, `ExactMatch`, `TimeToLive`, `MaxEntries`, `MaxBytes`, `MaxEntryBytes`, `MaxTenantShare`, `KeepSources`. It lives in `Semdis.Abstractions`, so your package needs no other Semdis package. |
| `Embedder` | `EmbedderIdentity`: the model id and the vector length. |
| `Services` | The container, or `null` when the cache is built without dependency injection. Read connection strings and clients from it. |
| `TimeProvider` | The clock. Use it for expiry so tests can move time. |

Derive from `SemdisStoreFactoryBase` instead of implementing the interface directly. It checks the context and gives a plain error that names the cache if your `CreateStore` returns `null`.

The PostgreSQL factory (`src/Semdis.Storage.PostgreSql/PgVectorStoreFactory.cs`) is the whole pattern:

```csharp
public class PgVectorStoreFactory(NpgsqlDataSource dataSource, PgVectorStoreOptions? options = null) : SemdisStoreFactoryBase
{
    // Say honestly what the store can do. Baseline is required.
    public override StoreCapabilities Capabilities =>
        StoreCapabilities.Baseline | StoreCapabilities.Tags | StoreCapabilities.TimeToLive;

    protected override ISemdisStore CreateStore(StoreCreationContext context) => new PgVectorStore(dataSource, context, options);
}
```

`PgVectorStore` is the `ISemdisStore`. It takes the cache name, settings, vector length and clock from the context.

## Building results and entries

A provider outside the repo can build everything the contract returns.

```csharp
using Semdis.Abstractions.Embeddings;
using Semdis.Abstractions.Results;

public async ValueTask<StoreResult> TryStoreAsync(
    CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding,
    CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
{
    float[] unit = EmbeddingValidator.CreateNormalizedCopy(embedding.Span, _dimensions, nameof(embedding));
    DateTimeOffset now = _timeProvider.GetUtcNow();
    // ... insert the row, compare options?.ExpectedScopeVersion in the same transaction ...
    var entry = new CacheEntry(Guid.CreateVersion7(now), scope, question, response, options?.Tags, expiresAt);
    return StoreResult.Stored(entry, estimatedBytes: 0);   // or Replaced, RejectedStaleScope(), RejectedTooLarge(bytes)
}
```

(Not compiled; it shows the shape.) The public `CacheEntry` constructor is `(id, scope, question, response, tags, expiresAt)`. An entry built this way has an empty `Embedding`, and its in-memory bookkeeping has default values: `EstimatedBytes` is `0`, `IsReferenced` and `IsRemoved` are `false`. So a provider can return a row without fabricating in-memory bookkeeping. `default(StoreResult)` has `StoreStatus.None` and is never a success. Pass `0` as the estimated size when the store does not estimate sizes.

## Capabilities

| Flag | Meaning | Needed when |
|---|---|---|
| `SemanticSearch` | Finds entries by embedding similarity | Always (part of `Baseline`) |
| `ExactMatch` | Finds entries by question text | Always (part of `Baseline`) |
| `ScopeVersions` | Keeps version tokens and rejects late writes | Always (part of `Baseline`) |
| `Tags` | Per-entry tags and `RemoveByTag` | An entry is stored with tags |
| `TimeToLive` | Expiry after a time to live | The cache sets `TimeToLive`, or an entry sets its own |
| `SizeLimits` | Enforces `MaxEntries`, `MaxBytes`, `MaxEntryBytes`, `MaxTenantShare` | The cache sets `MaxEntries`, `MaxBytes` or `MaxTenantShare` |
| `Sources` | Keeps the sources of an answer | The cache sets `Sources:Save` |
| `TenantRemoval` | Can remove every entry of a tenant | Someone calls `RemoveTenantAsync` |
| `ComponentOverrides` | Accepts `UseNormalizer`, `UseVectorIndex`, `UseEvictionPolicy`, `UseSizeEstimator`, `UseMatchGuard` | Any of those is configured |

`Baseline` is `SemanticSearch | ExactMatch | ScopeVersions`. It is mandatory because the cache facade always does an exact lookup, then a semantic lookup, and always passes a scope version token when it stores an answer. A store that cannot do these cannot work, so it fails at startup.

### What is checked at startup, and what is not

At startup (`StoreCapabilityValidator`, called by `CacheComposer`), if a cache's settings need a capability its store lacks, the app fails to start with a plain message that names the cache, the setting and the missing capability:

```text
Cache 'orders': TimeToLive is set to 00:05:00 but store 'PgVectorStoreFactory' does not support StoreCapabilities.TimeToLive. Remove the setting or use a store that supports it.
```

All problems of one cache are reported together. The check covers the baseline, the default `TimeToLive` (not `Infinite`), the three limits and the five component overrides.

Two things cannot be known at startup, because the caller supplies them with each call: **per-entry tags** and **per-entry time to live**. The contract for those is a runtime one. A store that does not report `Tags` must throw `NotSupportedException` from `StoreAsync`/`TryStoreAsync` when an entry has tags, and from `RemoveByTagAsync`. A store that does not report `TimeToLive` must throw `NotSupportedException` when an entry sets a time to live. It must never silently ignore them. The conformance kit checks this.

The chat middleware (`Semdis.Extensions.AI`) in Observe mode writes every entry with the tag `observe` and with `SemdisChatOptions.EntryTimeToLive` when you set it. With a store that lacks `Tags`, that write throws `NotSupportedException`. The middleware catches it as an admission failure: the caller still gets the model answer, the outcome records `Failed`, and nothing is cached. So a store without `Tags` is safe but caches nothing through the middleware; use a store that reports `Tags` (and `TimeToLive` if you set `EntryTimeToLive`).

## How a provider plugs in

| Route | What it does |
|---|---|
| `UseStore(factory)` | Use this factory instance for one cache. |
| `UseStore(ctx => factory)` | Create the factory while the cache is built; `ctx` is the `ComponentContext`. |
| `UseStore<TFactory>()` | Register `TFactory` as a singleton (unless it is already registered) and resolve it from the container. Without dependency injection the type needs a public parameterless constructor. The factory is **one singleton shared by every cache that selects it** (the container disposes it at host shutdown), so it must be thread-safe and must key any state by `StoreCreationContext.CacheName`. |
| `UseInMemory()` | Force the in-memory store for this cache. |
| Register `ISemdisStoreFactory` before `AddSemdis` | Change the **default** store for every cache that does not choose one. |

```csharp
services.AddSingleton(NpgsqlDataSource.Create(connectionString));   // the factory's constructor takes it from the container
services.AddSemdis()
    .ConfigureDefaults(o => o.SimilarityThreshold = 0.9f)
    .AddCache("orders", c => c.UseStore<PgVectorStoreFactory>())   // database
    .AddCache("faq");                                              // in-memory, the default

// or, for every cache:
services.AddSingleton<ISemdisStoreFactory, PgVectorStoreFactory>();  // before AddSemdis
services.AddSemdis();
```

If no cache is in memory, you can [leave out the in-memory engine](../components/hosting-and-di/README.md#leave-out-the-in-memory-engine).

Because the choice is stored per cache, two named caches can use different stores. Without dependency injection it works the same way:

```csharp
ISemdisCache cache = SemdisCache.Create("orders", b => b
    .Configure(o => o.SimilarityThreshold = 0.9f)
    .UseEmbeddingGenerator(generator)
    .UseStore(new PgVectorStoreFactory(dataSource)));
```

The in-memory factory (`InMemoryStoreFactory`, `src/Semdis/Stores/InMemoryStoreFactory.cs`) is the default and reports every capability. The component overrides (`UseNormalizer` and the other four) reach only the in-memory factory, through a `ComposedStoreCreationContext` that the composer passes. A provider ignores them, and the startup check stops a user from setting them by mistake.

Provider settings (connection string, table name) can be read through `ConfigureComponent<TOptions>(sectionName)` and `ComponentContext.GetComponentOptions<T>()` inside `UseStore(ctx => ...)`, or from the container through `context.Services`.

## Start from the reference provider

`tests/Semdis.Testing.SampleProvider` is a complete provider built the way a package outside this repo would be: it references only `Semdis.Abstractions`. It is not shipped. Copy it as the template for a new provider. It shows:

- `SampleStoreFactory` ([source](../../tests/Semdis.Testing.SampleProvider/SampleStoreFactory.cs)): derives from `SemdisStoreFactoryBase` and reports `Baseline | Tags | TimeToLive | Sources | TenantRemoval`.
- `SampleStore` ([source](../../tests/Semdis.Testing.SampleProvider/SampleStore.cs)): derives from `SemdisStoreBase` and implements the six members, `InitializeAsync` and `KeepsTenants`, each in a few lines. It keeps every cache's data apart with `context.CacheName`, and leaves the content out of a listing that does not ask for it.
- `SampleDatabase` ([source](../../tests/Semdis.Testing.SampleProvider/SampleDatabase.cs)): the "database", in memory, where each method is one atomic operation. A test can pause or fail any call, which is how `tests/Semdis.Testing.Tests` checks the races and crashes of the base class.

`tests/Semdis.Testing.Tests` runs the whole conformance kit against it (`SampleStoreConformanceTests`). It passes every test and skips only the two size-limit tests and the three refusal tests. For a store that implements `ISemdisStore` directly, read the PostgreSQL store.

## Run the conformance kit

`Semdis.Testing` (`src/Semdis.Testing`) is a shippable package with one abstract xUnit class, `SemdisStoreConformanceTests`. It is built on xUnit v3 (it depends on `xunit.v3.assert` and `xunit.v3.extensibility.core`), so your test project must use xUnit v3: the kit cannot be used from xUnit v2, MSTest or NUnit projects. Derive from it, return your factory and run:

```csharp
using Semdis.Abstractions.Interfaces;
using Semdis.Testing.Conformance;

public sealed class PgVectorConformanceTests(PostgresFixture database) : SemdisStoreConformanceTests
{
    public override ISemdisStoreFactory CreateFactory()
    {
        database.RequireDatabase();   // skips the test when there is no database
        return new PgVectorStoreFactory(database.DataSource, new PgVectorStoreOptions { Schema = PostgresFixture.NewSchema() });
    }
}
```

That is the real kit class of the PostgreSQL store (`tests/Semdis.Storage.PostgreSql.Tests/PgVectorConformanceTests.cs`).

`CreateFactory` is called once per test. Every store a test creates is a separate cache: the kit names them `conformance_1`, `conformance_2` and so on (only `[a-z0-9_]`), counting per test, so two stores of one test never share a table even when their settings differ. The names repeat from test to test, so if your tests share a database, give each test an empty schema inside `CreateFactory`, or override the protected `CacheNameFor(int storeNumber)` to make the names unique. The kit gives the store a fake clock (`FakeTimeProvider`) through `StoreCreationContext.TimeProvider`, so your store must take its time from there.

The kit's tests are asynchronous (`Task`-returning, with a `PutAsync` helper), and every store call gets the test's cancellation token. What the kit checks (84 tests): exact and semantic hits, cosine scoring of vectors that are not unit length, that a replaced entry takes the new tags and time to live, that an expired entry does not hide a live one further away, that a hit never tells the token usage of another answer, normalized exact matching, threshold inclusiveness, a per-call threshold, the best of several entries, several candidates in order, entry validation (empty question, wrong or invalid vectors, null arguments, bad tags), scope isolation for every scope field, `RemoveScopeAsync`, `RemoveTenantAsync`, version tokens and late-write rejection, time to live with a fake clock (live one tick before the deadline, gone at it), per-entry time to live, `CompactAsync`, entry-count and per-entry byte limits, tags and `RemoveByTag`, the scope-checked `RemoveAsync(scope, entryId)`, and the `NotSupportedException` rule for missing capabilities.

Six of the tests check the asynchronous contract (`src/Semdis.Testing/Conformance/SemdisStoreConformanceTests.Async.cs`):

| Test | What it checks |
|---|---|
| `CancelledTokenStopsEveryCallAndChangesNothing` | A cancelled token makes every call throw `OperationCanceledException`, and none of them changes anything. |
| `TryStoreResultCarriesItsStatusAndEntry` | A new entry is `Stored`, a second write of the same question is `Replaced`, both carry the entry a lookup then returns, and a rejection carries no entry. |
| `StatsMoveWithStoresAndRemovals` | `GetStatsAsync` never reports a negative count or size, and the count goes up after stores and down after a remove and a scope removal. Only the direction is checked, so an approximate count passes. |
| `ExactMatchingAgreesWithSharedNormalizer` | In every `ExactMatchMode`, an exact lookup of non-ASCII text hits exactly when the shared normalizer gives the asked and the stored question the same key. |
| `HitReturnsEntryAsStored` | The entry from `StoreAsync`, an exact hit and a semantic hit is the one stored: same id and scope, the question as given (not its key), the answer, the tags without duplicates, and the expiry from the store's clock. |
| `LateWritesNeverSurviveConcurrentInvalidation` | Writes that carry a version token race a `RemoveScopeAsync`. Whatever the order, the scope is empty afterwards. A store that checks the version and then writes in a second step fails it. |

Twelve more (`SemdisStoreConformanceTests.Robustness.cs`) check what a database makes hard: removals of 250 entries in one scope, 200 other scopes that hold the same vector, long questions that differ at the end, U+0000 and unpaired surrogates, a huge time to live, concurrent writes of one question, late writes that race a removal by tag or id, a rejected replace that must keep the old entry, two removals of one entry, caches that must not share data, concurrent removals by tag, and a second instance of one cache. The last one runs only when your class overrides `SharesDataBetweenStores` to return `true`, which every database provider should. In the same way the test of several candidates runs only when it overrides `FindsSeveralCandidates`.

Four tests (`SemdisStoreConformanceTests.Base.cs`) run only for a store that derives from `SemdisStoreBase`. They call its protected members directly: a record write never replaces a newer version, a state write needs the next version, a delete needs the same entry id, and a search returns the nearest qualifying records. Your provider needs no code for them.

Tests for an optional capability are **skipped** when your factory does not report it. The baseline tests are never skipped. The kit is itself tested: `tests/Semdis.Testing.Tests` runs it against the real in-memory store and the reference provider (all pass), and against deliberately broken stores (each must fail the kit tests that cover its bug). The broken stores ignore scopes, expiry, tags, version tokens or the cancellation token, check the token only after the work, report every write as `Replaced`, score raw vectors without making them unit length, keep the old tags or time to live of a replaced entry, check expiry only after taking the closest entry, count removed entries in their stats, fold questions with NFKC, return the key instead of the question, check the version and then write in a second step, or accept tags and time to live they cannot keep. See [testing](../engineering/testing.md#the-store-conformance-kit).

## Version tokens (the hard part)

A store built on `SemdisStoreBase` gets version tokens from the base class, which keeps one state for each scope in the database. This section is for a store that implements `ISemdisStore` itself.

Why they exist: while a slow model call is in flight, someone may invalidate the scope. When the late answer arrives, the facade passes the version it saw before the call as `ExpectedScopeVersion`. If the version has moved, the store must refuse to save it (`RejectedStaleScope`). Without this, deleted or outdated answers come back to life.

In `InMemoryStore` the version is a per-process counter. A scope with no partition remembers its last version in a bounded per-scope record, with a cache-wide "floor" as the fallback, so that a re-created partition never has a version below one already handed out. Invalidating one empty scope normally does not reject writes to another; when more than the cap (1024) of absent-scope records accumulate, the store falls back to raising the cache-wide floor, which is safe but can reject in-flight first writes in other scopes. A database provider needs:

1. A **durable** per-scope counter that survives restarts and is shared by all nodes.
2. An **atomic** "check the counter and insert" step (one transaction, one script, or one conditional write).
3. A bump on `RemoveScopeAsync`, `RemoveByTagAsync` (even when nothing matched) and a successful `RemoveAsync`.
4. A defined answer for a scope that has no counter yet (the in-memory store returns the scope's recorded version, or the floor).

## Gaps in the repo today

Be honest about these before you promise a provider. They are facts about the current code. The earlier gaps (a synchronous contract, a `StoreResult` and `CacheEntry` that a provider could not build, and missing shared helpers) were closed by [ADR 0014](../decisions/0014-async-store-contract.md).

1. **No store for SQL Server or Azure SQL**, and no database store has size limits (see the [roadmap](../roadmap.md)).
2. **Scope versions are per process** for the in-memory store only. A database store needs a durable counter; `SemdisStoreBase` keeps one in the database, and the PostgreSQL store has [its own](#how-the-compare-and-store-stays-race-free).
3. **Limits options are in-memory ideas.** `MaxEntries`, `MaxBytes` and `MaxTenantShare` (`SemdisLimitsOptions`) are an in-memory budget presented as general options. A provider that does not report `SizeLimits` makes a cache that sets them fail at startup. `MaxEntryBytes` works with every store.
4. **`Semdis` references `Semdis.InMemory`**, because the in-memory store is the default, so an app with only database stores gets the engine too unless it [leaves it out](../components/hosting-and-di/README.md#leave-out-the-in-memory-engine) with one line in its project file.
5. **`CacheEntry` keeps in-memory members** (`IsReferenced`, `MarkReferenced`, `TryClearReferenced`, `IsRemoved`, `EstimatedBytes`). They are documented as in-memory only; splitting them out is step 5 of the engine plan ([ADR 0007](../decisions/0007-core-engine-frozen-until-redesign.md)).
6. **The chat middleware bounds a store by its deadlines, but cannot stop a store that blocks.** Each store stage of the chat middleware (`Semdis.Extensions.AI`) passes the store a cancellation token. A call that goes asynchronous is raced against the stage deadline; when the deadline wins, the stage times out and the token is cancelled. So honour the token: pass it to your driver, so an abandoned query stops. The scope version is read inside the exact lookup stage, before the lookup, so with a database store `Timeouts.ExactLookup` covers two round trips. Its default of 25 ms fits the in-memory store and usually needs raising. A call that blocks its thread instead of going asynchronous cannot be cut short: it is bounded only by the probe-level wait (`TotalPreProviderBudget` or `MaxPostProviderWait`), not per stage. Admission writes run off the caller's thread and get a token of their own, not linked to the caller's, that is cancelled at the `Admission` deadline or when the caller cancels. See [chat middleware](../components/chat-middleware/README.md).

## What is in-memory-specific today

| Piece | Used by | A database store |
|---|---|---|
| `IVectorIndex`, `IVectorIndexFactory` | `InMemoryStore` only (through `InMemoryStoreComponents`) | Does not use them. Its own index is the database index |
| `IEvictionPolicy`, `ISizeEstimator` | `InMemoryStore` only | Does not use them. Uses database TTL and quotas |
| `IMatchGuard` | `InMemoryStore` only | May reuse it. The guard needs the candidate entry |
| `IQuestionNormalizer`, `QuestionNormalizerFactory` | Shared: they live in `Semdis.Abstractions.Matching` | Reuse them. Compute exact keys with `GetStorageKey` |
| `InMemoryStoreOptions` | `InMemoryStoreFactory` maps `StoreSettings` into it | Reads the provider-neutral `StoreSettings` from the context instead |

## Test checklist for a provider

Run the [conformance kit](#run-the-conformance-kit) first: it covers the contract. Then add your own tests for the parts the kit cannot see.

- [ ] You started from the [reference provider](#start-from-the-reference-provider), or checked your store against each point it shows.
- [ ] A store on `SemdisStoreBase`: your database gives the [four guarantees](#what-the-database-must-guarantee), and the kit class overrides `SharesDataBetweenStores`.
- [ ] The kit passes (no failures; skips only for capabilities you honestly do not report).
- [ ] At most one record for each (scope, key), compared with plain equality. A store that implements `ISemdisStore` itself takes the key from `IQuestionNormalizer.GetStorageKey`.
- [ ] Every timestamp comes from `StoreCreationContext.TimeProvider`.
- [ ] Every call passes its cancellation token to the driver, and a cancelled call changes nothing.
- [ ] Semantic scores within 1e-5 of 1 are reported as 1.
- [ ] Concurrent store and invalidate never lets a stale write win (the kit's `LateWritesNeverSurviveConcurrentInvalidation` checks one process; check your nodes too).
- [ ] A restart keeps entries (if the provider is durable) and the version never goes backwards.
- [ ] A lost connection fails with a clear exception, not a wrong answer.
- [ ] Two caches with different names do not share a table or key space.

## Related

- [Extending Semdis](README.md)
- [Indexes and algorithms](indexes-and-algorithms.md) for what an in-memory index must do
- [Servers and hosting](servers-and-hosting.md), which needs a shared store to scale out
- [Components: cache engine](../components/cache-engine/README.md)
- [Components: abstractions](../components/abstractions/README.md)
- [Components: hosting and DI](../components/hosting-and-di/README.md)
- [ADR 0011: store factory and capabilities](../decisions/0011-store-factory-and-capabilities.md)
- [ADR 0014: the store contract is asynchronous](../decisions/0014-async-store-contract.md)
- [ADR 0021: the store base class and its scope ledger](../decisions/0021-store-base-and-scope-ledger.md)
- [Code flow](../code-flow/README.md)
- [Decisions](../decisions/README.md)
