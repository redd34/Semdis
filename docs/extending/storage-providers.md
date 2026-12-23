# Storage providers

**What this is:** the guide to building a database-backed store for Semdis, for example on PostgreSQL with pgvector, Azure Cosmos DB, MongoDB, Redis or Qdrant. It explains the contract a store must honour, how each database could map to it, and what in the repo gets in the way today. It also shows how to use the PostgreSQL store that ships today ([PostgreSQL with pgvector](#postgresql-with-pgvector)). Read it before you design or start a provider package, or before you put a cache on PostgreSQL.

> **Status:** the plug-in seam is built and the store contract is asynchronous ([ADR 0014](../decisions/0014-async-store-contract.md), `0.1.0-preview.2`; the published `0.1.0-preview.1` has the old synchronous contract). A provider implements `ISemdisStore`, wraps it in an `ISemdisStoreFactory`, and registers it with `UseStore(...)`. A shared test kit (`Semdis.Testing`) checks the provider against the store contract. There are two stores: `InMemoryStore` (`src/Semdis.InMemory/InMemoryStore.cs`) and the PostgreSQL store with pgvector, `Semdis.Storage.PostgreSql` (`src/Semdis.Storage.PostgreSql/PgVectorStore.cs`; see [PostgreSQL with pgvector](#postgresql-with-pgvector)). Everything below about other databases is a design guide. Database capabilities are summarised from general knowledge of each product and were **not** checked against vendor documentation while writing this page. Verify them before you build.

![Where a database storage provider plugs in](../assets/images/extending/storage-provider-seam.svg)

*Figure 1. `SemdisCache` talks only to `ISemdisStore`. A provider implements that contract and may ignore the in-memory components. (The picture shows the store; the factory that creates it is described below.)*

> **Opt in to the experimental seam.** `ISemdisStoreFactory`, `SemdisStoreFactoryBase`, `StoreCapabilities`, `StoreCreationContext`, `StoreSettings` and `IQuestionNormalizer` (with `IQuestionNormalizerFactory` and `QuestionNormalizerBase`) are `[Experimental("SEMDIS001")]`. A provider project that uses them does not build until it opts in: add `<NoWarn>$(NoWarn);SEMDIS001</NoWarn>` to the project. `ISemdisStore` itself is not experimental.

## Why a provider is a store, not a cache

`SemdisCache` (`src/Semdis/SemdisCache.cs`) is the facade your code calls. It embeds the question, builds a `CacheScope`, and then asks an `ISemdisStore` to find or save entries. The store owns everything about data: where it lives, how exact and semantic lookup run, expiry, tags and versions. So adding a database means adding an `ISemdisStore` implementation. The facade, the chat middleware and the embedders keep working unchanged.

## The contract you must honour

`ISemdisStore` is in `src/Semdis.Abstractions/Interfaces/ISemdisStore.cs`. Every operation returns a `ValueTask`, takes the embedding as `ReadOnlyMemory<float>` and ends with a `CancellationToken`, so a network store never has to block a thread. `SimilarityThreshold` stays a plain property. The behaviours below are what `InMemoryStore` does and what its tests assert. A provider must behave the same, or document where it differs.

| Behaviour | What `InMemoryStore` does | What a provider must do |
|---|---|---|
| **Scope isolation** | Each `CacheScope` (6 fields: tenant, authorization scope, knowledge revision, request context, embedding model, embedding dimensions) is its own partition. Nothing is compared across scopes. | Key or partition every row by `CacheScope.Fingerprint` (a stable `v1:` plus SHA-256 hex, `src/Semdis.Abstractions/Scoping/CacheScope.cs`). Never return a row from another scope. |
| **Exact lookup** | Looks up the canonical key made by `IQuestionNormalizer.Canonicalize(question)` in the scope, compared with the normalizer's `KeyComparer` (ordinal, or ordinal ignore-case for `ExactMatchMode.NormalizedIgnoreCase`). No embedding needed. | Build the normalizer with `new QuestionNormalizerFactory().Create(settings.ExactMatch)` (`Semdis.Abstractions.Matching`) and compute the key with `IQuestionNormalizer.GetStorageKey(question)`, on write and on read. Two questions get equal storage keys exactly when the in-memory store would match them, so compare the key column with plain equality (`=`). Never use `lower()`, `citext` or a collation: they match questions the in-memory store does not. Keep the question as given in its own column, because a hit returns it, not the key. |
| **Replace on same key** | A second store with the same canonical key in the same scope replaces the entry, with its tags and time to live (`StoreStatus.Replaced`). | Use a unique index on (scope, storage key) and an upsert. Report `Replaced` versus `Stored`. |
| **Semantic lookup** | Returns the single best live entry in the scope whose cosine similarity is at least the threshold (inclusive). Threshold must be in (0, 1]; `FindSimilarAsync` takes it as `float?`, and `null` means `SimilarityThreshold`. Scores within 1e-5 of 1 count as 1. | Run a top-1 nearest-neighbour query filtered to the scope and to non-expired rows, then compare the cosine score against the threshold yourself. Report a score of at least `1 - 1e-5` as exactly `1`, as `CacheLookupResult.Similarity` promises. Throw `ArgumentOutOfRangeException` for a bad threshold. |
| **Embedding checks** | `EmbeddingValidator` rejects wrong length, NaN, infinity and zero or subnormal norms with `ArgumentException`. The store keeps a unit-length copy; the query is not modified. | Call the public `EmbeddingValidator` (`Semdis.Abstractions.Embeddings`, `src/Semdis.Abstractions/Embeddings/EmbeddingValidator.cs`): `GetValidatedNorm` checks a vector and `CreateNormalizedCopy` returns the unit-length copy. Every store then rejects the same vectors with the same messages. |
| **TTL** | Entry TTL, else the store default. `null` or `Timeout.InfiniteTimeSpan` means never. Expired entries are never returned; they are removed lazily or by `CompactAsync`. | Never return an expired row. Use the database's native expiry if it has one, or an `expires_at` column filtered on read plus a cleanup in `CompactAsync`. |
| **Tags** | Up to 16 tags, each up to 128 characters (`AbstractionsConstants.Limits`). `RemoveByTagAsync(scope, tag)` deletes by exact tag and always bumps the scope version, even when nothing matched. | Index tags (join table, array column, set, or payload filter). Keep the "bump even if nothing matched" rule: a late write may still carry that tag. |
| **Scope version** | `GetScopeVersionAsync` returns a number that rises on `RemoveScopeAsync`, `RemoveByTagAsync` and a successful `RemoveAsync`. `TryStoreAsync` with `CacheEntryOptions.ExpectedScopeVersion` returns `RejectedStaleScope` if the number moved. | Keep a **durable, monotonic** counter per scope and do the compare-and-store atomically. See "Version tokens" below. |
| **Ids** | The store assigns a v7 `Guid` per entry. The only remove on the contract is `RemoveAsync(scope, id)`. It removes the entry only if it belongs to that scope; otherwise it returns `false` and changes nothing, not even a version. (`InMemoryStore` also has a store-wide `Remove(Guid)` as its own admin method; it is not part of `ISemdisStore`.) The scope handle's `RemoveAsync(id)` calls it. | Generate `Guid.CreateVersion7()`. Filter the delete by scope and id together (for example `WHERE scope = @scope AND id = @id`), and bump the version only when a row was deleted. |
| **Size limits** | `ISizeEstimator`, `MaxEntryBytes`, `MaxBytes`, `MaxEntries`, eviction. Too-large entries give `RejectedTooLarge` (`StoreAsync` throws `CacheEntryTooLargeException`). | Optional (`StoreCapabilities.SizeLimits`). If you do not report it, a startup check refuses a cache that sets a limit. |
| **Results** | `StoreAsync` returns a `CacheEntry`. `TryStoreAsync` returns a `StoreResult` with a `StoreStatus`. Lookups return `CacheLookupResult.ExactHit`, `SemanticHit` or `Miss`. | Same. Build results with `StoreResult.Stored`, `Replaced`, `RejectedTooLarge` and `RejectedStaleScope`, entries with the public `CacheEntry` constructor, and throw `CacheEntryTooLargeException(estimatedBytes, limitBytes)` from `StoreAsync`. See [Building results and entries](#building-results-and-entries). |
| **Counters** | `GetStatsAsync` returns a `StoreStats` (`EntryCount`, `EstimatedBytes`). The count includes expired-but-not-removed entries. | Approximate values are acceptable for a remote store. Document the cost. |
| **Cancellation** | Each async member checks its token first and returns a completed `ValueTask`. | Pass the token to your driver. Honour it before you start work, so a cancelled call changes nothing. The chat middleware cancels it when a stage deadline passes (see gap 6 below). |
| **Time** | Takes the time from the `TimeProvider` it was built with. | Take every timestamp (expiry, entry ids) from `StoreCreationContext.TimeProvider`, never from `DateTimeOffset.UtcNow`. The conformance kit moves a fake clock and checks expiry against it. |
| **Concurrency** | Per-partition reader-writer locks. Lookups allocate nothing. | Your store is called by many threads. Do not hold a lock across a network call that could stall readers. |

## PostgreSQL with pgvector

`Semdis.Storage.PostgreSql` (`src/Semdis.Storage.PostgreSql`) is the first database store. It references `Semdis.Abstractions` and Npgsql only, and reports `Baseline | Tags | TimeToLive`. It passes the conformance kit against a real PostgreSQL with pgvector (`tests/Semdis.Storage.PostgreSql.Tests`; the four skipped kit tests are the two size-limit tests and the two refusal tests for capabilities it has). It needs **pgvector 0.8 or later**: the first call fails with a clear `InvalidOperationException` on an older version. Only the optional HNSW index relies on it (for iterative index scans), but the check always applies, so turning that index on never needs an upgrade.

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

`PgVectorStoreOptions` has three settings: `Schema` (default `public`), `CreateSchema` (default `true`) and `UseHnswIndex` (default `false`, see [exact search and the optional HNSW index](#exact-search-and-the-optional-hnsw-index)). On its first call each store reads the catalog, without taking locks, and checks that both tables exist as tables, that every index below exists and is valid (the HNSW index only with `UseHnswIndex`), that pgvector is 0.8 or later and that the vector length matches. Only when something is missing, and `CreateSchema` is on, does it run the DDL below (under an advisory lock, so several processes can start together) and check again. So once the schema exists, no DDL runs and nothing queues behind live writes.

**Privileges.** To create the schema (`CreateSchema = true` and something missing) the role needs to create the extension (or have it installed already), `CREATE` on the database if the schema is new, and `CREATE` on the schema. It also needs `USAGE` on the language `plpgsql`, which every role has unless an administrator revoked it. Once everything exists, with either setting, the role needs only `USAGE` on the schema and `SELECT, INSERT, UPDATE, DELETE` on the two tables; the store then only reads the catalog. Without those rights to create, run the DDL yourself (or let a deploy step run the store once with an owner role) and keep `CreateSchema` as it is, or set it to `false` to make a missing piece fail instead of being created.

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
- **Versions** live in the versions table. A scope with no row has version 0; the first invalidation makes it 1. Rows are never deleted by the store, so a version never goes backwards, across restarts and across processes. A versioned write creates its scope's row too, so the table keeps one small row for every scope ever written, and every new knowledge revision, tenant or embedding model is a new scope. With a chat [question selector](../components/chat-middleware/README.md#context-in-the-user-message-select-the-question), so is every distinct context around a question. A time to live removes entries, never version rows. To prune it, delete only rows of scopes that will never be written again (for example old knowledge revisions you retired) and only after no request that started before the retirement can still be running, because a deleted row reads as version 0 again: `DELETE FROM "public"."semdis_orders$versions" v WHERE NOT EXISTS (SELECT 1 FROM "public"."semdis_orders" e WHERE e.scope = v.scope)` is safe only under those two conditions.
- **Stats**: `EntryCount` is an exact `count(*)` of the cache's table, expired rows included, so it scans the table; `EstimatedBytes` is `pg_total_relation_size` of the table (rows, indexes and TOAST data, dead rows included).
- **Errors** from the database (a lost connection, a missing privilege, a cancelled command) surface as the exceptions Npgsql throws, never as a miss.

### How the compare-and-store stays race-free

A late write (`TryStoreAsync` with `ExpectedScopeVersion`) is one statement: a CTE upserts the scope's version row (`INSERT ... ON CONFLICT (scope) DO UPDATE SET version = version`), which takes a row lock held to the end of the transaction and returns the current version, and the entry insert runs only if that version equals the expected one. Every invalidation is one batch, two statements in one implicit transaction: the first locks the same row (and raises the version, except for `RemoveAsync(scope, id)`, which raises it only when its delete removed a row), the second deletes. Under PostgreSQL's default `READ COMMITTED`, the delete takes its snapshot after the lock is held, so it sees every write that held the lock before it; a write that waits for the lock reads the new version and is rejected. Deleting in the same statement as the bump would not be safe: that statement's snapshot is taken before it waits for the lock, so a write committed in between would survive. `tests/Semdis.Storage.PostgreSql.Tests` races 24 writers against invalidations on separate connections, and fails with that single-statement version.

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

- **Size limits** (`MaxEntries`, `MaxBytes`, `MaxEntryBytes`) and the in-memory **component overrides**: the startup check refuses a cache that sets them. Use time to live and `AddSweeper()` instead.
- **Text PostgreSQL cannot store**: a question, answer or tag with U+0000 fails with a `PostgresException`, and one with an unpaired surrogate fails with Npgsql's `EncoderFallbackException`. Nothing is stored, and nothing is stored changed.
- **Schema migration**: a changed vector length fails clearly, it is not migrated. There is no background expiry and no table partitioning.

## Mapping to databases (design guide, to be verified)

The table lists, for each database, which feature could serve each need. It is a starting point for a design, not a promise.

| Need | pgvector (PostgreSQL) | Azure Cosmos DB (NoSQL) | MongoDB | Redis | Qdrant |
|---|---|---|---|---|---|
| Vector search, cosine | Cosine distance operator on a `vector` column; HNSW or IVFFlat index | Vector index and a vector distance function in queries | Atlas Vector Search (`$vectorSearch`) | Vector field in the search module; flat or HNSW index | Native, cosine distance per collection |
| Scope isolation | `scope` column in a `WHERE` filter or partitioning | Partition key on the scope fingerprint | Filter field in the vector index | Tag field filter, or one index per scope | Payload filter on the scope fingerprint |
| Exact key lookup | Unique index on (scope, storage key) | Query on a property; id from the key | Unique compound index | Hash or key by scope and key | Payload filter, or a separate key-value table |
| TTL | `expires_at` column plus cleanup job | Native per-item time-to-live | TTL index on a date field | Native `EXPIRE` | Filter on an expiry payload, plus cleanup |
| Delete by tag | Array column with GIN index, or join table | Query then delete, within a partition | Multikey index, `deleteMany` | Set per tag, delete members | Payload filter delete |
| Atomic version and compare-and-store | Transaction with a counter row | ETag, or transactional batch in one partition | `findOneAndUpdate` plus a conditional insert | Lua script or transaction | Not obvious; keep the counter elsewhere |
| Fits Semdis well because | One database for rows, vectors and versions | Global scale, native TTL | Familiar to document shops | Fast, native TTL, good for hot caches | Purpose-built vector engine |
| Watch out for | You manage cleanup and index tuning | Throughput units cost money | Vector search is tied to specific MongoDB offerings | Memory cost; version counter must be atomic | The version counter needs a second system |

Notes that apply to all of them:

- **Normalize or use cosine.** The in-memory index receives unit-length vectors and uses a dot product. If your database offers a cosine operator you can store the raw vector; if it offers only inner product or L2, store the unit-length copy.
- **One embedding model per scope.** Model id and dimensions are part of the scope, so one table or collection can hold several models if every query filters by scope. Index dimensions may be fixed per column or collection. Plan for one table per dimension, or a dimension column with a partial index.
- **Approximate search can miss.** HNSW and IVF are approximate. A semantic cache that misses sometimes is acceptable; one that returns the wrong answer is not. Always re-check the threshold on the score you read back.

## Package naming and layout (suggested)

- One package per database: `Semdis.Storage.PostgreSql`, `Semdis.Storage.CosmosDb`, `Semdis.Storage.MongoDb`, `Semdis.Storage.Redis`, `Semdis.Storage.Qdrant`. The pattern is `Semdis.Storage.<Db>`.
- Each package references `Semdis.Abstractions` only (it now carries the normalizer, `EmbeddingValidator` and `System.Numerics.Tensors`). It must not reference `Semdis.InMemory` or `Semdis`, so users do not pull in engines they do not use.
- Follow the repo rules: namespace equals folder, one `Constants/<Db>Constants.cs`, public types behind interfaces in an `Interfaces/` folder, an abstract `<Concept>Base` for any extension point you add, `sealed` only for value or result types.
- The shared conformance suite already exists: the `Semdis.Testing` package. See [Run the conformance kit](#run-the-conformance-kit).

## The three parts of a provider

A provider is three small things.

| Part | Contract | Where |
|---|---|---|
| The store | `ISemdisStore`: the lookups, writes and invalidation described above | `src/Semdis.Abstractions/Interfaces/ISemdisStore.cs` |
| The factory | `ISemdisStoreFactory`: builds one store per named cache and reports what the store can do | `src/Semdis.Abstractions/Interfaces/ISemdisStoreFactory.cs` |
| Its capabilities | `StoreCapabilities`: a flags value reported by the factory | `src/Semdis.Abstractions/Stores/StoreCapabilities.cs` |

Why a factory and not just a store? To build a store you need the cache name, the cache settings, the embedding model id and size (to size a vector column), the container and the clock. The factory receives them in one `StoreCreationContext`:

| Member | What it is for |
|---|---|
| `CacheName` | Name the table, collection or key prefix. |
| `Settings` | A `StoreSettings` record: `SimilarityThreshold`, `ExactMatch`, `TimeToLive`, `MaxEntries`, `MaxBytes`, `MaxEntryBytes`. It lives in `Semdis.Abstractions`, so your package needs no other Semdis package. |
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
    // ... insert the row, compare options?.ExpectedScopeVersion in the same transaction ...
    var entry = new CacheEntry(Guid.CreateVersion7(), scope, question, response, options?.Tags, expiresAt);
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
| `SizeLimits` | Enforces `MaxEntries`, `MaxBytes`, `MaxEntryBytes` | The cache sets one of the limits |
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

- `SampleStoreFactory` ([source](../../tests/Semdis.Testing.SampleProvider/SampleStoreFactory.cs)): derives from `SemdisStoreFactoryBase`, reports `Baseline | Tags | TimeToLive`, and passes `context.Settings` and `context.TimeProvider` to the store.
- `SampleStore` ([source](../../tests/Semdis.Testing.SampleProvider/SampleStore.cs)): two "tables" keyed by `CacheScope.Fingerprint`, one for rows and one for per-scope version counters, with one lock standing in for a database transaction. It keys rows with `GetStorageKey` under a (scope, key) map compared with plain equality, checks the version and writes in one atomic step, never deletes a version counter, decides expiry on read from the injected clock, validates vectors with `EmbeddingValidator`, reports scores within 1e-5 of 1 as 1, and builds entries and results with the public `CacheEntry` constructor and the `StoreResult` factory methods.
- Every call yields first, as a network call would, and then checks its token, so a cancelled call changes nothing.

`tests/Semdis.Testing.Tests` runs the whole conformance kit against it (`SampleStoreConformanceTests`). It passes every test and skips only the two size-limit tests and the two refusal tests.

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

The kit's tests are asynchronous (`Task`-returning, with a `PutAsync` helper), and every store call gets the test's cancellation token. What the kit checks (57 tests): exact and semantic hits, cosine scoring of vectors that are not unit length, that a replaced entry takes the new tags and time to live, that an expired entry does not hide a live one further away, normalized exact matching, threshold inclusiveness, a per-call threshold, the best of several candidates, entry validation (empty question, wrong or invalid vectors, null arguments, bad tags), scope isolation for every scope field, `RemoveScopeAsync`, version tokens and late-write rejection, time to live with a fake clock (live one tick before the deadline, gone at it), per-entry time to live, `CompactAsync`, entry-count and per-entry byte limits, tags and `RemoveByTag`, the scope-checked `RemoveAsync(scope, entryId)`, and the `NotSupportedException` rule for missing capabilities.

Six of the tests check the asynchronous contract (`src/Semdis.Testing/Conformance/SemdisStoreConformanceTests.Async.cs`):

| Test | What it checks |
|---|---|
| `CancelledTokenStopsEveryCallAndChangesNothing` | A cancelled token makes every call throw `OperationCanceledException`, and none of them changes anything. |
| `TryStoreResultCarriesItsStatusAndEntry` | A new entry is `Stored`, a second write of the same question is `Replaced`, both carry the entry a lookup then returns, and a rejection carries no entry. |
| `StatsMoveWithStoresAndRemovals` | `GetStatsAsync` never reports a negative count or size, and the count goes up after stores and down after a remove and a scope removal. Only the direction is checked, so an approximate count passes. |
| `ExactMatchingAgreesWithSharedNormalizer` | In every `ExactMatchMode`, an exact lookup of non-ASCII text hits exactly when the shared normalizer gives the asked and the stored question the same key. |
| `HitReturnsEntryAsStored` | The entry from `StoreAsync`, an exact hit and a semantic hit is the one stored: same id and scope, the question as given (not its key), the answer, the tags without duplicates, and the expiry from the store's clock. |
| `LateWritesNeverSurviveConcurrentInvalidation` | Writes that carry a version token race a `RemoveScopeAsync`. Whatever the order, the scope is empty afterwards. A store that checks the version and then writes in a second step fails it. |

Tests for an optional capability are **skipped** when your factory does not report it. The baseline tests are never skipped. The kit is itself tested: `tests/Semdis.Testing.Tests` runs it against the real in-memory store and the reference provider (all pass), and against deliberately broken stores (each must fail the kit tests that cover its bug). The broken stores ignore scopes, expiry, tags, version tokens or the cancellation token, check the token only after the work, report every write as `Replaced`, score raw vectors without making them unit length, keep the old tags or time to live of a replaced entry, check expiry only after taking the closest entry, count removed entries in their stats, fold questions with NFKC, return the key instead of the question, check the version and then write in a second step, or accept tags and time to live they cannot keep. See [testing](../engineering/testing.md#the-store-conformance-kit).

## Version tokens (the hard part)

Why they exist: while a slow model call is in flight, someone may invalidate the scope. When the late answer arrives, the facade passes the version it saw before the call as `ExpectedScopeVersion`. If the version has moved, the store must refuse to save it (`RejectedStaleScope`). Without this, deleted or outdated answers come back to life.

In `InMemoryStore` the version is a per-process counter. A scope with no partition remembers its last version in a bounded per-scope record, with a cache-wide "floor" as the fallback, so that a re-created partition never has a version below one already handed out. Invalidating one empty scope normally does not reject writes to another; when more than the cap (1024) of absent-scope records accumulate, the store falls back to raising the cache-wide floor, which is safe but can reject in-flight first writes in other scopes. A database provider needs:

1. A **durable** per-scope counter that survives restarts and is shared by all nodes.
2. An **atomic** "check the counter and insert" step (one transaction, one script, or one conditional write).
3. A bump on `RemoveScopeAsync`, `RemoveByTagAsync` (even when nothing matched) and a successful `RemoveAsync`.
4. A defined answer for a scope that has no counter yet (the in-memory store returns the scope's recorded version, or the floor).

## Gaps in the repo today

Be honest about these before you promise a provider. They are facts about the current code. The earlier gaps (a synchronous contract, a `StoreResult` and `CacheEntry` that a provider could not build, and missing shared helpers) were closed by [ADR 0014](../decisions/0014-async-store-contract.md).

1. **One database store so far.** PostgreSQL with pgvector ships ([below](#postgresql-with-pgvector)); Azure Cosmos DB, MongoDB and the others are planned (see the [roadmap](../roadmap.md)).
2. **Scope versions are per process** for the in-memory store. A database provider needs a durable counter. See the section above. How a database store keeps a version that never goes backwards across processes is up to the provider; the PostgreSQL store's answer is [below](#how-the-compare-and-store-stays-race-free).
3. **Limits options are in-memory ideas.** `MaxEntries`, `MaxBytes` and `MaxEntryBytes` (`SemdisLimitsOptions`) are an in-memory budget presented as general options. A provider that does not report `SizeLimits` makes a cache that sets them fail at startup.
4. **`Semdis` still references `Semdis.InMemory`**, so every app pulls the in-memory engine even when it uses another store (`src/Semdis/Semdis.csproj`).
5. **`CacheEntry` keeps in-memory members** (`IsReferenced`, `MarkReferenced`, `TryClearReferenced`, `IsRemoved`, `EstimatedBytes`). They are documented as in-memory only; splitting them out waits for the engine redesign ([ADR 0007](../decisions/0007-core-engine-frozen-until-redesign.md)).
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
- [ ] The kit passes (no failures; skips only for capabilities you honestly do not report).
- [ ] Exact keys come from `IQuestionNormalizer.GetStorageKey`, under a unique (scope, key) index compared with plain equality.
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
- [Code flow](../code-flow/README.md)
- [Decisions](../decisions/README.md)
