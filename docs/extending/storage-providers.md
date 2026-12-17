# Storage providers

**What this is:** the guide to building a database-backed store for Semdis, for example on PostgreSQL with pgvector, Azure Cosmos DB, MongoDB, Redis or Qdrant. It explains the contract a store must honour, how each database could map to it, and what in the repo gets in the way today. Read it before you design or start a provider package.

> **PLANNED - not built yet:** there is no database store in the repo. The only store is `InMemoryStore` (`src/Semdis.InMemory/InMemoryStore.cs`). Everything below about databases is a design guide. Database capabilities are summarised from general knowledge of each product and were **not** checked against vendor documentation while writing this page. Verify them before you build.

![Where a database storage provider plugs in](../assets/images/extending/storage-provider-seam.svg)

*Figure 1. `SemdisCache` talks only to `ISemdisStore`. A provider implements that contract and may ignore the in-memory components.*

## Why a provider is a store, not a cache

`SemdisCache` (`src/Semdis/SemdisCache.cs`) is the facade your code calls. It embeds the question, builds a `CacheScope`, and then asks an `ISemdisStore` to find or save entries. The store owns everything about data: where it lives, how exact and semantic lookup run, expiry, tags and versions. So adding a database means adding an `ISemdisStore` implementation. The facade, the chat middleware and the embedders keep working unchanged.

## The contract you must honour

`ISemdisStore` is in `src/Semdis.Abstractions/Interfaces/ISemdisStore.cs`. It is synchronous, span-based, and has no `CancellationToken`. The behaviours below are what `InMemoryStore` does and what its tests assert. A provider must behave the same, or document where it differs.

| Behaviour | What `InMemoryStore` does | What a provider must do |
|---|---|---|
| **Scope isolation** | Each `CacheScope` (6 fields: tenant, authorization scope, knowledge revision, request context, embedding model, embedding dimensions) is its own partition. Nothing is compared across scopes. | Key or partition every row by `CacheScope.Fingerprint` (a stable `v1:` plus SHA-256 hex, `src/Semdis.Abstractions/Scoping/CacheScope.cs`). Never return a row from another scope. |
| **Exact lookup** | Looks up the canonical key made by `IQuestionNormalizer.Canonicalize(question)` in the scope. No embedding needed. | Store the canonical key as an indexed column. Apply the same normalizer on write and on read, so the key matches. |
| **Replace on same key** | A second store with the same canonical key in the same scope replaces the entry (`StoreStatus.Replaced`). | Use a unique constraint on (scope, canonical key) and an upsert. Report `Replaced` versus `Stored`. |
| **Semantic lookup** | Returns the single best live entry in the scope whose cosine similarity is at least the threshold (inclusive). Threshold must be in (0, 1]. Scores within 1e-5 of 1 count as 1. | Run a top-1 nearest-neighbour query filtered to the scope and to non-expired rows, then compare the cosine score against the threshold yourself. Throw `ArgumentOutOfRangeException` for a bad threshold. |
| **Embedding checks** | `EmbeddingValidator` (internal) rejects wrong length, NaN, infinity and zero or subnormal norms with `ArgumentException`. The store keeps a unit-length copy; the query is not modified. | Re-implement the checks. They are not shared, because the validator is `internal` to `Semdis.InMemory` (`src/Semdis.InMemory/Validation/EmbeddingValidator.cs`). |
| **TTL** | Entry TTL, else the store default. `null` or `Timeout.InfiniteTimeSpan` means never. Expired entries are never returned; they are removed lazily or by `Compact()`. | Never return an expired row. Use the database's native expiry if it has one, or an `expires_at` column filtered on read plus a cleanup in `Compact()`. |
| **Tags** | Up to 16 tags, each up to 128 characters (`AbstractionsConstants.Limits`). `RemoveByTag(scope, tag)` deletes by exact tag and always bumps the scope version, even when nothing matched. | Index tags (join table, array column, set, or payload filter). Keep the "bump even if nothing matched" rule: a late write may still carry that tag. |
| **Scope version** | `GetScopeVersion` returns a number that rises on `RemoveScope`, `RemoveByTag` and a successful `Remove`. `TryStore` with `CacheEntryOptions.ExpectedScopeVersion` returns `RejectedStaleScope` if the number moved. | Keep a **durable, monotonic** counter per scope and do the compare-and-store atomically. See "Version tokens" below. |
| **Ids** | The store assigns a v7 `Guid` per entry. `Remove(Guid)` is not scope-checked. | Generate `Guid.CreateVersion7()`. Consider scope-checking removal in your own provider. |
| **Size limits** | `ISizeEstimator`, `MaxEntryBytes`, `MaxBytes`, `MaxEntries`, eviction. Too-large entries give `RejectedTooLarge` (`Store()` throws `CacheEntryTooLargeException`). | Optional. Map to a database quota or ignore, and say so in your provider's docs. |
| **Results** | `Store` returns a `CacheEntry`. `TryStore` returns a `StoreResult` with a `StoreStatus`. Lookups return `CacheLookupResult.ExactHit`, `SemanticHit` or `Miss`. | Same. See the gaps section for the `StoreResult` problem. |
| **Counters** | `Count` includes expired-but-not-removed entries. `EstimatedBytes` is the tracked total. | Approximate values are acceptable for a remote store. Document the cost. |
| **Concurrency** | Per-partition reader-writer locks. Lookups allocate nothing. | Your store is called by many threads. Do not hold a lock across a network call that could stall readers. |

## Mapping to databases (PLANNED, to be verified)

The table lists, for each database, which feature could serve each need. It is a starting point for a design, not a promise.

| Need | pgvector (PostgreSQL) | Azure Cosmos DB (NoSQL) | MongoDB | Redis | Qdrant |
|---|---|---|---|---|---|
| Vector search, cosine | Cosine distance operator on a `vector` column; HNSW or IVFFlat index | Vector index and a vector distance function in queries | Atlas Vector Search (`$vectorSearch`) | Vector field in the search module; flat or HNSW index | Native, cosine distance per collection |
| Scope isolation | `scope` column in a `WHERE` filter or partitioning | Partition key on the scope fingerprint | Filter field in the vector index | Tag field filter, or one index per scope | Payload filter on the scope fingerprint |
| Exact key lookup | Unique index on (scope, canonical key) | Query on a property; id from the key | Unique compound index | Hash or key by scope and key | Payload filter, or a separate key-value table |
| TTL | `expires_at` column plus cleanup job | Native per-item time-to-live | TTL index on a date field | Native `EXPIRE` | Filter on an expiry payload, plus cleanup |
| Delete by tag | Array column with GIN index, or join table | Query then delete, within a partition | Multikey index, `deleteMany` | Set per tag, delete members | Payload filter delete |
| Atomic version and compare-and-store | Transaction with a counter row | ETag, or transactional batch in one partition | `findOneAndUpdate` plus a conditional insert | Lua script or transaction | Not obvious; keep the counter elsewhere |
| Fits Semdis well because | One database for rows, vectors and versions | Global scale, native TTL | Familiar to document shops | Fast, native TTL, good for hot caches | Purpose-built vector engine |
| Watch out for | You manage cleanup and index tuning | Throughput units cost money | Vector search is tied to specific MongoDB offerings | Memory cost; version counter must be atomic | The version counter needs a second system |

Notes that apply to all of them:

- **Normalize or use cosine.** The in-memory index receives unit-length vectors and uses a dot product. If your database offers a cosine operator you can store the raw vector; if it offers only inner product or L2, store the unit-length copy.
- **One embedding model per scope.** Model id and dimensions are part of the scope, so one table or collection can hold several models if every query filters by scope. Index dimensions may be fixed per column or collection. Plan for one table per dimension, or a dimension column with a partial index.
- **Approximate search can miss.** HNSW and IVF are approximate. A semantic cache that misses sometimes is acceptable; one that returns the wrong answer is not. Always re-check the threshold on the score you read back.

## Package naming and layout (suggested, PLANNED)

- One package per database: `Semdis.Storage.PostgreSql`, `Semdis.Storage.CosmosDb`, `Semdis.Storage.MongoDb`, `Semdis.Storage.Redis`, `Semdis.Storage.Qdrant`. The pattern is `Semdis.Storage.<Db>`.
- Each package references `Semdis.Abstractions` only. It must not reference `Semdis.InMemory` or `Semdis`, so users do not pull in engines they do not use.
- Follow the repo rules: namespace equals folder, one `Constants/<Db>Constants.cs`, public types behind interfaces in an `Interfaces/` folder, an abstract `<Concept>Base` for any extension point you add, `sealed` only for value or result types.
- A shared `Semdis.Storage.Testing` package with a conformance suite (see the test checklist) would keep every provider honest. It is also PLANNED.

## A minimal sketch

This compiles against the current interfaces (it was built against the repo) but every method is a stub. It shows the shape: take what you need in the constructor, implement the members, hand the store to `SemdisCache`.

```csharp
using Semdis;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

public class PgVectorStore(float similarityThreshold) : ISemdisStore
{
    public float SimilarityThreshold { get; } = similarityThreshold;
    public int Count => throw new NotSupportedException("Remote stores may return an approximate count.");
    public long EstimatedBytes => 0;

    public CacheEntry Store(CacheScope scope, string question, CachedResponse response,
        ReadOnlySpan<float> embedding, CacheEntryOptions? options = null)
        => throw new NotImplementedException();

    public StoreResult TryStore(CacheScope scope, string question, CachedResponse response,
        ReadOnlySpan<float> embedding, CacheEntryOptions? options = null)
        => throw new NotImplementedException("StoreResult has an internal constructor today.");

    public CacheLookupResult FindExact(CacheScope scope, string question) => CacheLookupResult.Miss;
    public CacheLookupResult FindSimilar(CacheScope scope, ReadOnlySpan<float> embedding)
        => FindSimilar(scope, embedding, SimilarityThreshold);
    public CacheLookupResult FindSimilar(CacheScope scope, ReadOnlySpan<float> embedding, float threshold)
        => CacheLookupResult.Miss;
    public long GetScopeVersion(CacheScope scope) => 0;
    public bool Remove(Guid entryId) => false;
    public int RemoveScope(CacheScope scope) => 0;
    public int RemoveByTag(CacheScope scope, string tag) => 0;
    public int Compact() => 0;
}

// Wiring by hand (there is no UseStore on the builder yet):
ISemdisCache cache = new SemdisCache("faq", new PgVectorStore(0.9f), embedder);
```

`SemdisCache` has a public constructor `SemdisCache(string name, ISemdisStore store, IEmbedder embedder)` for exactly this (`src/Semdis/SemdisCache.cs`). The wiring path through DI is described next.

## How to wire it in today

| Route | Works for | Catch |
|---|---|---|
| `new SemdisCache(name, store, embedder)` | Plain apps, tests, benchmarks | You build the embedder yourself and skip the builder, options validation and named-cache registry |
| Replacement `ICacheComposer` registered before `AddSemdis` | DI apps | Re-implement `CacheComposer`. It must return a concrete `SemdisCache` (`src/Semdis/Composition/CacheComposer.cs`) |
| Non-DI `SemdisCache.Create(...)` | Not usable | It always runs `new CacheComposer()`, so it always builds the in-memory store |

> **PLANNED - not built yet:** a first-class `UseStore(Func<ComponentContext, ISemdisStore>)` on `ISemdisCacheBuilder`, a store slot in `IComponentRegistry`, and a composer that skips `InMemoryStore` when a store is supplied. The exact shape is **not decided**. The owner will decide it together with the engine redesign.

Provider settings (connection string, table name) can be read today through `ConfigureComponent<TOptions>(sectionName)`, which binds `Semdis:Caches:{name}:Components:{section}` and is read inside a factory with `ComponentContext.GetComponentOptions<T>()` (`src/Semdis/Interfaces/ISemdisCacheBuilder.cs`). That is the closest existing seam for provider options.

## Version tokens (the hard part)

Why they exist: while a slow model call is in flight, someone may invalidate the scope. When the late answer arrives, the facade passes the version it saw before the call as `ExpectedScopeVersion`. If the version has moved, the store must refuse to save it (`RejectedStaleScope`). Without this, deleted or outdated answers come back to life.

In `InMemoryStore` the version is a per-process counter with a "floor" so that a re-created partition never has a version below one already handed out. A database provider needs:

1. A **durable** per-scope counter that survives restarts and is shared by all nodes.
2. An **atomic** "check the counter and insert" step (one transaction, one script, or one conditional write).
3. A bump on `RemoveScope`, `RemoveByTag` (even when nothing matched) and a successful `Remove`.
4. A defined answer for a scope that has no counter yet (the in-memory floor logic returns a floor value).

## Gaps in the repo today

Be honest about these before you promise a provider. They are facts about the current code.

1. **The store contract is synchronous.** No async methods, no cancellation. The chat middleware calls the store through a `Sync(...)` helper that only measures elapsed time after the call, and runs `TryStore` on `Task.Run` (`src/Semdis.Extensions.AI/Runtime/ChatProbeRunner.cs`, `ObserveSession.cs`). A network store would block threads and could overrun its deadline. A real provider probably needs an async store contract. None exists and none is designed.
2. **No builder or composer hook.** See the wiring table above. `Semdis` also references `Semdis.InMemory` directly (`src/Semdis/Semdis.csproj`), so every app pulls the in-memory engine.
3. **`StoreResult` cannot be constructed outside Abstractions.** Its constructor is `internal`. `Semdis.Abstractions` exposes internals only to `Semdis.InMemory` and `Semdis.InMemory.Tests` (`src/Semdis.Abstractions/Semdis.Abstractions.csproj`). `CacheEntryTooLargeException(long, long)` has the same problem. A public factory method or a different result contract is needed.
4. **`CacheEntry` carries in-memory fields.** Its public constructor requires a monotonic expiry timestamp, a canonical key and a normalized `float[]`. A provider can fabricate them, but they are noise for a database.
5. **Shared helpers are missing.** Embedding validation lives in `Semdis.InMemory`. Unit normalization is an in-memory convention. Each provider would copy them.
6. **Scope versions are per process.** See the section above.
7. **No conformance tests.** The store behaviours are asserted in `tests/Semdis.InMemory.Tests` against `InMemoryStore` directly (for example scope isolation, TTL, removal and late-response tests). Nothing runs the same checks against any `ISemdisStore`.
8. **Limits options are in-memory ideas.** `MaxEntries`, `MaxBytes` and `MaxEntryBytes` (`SemdisLimitsOptions`) are an in-memory budget presented as general options. A provider may ignore them; say so.

## What is in-memory-specific today

| Piece | Used by | A database store |
|---|---|---|
| `IVectorIndex`, `IVectorIndexFactory` | `InMemoryStore` only (through `InMemoryStoreComponents`) | Does not use them. Its own index is the database index |
| `IEvictionPolicy`, `ISizeEstimator` | `InMemoryStore` only | Does not use them. Uses database TTL and quotas |
| `IMatchGuard`, `IQuestionNormalizer` | `InMemoryStore` only | May reuse them. The normalizer must be applied for exact keys. The guard needs the candidate entry |
| `InMemoryStoreOptions` | `CacheComposer` maps `SemdisCacheOptions` into it | There is no provider-neutral store options type |

## Test checklist for a provider

No shared suite exists yet. Until it does, copy the in-memory behaviours into your provider's tests. Each line is a test you should have.

- [ ] Two scopes never see each other's entries (tenant, authorization scope, knowledge revision, request context, model, dimensions).
- [ ] Exact hit returns similarity 1 and `CacheMatchKind.Exact`; the same canonical key replaces the old entry.
- [ ] Case, whitespace and Unicode form behave as the chosen `ExactMatchMode` says.
- [ ] Semantic hit returns the best entry at or above the threshold; one below it is a miss; the boundary is inclusive.
- [ ] A bad threshold (0, negative, above 1) throws `ArgumentOutOfRangeException`.
- [ ] Wrong-length, NaN, infinite and zero vectors are rejected with `ArgumentException`.
- [ ] An expired entry is never returned, by exact or semantic lookup.
- [ ] `RemoveByTag` removes only that tag in that scope and always bumps the version.
- [ ] `RemoveScope` bumps the version even for an empty or unknown scope.
- [ ] `TryStore` with a stale `ExpectedScopeVersion` returns `RejectedStaleScope` and stores nothing.
- [ ] Concurrent store and invalidate never lets a stale write win.
- [ ] `Remove(Guid)` returns false for an unknown id.
- [ ] `Compact()` returns the number of expired entries removed.
- [ ] A restart keeps entries (if the provider is durable) and the version never goes backwards.

## Related

- [Extending Semdis](README.md)
- [Indexes and algorithms](indexes-and-algorithms.md) for what an in-memory index must do
- [Servers and hosting](servers-and-hosting.md), which needs a shared store to scale out
- [Components: cache engine](../components/cache-engine/README.md)
- [Components: abstractions](../components/abstractions/README.md)
- [Code flow](../code-flow/README.md)
- [Decisions](../decisions/README.md)
