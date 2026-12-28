# Components: Abstractions

**What this is:** a tour of `Semdis.Abstractions`, the package that holds every contract in Semdis: the interfaces, the result types, the scope type, the store factory types and three base classes. Its only dependency is `System.Numerics.Tensors`, which `EmbeddingValidator` uses (see `src/Semdis.Abstractions/Semdis.Abstractions.csproj`). Read it when you want to know what a store, index, embedder or eviction policy must do, or before you write a new provider. The engine that implements most of these contracts is described in [the cache engine page](../cache-engine/README.md).

## Why a contracts package

Everything else depends on this package, and this package depends on no other Semdis package. That gives three benefits:

- A new storage provider (for example a database-backed store) references only `Semdis.Abstractions`. It does not pull in the in-memory engine.
- The DI package, the chat middleware and the engine talk through the same interfaces, so each can be replaced alone.
- Tests can fake any part.

> **Status:** the seam for storage providers is built, and `ISemdisStore` is asynchronous ([ADR 0014](../../decisions/0014-async-store-contract.md), in `0.1.0-preview.2`): a provider implements `ISemdisStore`, wraps it in an `ISemdisStoreFactory` and registers it with `UseStore`. Two stores implement it: `InMemoryStore` and the PostgreSQL store with pgvector (`Semdis.Storage.PostgreSql`). See [storage providers](../../extending/storage-providers.md).

![Map of the contracts in Semdis.Abstractions: app-facing cache, engine parts and experimental plug-ins](../../assets/images/components/abstractions-contracts-map.svg)

*Figure 1. The three groups of contracts. `InMemoryStore` implements `ISemdisStore`; other providers are planned (dashed). The factory contracts (`ISemdisStoreFactory` and friends, in the Stores group below) are not in the picture.*

## Folder layout and namespaces

Each namespace follows its folder. Public types sit behind interfaces, and all interfaces live in `Interfaces/`.

| Folder (under `src/Semdis.Abstractions/`) | Namespace | Holds |
|---|---|---|
| `Interfaces/` | `Semdis.Abstractions.Interfaces` | All 17 interfaces |
| `Caching/` | `Semdis.Abstractions.Caching` | `CacheEntryOptions`, `CacheSeed`, `SemdisScopedCacheExtensions` |
| `Embeddings/` | `Semdis.Abstractions.Embeddings` | `EmbedderIdentity`, `EmbeddingValidator` |
| `Eviction/` | `Semdis.Abstractions.Eviction` | `EvictionPolicyBase` |
| `Indexing/` | `Semdis.Abstractions.Indexing` | `VectorMatch` |
| `Matching/` | `Semdis.Abstractions.Matching` | `ExactMatchMode`, `MatchCandidate`, `QuestionNormalizerBase`, `UnicodeQuestionNormalizer`, `OrdinalQuestionNormalizer`, `QuestionNormalizerFactory` (and the internal `QuestionKey`) |
| `Results/` | `Semdis.Abstractions.Results` | `CacheEntry`, `CachedResponse`, `CachedSource`, `CachedSourceSpan`, `CacheLookupResult`, `CacheMatchKind`, `StoreResult`, `StoreStatus`, `StoreStats`, `CacheSeedResult`, `CacheSeedRejection`, `CacheEntryTooLargeException`, `CacheEntryRefusedException` |
| `Scoping/` | `Semdis.Abstractions.Scoping` | `CacheScope`, `SemdisScope` |
| `Sources/` | `Semdis.Abstractions.Sources` | `SourcePolicyContext`, `SourceDecision`: what an `ISourcePolicy` gets and returns. `CachedSourceMapperExtensions`: `MapAll` for several documents |
| `Stores/` | `Semdis.Abstractions.Stores` | `StoreCapabilities`, `StoreSettings`, `StoreCreationContext`, `SemdisStoreFactoryBase` |
| `Constants/` | `Semdis.Abstractions.Constants` | `AbstractionsConstants` (internal) |

All constants for this package are in one file, `src/Semdis.Abstractions/Constants/AbstractionsConstants.cs`. It is `internal static` and has groups for limits, fingerprint, messages, buffers, defaults and diagnostics. It is internal on purpose, so only code that has been granted access can read it. The csproj grants `Semdis.InMemory` and `Semdis.InMemory.Tests` that access with `InternalsVisibleTo`.

The public API is also tracked in `src/Semdis.Abstractions/PublicAPI.Shipped.txt` and `PublicAPI.Unshipped.txt`, so an accidental public change shows up as a build warning.

## The interfaces

All live in `src/Semdis.Abstractions/Interfaces/`.

### Five groups of contracts

The interfaces fall into five groups: what the app calls, the engine parts (the seam where a store provider plugs in), a rule the app can add, a helper for its own types, and experimental plug-ins that live inside the in-memory engine.

| Group | Interfaces | Used by |
|---|---|---|
| App-facing cache | `ISemdisCacheProvider`, `ISemdisCache`, `ISemdisScopedCache` | Application code and the chat middleware |
| Engine parts | `ISemdisCacheEngine`, `ISemdisStore`, `ISemdisStoreFactory`, `ISemdisStoreDecorator`, `IEmbedder` | The hosting package that wires a named cache together |
| Rules of the application | `ISourcePolicy` | The cache, before it saves an answer with sources |
| Help for the application | `ICachedSourceMapper<T>` | Your own code, to turn a search result into a `CachedSource` |
| Store plug-ins (experimental) | `IVectorIndexFactory`, `IVectorIndex`, `IMatchGuard`, `IEvictionPolicy`, `ISizeEstimator`, `IQuestionNormalizer`, `IQuestionNormalizerFactory` | The in-memory engine; a provider can reuse the normalizer |

### App-facing cache

| Interface | What it is for |
|---|---|
| `ISemdisCacheProvider` | Finds a cache by name: `Names`, `GetCache(name)`, `TryGetCache(name, out cache)`. |
| `ISemdisCache` | One named cache: `Name`, `ForScope(SemdisScope)`, `CompactAsync` and `RemoveTenantAsync(tenantId)`, which removes every answer of a tenant over all its scopes, if the store supports it ([which do](../../guides/privacy-and-isolation.md#erase-a-tenant)). |
| `ISemdisScopedCache` | The cache bound to one scope. `GetAsync`, `SetAsync`, `SetManyAsync` ([loads many answers](../hosting-and-di/README.md#loading-known-answers)), `GetOrCreateAsync<TState>`, `RemoveAsync(entryId)` (removes the entry only if it belongs to the handle's scope; another scope's id returns `false` and changes nothing), `RemoveByTagAsync`, `InvalidateScopeAsync`, and `GetScopeVersionAsync`. Every method takes a `CancellationToken`. |

`SemdisScopedCacheExtensions.GetOrCreateAsync` (in `Caching/`) is a small overload for factories that need no state. It forwards to the stateful method with a static lambda so it does not allocate a closure.

Once the factory of `GetOrCreateAsync` returns, its answer is always returned: the write ignores the caller's cancellation, and a store failure only means the answer is not cached. A store or embedder that fails before that is a miss: the factory runs, and its answer is not stored ([when the cache fails](../hosting-and-di/README.md#when-the-cache-fails)). `SetAsync` still throws when the store fails, because storing is what its caller asked for. Both read the scope version before other store work, unless `CacheEntryOptions.ExpectedScopeVersion` is supplied; a supplied version is used as it is and not read again (`src/Semdis/SemdisScopedCache.cs`). A cache can let concurrent identical misses [share one factory call](../hosting-and-di/README.md#sharing-concurrent-misses).

### Engine parts

| Interface | Members | Notes |
|---|---|---|
| `ISemdisCacheEngine` | `Name`, `Store` (`ISemdisStore`), `Embedder` (`IEmbedder`) | One named cache's pair of store and embedder. `KeepsSources` says whether it saves sources; a cache that wraps another one must pass it on. The class `SemdisCache` in `src/Semdis/SemdisCache.cs` implements both this and `ISemdisCache`. |
| `IEmbedder` | `Identity` (`EmbedderIdentity`), `EmbedAsync(text, ct)` returning `ValueTask<ReadOnlyMemory<float>>` | Turns text into a vector. Implementations live outside this package. |
| `ISemdisStore` | See below | The seam a storage provider implements. |
| `ISemdisStoreFactory` | `Capabilities` (`StoreCapabilities`), `Create(StoreCreationContext)` | Builds the store of one named cache and says what that store supports. Experimental. See below. |
| `ISemdisStoreDecorator` | `Decorate(StoreCreationContext, StoreCapabilities, ISemdisStore)` | Wraps the store of every cache right after it is created, for example to measure it. Experimental. See [store decorators](../hosting-and-di/README.md#store-decorators). |

`ISemdisStore` is fully asynchronous. Every operation returns a `ValueTask`, takes embeddings as `ReadOnlyMemory<float>` and ends with a `CancellationToken`. Members, all taking a `CacheScope` unless noted:

- Property: `SimilarityThreshold` (configuration, so it stays synchronous).
- Stats: `GetStatsAsync(ct)` returns a `StoreStats` (`EntryCount`, `EstimatedBytes`). It replaces the old `Count` and `EstimatedBytes` properties.
- Write: `StoreAsync(...)` (throws when the entry is too large), `TryStoreAsync(...)` (returns a `StoreResult` instead).
- Read: `FindExactAsync(scope, question)` and `FindSimilarAsync(scope, embedding, threshold = null)`. A `null` threshold means `SimilarityThreshold`.
- Read several: `FindCandidatesAsync(scope, embedding, count, threshold = null)`. See [several candidates](#several-candidates).
- Invalidate: `GetScopeVersionAsync`, `RemoveAsync(scope, entryId)` (the only remove: it removes the entry only if it belongs to `scope`), `RemoveScopeAsync`, `RemoveByTagAsync`, `RemoveTenantAsync(tenantId)` (every scope of a tenant; the default implementation throws `NotSupportedException`), and `CompactAsync` (no scope).

`InMemoryStore` implements this contract and also keeps its own synchronous, span-based methods (`Store`, `FindExact`, `Remove(Guid)` and so on) for callers that hold the concrete type. See the [cache engine page](../cache-engine/README.md).

Use `EmbeddingValidator` (below) and `QuestionNormalizerFactory` so every store rejects the same vectors and matches the same questions.

### Several candidates

`FindCandidatesAsync` returns up to `count` semantic hits, best first. Use it when something after the lookup can refuse a match and the next one may do, or to see how close a miss was.

```csharp
foreach (CacheLookupResult match in await store.FindCandidatesAsync(scope, vector, count: 3, threshold: 0.5f, ct))
{
    if (match.Similarity < store.SimilarityThreshold)
    {
        break; // a near miss: it tells how close the cache came, and is not an answer
    }

    if (await IsSameQuestionAsync(question, match.Entry!.Question))
    {
        return match.Entry.Response.Text;
    }
}
```

- **Every result passed the checks of a single match:** same scope, not expired, not removed, and only the sources the cache saves.
- **A result below the threshold still has `IsHit` set.** You only get one when you ask for a lower threshold, and then you must compare the scores yourself.
- **Ask for a few.** The flat scan, PostgreSQL and the stores that rank in the database find them in one search. Qdrant then reads the content of each one with its own request. With the two-step and HNSW indexes each one costs a search, and writes to the scope wait meanwhile. Nothing limits the number: 1,000 candidates from a scope with 6,000 entries can take a second or more there.
- **You can get fewer than there are.** The default implementation returns the result of `FindSimilarAsync` alone. A store of your own, or a decorator that does not pass the call on, therefore gives one, and its own checks are never skipped.

### Store factory types (`Stores/`)

| Type | What it is |
|---|---|
| `ISemdisStoreFactory` | `Capabilities` and `Create(StoreCreationContext)`. One factory can build the store of many caches. |
| `StoreCapabilities` | A `[Flags]` enum: `SemanticSearch`, `ExactMatch`, `Tags`, `TimeToLive`, `ScopeVersions`, `SizeLimits`, `ComponentOverrides`, `Sources`, `TenantRemoval`, and `Baseline` (`SemanticSearch`, `ExactMatch` and `ScopeVersions` together, which every store must report). |
| `StoreSettings` | A sealed record with the cache settings a store needs: `SimilarityThreshold`, `ExactMatch`, `TimeToLive`, `MaxEntries`, `MaxBytes`, `MaxEntryBytes`, `MaxTenantShare`, and `KeepSources`. It exists so a provider needs only this package, not `Semdis`. |
| `StoreCreationContext` | A record: `CacheName`, `Settings`, `Embedder` (model id and vector length), `Services` (null without DI) and `TimeProvider`. It is not sealed: the `Semdis` package derives `ComposedStoreCreationContext` from it to pass in-memory component overrides. |
| `SemdisStoreFactoryBase` | The template class (see below). |

All of these are `[Experimental("SEMDIS001")]`.

### Store plug-ins (experimental)

These are the replaceable parts inside the in-memory engine. They are marked `[Experimental("SEMDIS001")]` (see [below](#experimental-semdis001)).

| Interface | Job | Members |
|---|---|---|
| `IQuestionNormalizer` | Turns a question into its canonical key, for exact matching | `KeyComparer`, `IsCanonical(span)`, `Canonicalize(string)`, `CanonicalizeInto(span, destination)` |
| `IQuestionNormalizerFactory` | Creates the normalizer for an `ExactMatchMode` | `Create(mode)` |
| `IVectorIndex` | Stores unit vectors by slot and finds the best matches | `Dimensions`, `Count`, `Add`, `Replace`, `RemoveAt`, `Clear`, `TryFindBest`, `FindBest` (has a default) |
| `IVectorIndexFactory` | Creates one index per scope | `Create(dimensions)` |
| `IMatchGuard` | Last check on the best candidate, or on each one when several are asked for | `Accept(in MatchCandidate)` |
| `IEvictionPolicy` | Decides which entry to drop when the cache is full | `ObservesAccess`, `Length`, `OnAdded`, `OnAccessed`, `TryTakeVictim`, `Compact` |
| `ISizeEstimator` | Estimates an entry's bytes for the size limit | `Estimate(question, canonicalKey, response, dimensions, tags, hasExpiry)` |

Why a vector index takes `expiresAtTimestamps` and `now` in `TryFindBest`: the index skips expired entries while it scans, so an expired entry can never win. See [the cache engine page](../cache-engine/README.md#flat-index-and-scorer).

The engine does not trust plug-in answers. It re-checks the slot range, the score and the expiry on whatever `TryFindBest` and `FindBest` return (`src/Semdis.InMemory/InMemoryStore.cs`, `FindSimilarCore` and `FindCandidates`).

## Base classes (template pattern)

For the three extension points that have shared behaviour, the package ships an abstract base class named `<Concept>Base`. The base class holds the boring part so a new implementation only writes the interesting part.

| Base class | File | What it gives you |
|---|---|---|
| `QuestionNormalizerBase` | `Matching/QuestionNormalizerBase.cs` | Implement `KeyComparer`, `IsCanonical` and `CanonicalizeInto`. The virtual `Canonicalize(string)` returns the same string when it is already canonical. Otherwise it allocates a buffer of at least 16 chars, calls `CanonicalizeInto`, and doubles the buffer when `CanonicalizeInto` returns a negative number. It gives up with `InvalidOperationException` after 8 growth retries. |
| `SemdisStoreFactoryBase` | `Stores/SemdisStoreFactoryBase.cs` | Implement `Capabilities` and `CreateStore(context)`. The public `Create` checks that the context is not null and throws a plain `InvalidOperationException` that names the factory and the cache when `CreateStore` returns `null`. |
| `EvictionPolicyBase` | `Eviction/EvictionPolicyBase.cs` | `ObservesAccess` is `false` by default and `OnAccessed` is a no-op. You implement `Length`, `OnAdded`, `TryTakeVictim` and `Compact`. |

`QuestionNormalizerBase`, `SemdisStoreFactoryBase` and `EvictionPolicyBase` are all `[Experimental("SEMDIS001")]`. The shipped subclasses are `OrdinalQuestionNormalizer` and `UnicodeQuestionNormalizer` (in `Semdis.Abstractions.Matching`, with `QuestionNormalizerFactory`) and `ClockEvictionPolicy` (in `Semdis.InMemory`). To add your own, see [the extending section](../../extending/README.md).

Why `ObservesAccess` exists: calling a policy on every cache hit costs time. A policy like CLOCK only needs a flag on the entry, so it returns `false` and the engine skips the call.

## Results and statuses

Folder: `src/Semdis.Abstractions/Results/`.

| Type | Kind | Meaning |
|---|---|---|
| `CacheEntry` | sealed class | One cached item. Public: `Id`, `Scope`, `Question` (exactly as supplied), `Response`, `Embedding` (a span over the stored unit-length copy; empty for an entry a provider built), `Tags`, `ExpiresAt` (`DateTimeOffset?`, for display), `CreatedAt` (`DateTimeOffset?`, see [below](#what-an-answer-cost-and-when-it-was-stored)), and the in-memory-only members `EstimatedBytes`, `IsReferenced`, `IsRemoved`, `MarkReferenced()`, `TryClearReferenced()`. A provider builds one with the public constructor `CacheEntry(id, scope, question, response, tags, expiresAt)`. |
| `CachedResponse` | sealed class | The answer `Text` and its `Sources`. Without an answer (`HasAnswer` is `false`) it is only a list of sources. `Usage` is what the answer cost, and `WithUsage` sets it. `SerializeSources` and `TryRestore` are for stores. |
| `CachedSource` | sealed record | A document an answer came from: `Id`, and optionally `Uri`, `Title`, `Version`, `Passage`, `Citations` and `Metadata`. A cache saves the parts its [settings](../configuration/README.md#semdissourceoptions-sources) allow. `RemovalTag` is the tag an entry carries for it. |
| `TokenUsage` | sealed record | The tokens of the provider call that made an answer: `InputTokens` and `OutputTokens`, each `null` when the provider did not say. `Serialize` and `Deserialize` are for stores. |
| `CacheLookupResult` | readonly struct | `Entry`, `MatchKind`, `Similarity`, `IsHit`. `CacheLookupResult.Miss` is `default`. Built with `ExactHit(entry)` (similarity 1) or `SemanticHit(entry, similarity)`. |
| `CacheMatchKind` | enum | `None = 0`, `Exact = 1`, `Semantic = 2`. |
| `StoreResult` | readonly struct | `Status`, `Entry`, `EstimatedBytes`, `IsStored` (true when `Entry` is not null). A store builds it with the factories `Stored(entry, bytes)`, `Replaced(entry, bytes)`, `RejectedTooLarge(bytes)` and `RejectedStaleScope(bytes)`. `default(StoreResult)` has status `None` and is not a success. |
| `StoreStatus` | enum | `None = -1`, `Stored = 0`, `Replaced = 1`, `RejectedTooLarge = 2`, `RejectedStaleScope = 3`, `RejectedByPolicy = 4`. |
| `StoreStats` | readonly record struct | `EntryCount` and `EstimatedBytes`, returned by `GetStatsAsync`. A remote store may return approximations. |
| `CacheEntryTooLargeException` | sealed exception | Thrown by `StoreAsync` (not `TryStoreAsync`) when the entry is over the per-entry cap. Has `EstimatedBytes` and `LimitBytes`. Its `(long, long)` constructor is public, so a provider can throw it. |
| `CacheEntryRefusedException` | sealed exception | Thrown by `StoreAsync` (not `TryStoreAsync`) when a rule of the cache, such as its source policy, refuses the entry. |

Why these are `sealed` or structs: they are plain data. Nothing should subclass them, and structs for the lookup and store results mean a hit or a miss allocates nothing. Behaviour that people may want to change is behind an interface instead.

Some members of `CacheEntry` are `internal` on purpose: the engine constructor with the canonical key and normalized vector, `CanonicalKey`, `ExpiresAtTimestamp`, `Vector`, `TagArray`, `IsExpired(now)` and the `Removed` flag. They are engine bookkeeping, and only `Semdis.InMemory` can see them.

`EmbeddingValidator` (`Embeddings/`, static) is shared by every store: `GetValidatedNorm(embedding, dimensions, paramName)` rejects a wrong length, NaN, infinity and a zero or subnormal norm, and `CreateNormalizedCopy(...)` returns the unit-length copy the in-memory store keeps.

### What an answer cost, and when it was stored

Give an answer its usage when you store it, and every hit can say what it saves:

```csharp
await scoped.SetAsync(question, new CachedResponse(text).WithUsage(new TokenUsage { InputTokens = 812, OutputTokens = 96 }));

CacheLookupResult result = await scoped.GetAsync(question);
TokenUsage? saved = result.Entry?.Response.Usage;
DateTimeOffset? storedAt = result.Entry?.CreatedAt;
```

- **`Usage` is kept by every store in this repository.** It is `null` when the answer was stored without it, also when that answer replaced one that had it: a hit never tells the cost of another answer. The [chat middleware](../chat-middleware/README.md#how-many-tokens-a-hit-saved) sets it for you.
- **`CreatedAt` works with every store in this repository**, also for entries that are in a database already. It is read from the entry id, a version 7 UUID that starts with the time, to the millisecond and by the clock of the store. It is `null` when a store of your own gives other ids.

### What each store status means

| Status | When it happens |
|---|---|
| `Stored` | New entry added. |
| `Replaced` | An entry with the same canonical key in the same scope existed and was swapped for the new one. |
| `RejectedTooLarge` | Estimated size is over the per-entry cap. The cache is unchanged. |
| `RejectedStaleScope` | The `ExpectedScopeVersion` you passed no longer matches. The scope was invalidated while you were computing the answer. |

`StoreAsync(...)` returns a `CacheEntry` and throws instead of returning a rejection. `InMemoryStore` also rejects `ExpectedScopeVersion` there with an `ArgumentException`, because it cannot report staleness. Use `TryStoreAsync` for late-write protection (`src/Semdis.InMemory/InMemoryStore.cs`).

### Late-write protection in practice

1. Call `GetScopeVersionAsync(scope)` (or `GetScopeVersionAsync()` on the scoped cache) before you call the LLM.
2. Call the LLM.
3. Pass the number as `CacheEntryOptions.ExpectedScopeVersion` to `TryStoreAsync`.
4. If someone invalidated the scope in between, you get `RejectedStaleScope` and stale data is not put back.

## Options for one entry

`CacheEntryOptions` (`Caching/CacheEntryOptions.cs`) has three init-only properties:

| Property | Meaning |
|---|---|
| `TimeToLive` | Overrides the store's default lifetime. `null` uses the store default. `Timeout.InfiniteTimeSpan` means never expire. |
| `Tags` | Labels for `RemoveByTagAsync`. At most `CacheEntryOptions.MaxTags` (16) distinct tags, each 1 to `MaxTagLength` (128) chars. |
| `ExpectedScopeVersion` | The version token described above. |

`Validate(paramName)` checks the tags and time to live and throws the same `ArgumentException` or `ArgumentOutOfRangeException`, with the same message, that the in-memory store throws from `Store` and `TryStore`. The scope handle's `SetAsync` and `GetOrCreateAsync` call it first, so invalid options fail before the embedding and before the caller's factory (a paid model call) runs, instead of losing the answer when it is stored. The in-memory store keeps its own copy of the checks (the engine is frozen, see [ADR 0007](../../decisions/0007-core-engine-frozen-until-redesign.md)); a test in `tests/Semdis.Tests/OptionsValidationBeforeWorkTests.cs` keeps the two in step.

## CacheScope and its fingerprint

A scope says whose data this is and which embedding space it lives in. Two questions only ever match each other if their scopes are equal.

`CacheScope` (`Scoping/CacheScope.cs`) is a sealed class with six required, immutable fields:

| Field | Why it is in the scope |
|---|---|
| `TenantId` | Keeps one customer's answers away from another's. |
| `AuthorizationScope` | Keeps answers computed for one permission level away from other levels. |
| `KnowledgeRevision` | A new version of your documents or prompts starts a fresh partition. |
| `RequestContext` | Any other context that changes the right answer. |
| `EmbeddingModel` | Vectors from different models cannot be compared. |
| `EmbeddingDimensions` | Vectors of different length cannot be compared. Must be greater than zero. |

The five text fields reject null, empty and white-space values, and text with an unpaired UTF-16 surrogate. Equality is ordinal over all six fields, and the hash code is computed once and cached.

`SemdisScope` (`Scoping/SemdisScope.cs`) is the app-facing version with only the first four fields. `SemdisScope.Bind(EmbedderIdentity)` adds the embedder's `ModelId` and `Dimensions` and returns a `CacheScope`. That way an app never forgets to separate vectors from different models.

### Fingerprint

`CacheScope.Fingerprint` is a stable text id of the scope. The format is `v1:` followed by a lowercase hex SHA-256. The hash input is:

1. The domain string `Semdis.CacheScope\0v1\0`.
2. Each of the five text fields, in the order above, as a little-endian 4-byte length of its UTF-8 bytes followed by those bytes.
3. The dimensions as a little-endian 4-byte integer.

The length prefix keeps `("ab","c")` different from `("a","bc")`. It is computed lazily and cached. The constants are in `AbstractionsConstants.Fingerprint`.

`CacheScope.FingerprintOfTenant(tenantId)` does the same for a tenant alone: `t1:` followed by the SHA-256 of `Semdis.Tenant\0v1\0` and the UTF-8 bytes of the id. A database store keeps it with each entry, to find the entries of a tenant ([ADR 0032](../../decisions/0032-erasing-a-tenant-refuses-first-and-deletes-after.md)).

Why it matters: object ids and version tokens only mean something inside one process. The fingerprint is the only thing that identifies a scope across processes. A future networked store or server would use it as the scope key.

## Experimental SEMDIS001

Fifteen types are marked `[Experimental("SEMDIS001")]`: `IVectorIndex`, `IVectorIndexFactory`, `IMatchGuard`, `IEvictionPolicy`, `ISizeEstimator`, `IQuestionNormalizer`, `IQuestionNormalizerFactory`, `QuestionNormalizerBase`, `EvictionPolicyBase`, `ISemdisStoreFactory`, `SemdisStoreFactoryBase`, `StoreCapabilities`, `StoreSettings`, `StoreCreationContext` and `ISemdisStoreDecorator`. The id string lives in `AbstractionsConstants.Diagnostics.ExperimentalId`. In the `Semdis` package, `IEmbedderDecorator` has the same mark.

What it means for you:

- These are the plug-in contracts for the engine. They may change in any release. [STABILITY.md](../../../STABILITY.md#experimental-apis) says which of them lose the mark, and when.
- Using one produces compiler error `SEMDIS001` until you opt in, either with `#pragma warning disable SEMDIS001` or `<NoWarn>$(NoWarn);SEMDIS001</NoWarn>` in your project.
- The stable contracts are `ISemdisStore`, the app-facing cache interfaces and the result types. Build providers against `ISemdisStore` when you want the most stable seam.

## Rules this package follows

- Namespaces match folders.
- Constants live in one file, `Constants/AbstractionsConstants.cs`.
- Public types are behind interfaces in `Interfaces/`. Template classes are `<Concept>Base`.
- `sealed` only on value and result types, exceptions and equality records, plus a short allowlist of internal engine bookkeeping types (`CacheEntry`, `CachedResponse`, `CacheScope`, `SemdisScope`, `CacheEntryTooLargeException` here). The rule is enforced by `tests/Semdis.Architecture.Tests/StructureRulesTests.cs`.
- `internal` only for constants and engine bookkeeping.

The rules are checked by the tests in `tests/Semdis.Architecture.Tests/` (`ArchitectureRulesTests.cs` and `StructureRulesTests.cs`). See [the engineering section](../../engineering/README.md).

## Related

- [Cache engine deep dive](../cache-engine/README.md)
- [Hosting and DI](../hosting-and-di/README.md)
- [Chat middleware](../chat-middleware/README.md)
- [Extending Semdis](../../extending/README.md)
- [Overview](../../overview/README.md)
- [Decisions](../../decisions/README.md)
