# Components: Abstractions

**What this is:** a tour of `Semdis.Abstractions`, the package that holds every contract in Semdis: the interfaces, the result types, the scope type, the store factory types and three base classes. It has no dependencies (see `src/Semdis.Abstractions/Semdis.Abstractions.csproj`). Read it when you want to know what a store, index, embedder or eviction policy must do, or before you write a new provider. The engine that implements most of these contracts is described in [the cache engine page](../cache-engine/README.md).

## Why a contracts package

Everything else depends on this package, and this package depends on nothing. That gives three benefits:

- A new storage provider (for example a database-backed store) references only `Semdis.Abstractions`. It does not pull in the in-memory engine.
- The DI package, the chat middleware and the engine talk through the same interfaces, so each can be replaced alone.
- Tests can fake any part.

> **Status:** the seam for storage providers is built: a provider implements `ISemdisStore`, wraps it in an `ISemdisStoreFactory` and registers it with `UseStore`. No database provider exists in the repo yet; the only store is `InMemoryStore`. See [storage providers](../../extending/storage-providers.md).

![Map of the contracts in Semdis.Abstractions: app-facing cache, engine parts and experimental plug-ins](../../assets/images/components/abstractions-contracts-map.svg)

*Figure 1. The three groups of contracts. `InMemoryStore` implements `ISemdisStore`; other providers are planned (dashed). The factory contracts (`ISemdisStoreFactory` and friends, in the Stores group below) are not in the picture.*

## Folder layout and namespaces

Each namespace follows its folder. Public types sit behind interfaces, and all interfaces live in `Interfaces/`.

| Folder (under `src/Semdis.Abstractions/`) | Namespace | Holds |
|---|---|---|
| `Interfaces/` | `Semdis.Abstractions.Interfaces` | All 13 interfaces |
| `Caching/` | `Semdis.Abstractions.Caching` | `CacheEntryOptions`, `SemdisScopedCacheExtensions` |
| `Embeddings/` | `Semdis.Abstractions.Embeddings` | `EmbedderIdentity` |
| `Eviction/` | `Semdis.Abstractions.Eviction` | `EvictionPolicyBase` |
| `Indexing/` | `Semdis.Abstractions.Indexing` | `VectorMatch` |
| `Matching/` | `Semdis.Abstractions.Matching` | `ExactMatchMode`, `MatchCandidate`, `QuestionNormalizerBase` |
| `Results/` | `Semdis.Abstractions.Results` | `CacheEntry`, `CachedResponse`, `CacheLookupResult`, `CacheMatchKind`, `StoreResult`, `StoreStatus`, `CacheEntryTooLargeException` |
| `Scoping/` | `Semdis.Abstractions.Scoping` | `CacheScope`, `SemdisScope` |
| `Stores/` | `Semdis.Abstractions.Stores` | `StoreCapabilities`, `StoreSettings`, `StoreCreationContext`, `SemdisStoreFactoryBase` |
| `Constants/` | `Semdis.Abstractions.Constants` | `AbstractionsConstants` (internal) |

All constants for this package are in one file, `src/Semdis.Abstractions/Constants/AbstractionsConstants.cs`. It is `internal static` and has groups for limits, fingerprint, messages, buffers, defaults and diagnostics. It is internal on purpose, so only code that has been granted access can read it. The csproj grants `Semdis.InMemory` and `Semdis.InMemory.Tests` that access with `InternalsVisibleTo`.

The public API is also tracked in `src/Semdis.Abstractions/PublicAPI.Shipped.txt` and `PublicAPI.Unshipped.txt`, so an accidental public change shows up as a build warning.

## The interfaces

All live in `src/Semdis.Abstractions/Interfaces/`.

### Three groups of contracts

The interfaces fall into three groups: what the app calls, the engine parts (the seam where a store provider plugs in), and experimental plug-ins that live inside the in-memory engine.

| Group | Interfaces | Used by |
|---|---|---|
| App-facing cache | `ISemdisCacheProvider`, `ISemdisCache`, `ISemdisScopedCache` | Application code and the chat middleware |
| Engine parts | `ISemdisCacheEngine`, `ISemdisStore`, `ISemdisStoreFactory`, `IEmbedder` | The hosting package that wires a named cache together |
| Store plug-ins (experimental) | `IVectorIndexFactory`, `IVectorIndex`, `IMatchGuard`, `IEvictionPolicy`, `ISizeEstimator`, `IQuestionNormalizer` | The in-memory engine |

### App-facing cache

| Interface | What it is for |
|---|---|
| `ISemdisCacheProvider` | Finds a cache by name: `Names`, `GetCache(name)`, `TryGetCache(name, out cache)`. |
| `ISemdisCache` | One named cache: `Name`, `ForScope(SemdisScope)` and `CompactAsync`. |
| `ISemdisScopedCache` | The cache bound to one scope. `GetAsync`, `SetAsync`, `GetOrCreateAsync<TState>`, `RemoveAsync(entryId)` (removes the entry only if it belongs to the handle's scope; another scope's id returns `false` and changes nothing), `RemoveByTagAsync`, `InvalidateScopeAsync`, and the `ScopeVersion` property. |

`SemdisScopedCacheExtensions.GetOrCreateAsync` (in `Caching/`) is a small overload for factories that need no state. It forwards to the stateful method with a static lambda so it does not allocate a closure.

### Engine parts

| Interface | Members | Notes |
|---|---|---|
| `ISemdisCacheEngine` | `Name`, `Store` (`ISemdisStore`), `Embedder` (`IEmbedder`) | One named cache's pair of store and embedder. The class `SemdisCache` in `src/Semdis/SemdisCache.cs` implements both this and `ISemdisCache`. |
| `IEmbedder` | `Identity` (`EmbedderIdentity`), `EmbedAsync(text, ct)` returning `ValueTask<ReadOnlyMemory<float>>` | Turns text into a vector. Implementations live outside this package. |
| `ISemdisStore` | See below | The seam a storage provider implements. |
| `ISemdisStoreFactory` | `Capabilities` (`StoreCapabilities`), `Create(StoreCreationContext)` | Builds the store of one named cache and says what that store supports. Experimental. See below. |

`ISemdisStore` members, all taking a `CacheScope`:

- Properties: `SimilarityThreshold`, `Count`, `EstimatedBytes`.
- Write: `Store(...)` (throws when the entry is too large), `TryStore(...)` (returns a `StoreResult` instead).
- Read: `FindExact(scope, question)`, `FindSimilar(scope, embedding)` and `FindSimilar(scope, embedding, threshold)`.
- Invalidate: `GetScopeVersion`, `Remove(entryId)` (store-wide), `Remove(scope, entryId)` (scope-checked), `RemoveScope`, `RemoveByTag`, `Compact`.

Embeddings pass in as `ReadOnlySpan<float>`, so the caller does not need to allocate an array.

### Store factory types (`Stores/`)

| Type | What it is |
|---|---|
| `ISemdisStoreFactory` | `Capabilities` and `Create(StoreCreationContext)`. One factory can build the store of many caches. |
| `StoreCapabilities` | A `[Flags]` enum: `SemanticSearch`, `ExactMatch`, `Tags`, `TimeToLive`, `ScopeVersions`, `SizeLimits`, `ComponentOverrides`, and `Baseline` (`SemanticSearch`, `ExactMatch` and `ScopeVersions` together, which every store must report). |
| `StoreSettings` | A sealed record with the cache settings a store needs: `SimilarityThreshold`, `ExactMatch`, `TimeToLive`, `MaxEntries`, `MaxBytes`, `MaxEntryBytes`. It exists so a provider needs only this package, not `Semdis`. |
| `StoreCreationContext` | A record: `CacheName`, `Settings`, `Embedder` (model id and vector length), `Services` (null without DI) and `TimeProvider`. It is not sealed: the `Semdis` package derives `ComposedStoreCreationContext` from it to pass in-memory component overrides. |
| `SemdisStoreFactoryBase` | The template class (see below). |

All of these are `[Experimental("SEMDIS001")]`.

### Store plug-ins (experimental)

These are the replaceable parts inside the in-memory engine. They are marked `[Experimental("SEMDIS001")]` (see [below](#experimental-semdis001)).

| Interface | Job | Members |
|---|---|---|
| `IQuestionNormalizer` | Turns a question into its canonical key, for exact matching | `KeyComparer`, `IsCanonical(span)`, `Canonicalize(string)`, `CanonicalizeInto(span, destination)` |
| `IVectorIndex` | Stores unit vectors by slot and finds the best match | `Dimensions`, `Count`, `Add`, `Replace`, `RemoveAt`, `Clear`, `TryFindBest` |
| `IVectorIndexFactory` | Creates one index per scope | `Create(dimensions)` |
| `IMatchGuard` | Last check on the single best candidate | `Accept(in MatchCandidate)` |
| `IEvictionPolicy` | Decides which entry to drop when the cache is full | `ObservesAccess`, `Length`, `OnAdded`, `OnAccessed`, `TryTakeVictim`, `Compact` |
| `ISizeEstimator` | Estimates an entry's bytes for the size limit | `Estimate(question, canonicalKey, response, dimensions, tags, hasExpiry)` |

Why a vector index takes `expiresAtTimestamps` and `now` in `TryFindBest`: the index skips expired entries while it scans, so an expired entry can never win. See [the cache engine page](../cache-engine/README.md#flat-index-and-scorer).

The engine does not trust plug-in answers. It re-checks the slot range, the score and the expiry on whatever `TryFindBest` returns (`src/Semdis.InMemory/InMemoryStore.cs`, `FindSimilarCore`).

## Base classes (template pattern)

For the three extension points that have shared behaviour, the package ships an abstract base class named `<Concept>Base`. The base class holds the boring part so a new implementation only writes the interesting part.

| Base class | File | What it gives you |
|---|---|---|
| `QuestionNormalizerBase` | `Matching/QuestionNormalizerBase.cs` | Implement `KeyComparer`, `IsCanonical` and `CanonicalizeInto`. The virtual `Canonicalize(string)` returns the same string when it is already canonical. Otherwise it allocates a buffer of at least 16 chars, calls `CanonicalizeInto`, and doubles the buffer when `CanonicalizeInto` returns a negative number. It gives up with `InvalidOperationException` after 8 growth retries. |
| `SemdisStoreFactoryBase` | `Stores/SemdisStoreFactoryBase.cs` | Implement `Capabilities` and `CreateStore(context)`. The public `Create` checks that the context is not null and throws a plain `InvalidOperationException` that names the factory and the cache when `CreateStore` returns `null`. |
| `EvictionPolicyBase` | `Eviction/EvictionPolicyBase.cs` | `ObservesAccess` is `false` by default and `OnAccessed` is a no-op. You implement `Length`, `OnAdded`, `TryTakeVictim` and `Compact`. |

Both are `[Experimental("SEMDIS001")]`. The shipped subclasses are `OrdinalQuestionNormalizer`, `UnicodeQuestionNormalizer` and `ClockEvictionPolicy`, all in `Semdis.InMemory`. To add your own, see [the extending section](../../extending/README.md).

Why `ObservesAccess` exists: calling a policy on every cache hit costs time. A policy like CLOCK only needs a flag on the entry, so it returns `false` and the engine skips the call.

## Results and statuses

Folder: `src/Semdis.Abstractions/Results/`.

| Type | Kind | Meaning |
|---|---|---|
| `CacheEntry` | sealed class | One cached item. Public: `Id`, `Scope`, `Question` (exactly as supplied), `Response`, `Embedding` (a span over the stored unit-length copy), `Tags`, `ExpiresAt` (`DateTimeOffset?`, for display), `EstimatedBytes`, `IsReferenced`, `IsRemoved`, `MarkReferenced()`, `TryClearReferenced()`. |
| `CachedResponse` | sealed class | Wraps the response `Text`. The constructor rejects `null`. |
| `CacheLookupResult` | readonly struct | `Entry`, `MatchKind`, `Similarity`, `IsHit`. `CacheLookupResult.Miss` is `default`. Built with `ExactHit(entry)` (similarity 1) or `SemanticHit(entry, similarity)`. |
| `CacheMatchKind` | enum | `None = 0`, `Exact = 1`, `Semantic = 2`. |
| `StoreResult` | readonly struct | `Status`, `Entry`, `EstimatedBytes`, `IsStored` (true when `Entry` is not null). |
| `StoreStatus` | enum | `Stored = 0`, `Replaced = 1`, `RejectedTooLarge = 2`, `RejectedStaleScope = 3`. |
| `CacheEntryTooLargeException` | sealed exception | Thrown by `Store` (not `TryStore`) when the entry is over the per-entry cap. Has `EstimatedBytes` and `LimitBytes`. |

Why these are `sealed` or structs: they are plain data. Nothing should subclass them, and structs for the lookup and store results mean a hit or a miss allocates nothing. Behaviour that people may want to change is behind an interface instead.

Some members of `CacheEntry` are `internal` on purpose: `CanonicalKey`, `ExpiresAtTimestamp`, `Vector`, `TagArray`, `IsExpired(now)` and the `Removed` flag. They are engine bookkeeping, and only `Semdis.InMemory` can see them.

### What each store status means

| Status | When it happens |
|---|---|
| `Stored` | New entry added. |
| `Replaced` | An entry with the same canonical key in the same scope existed and was swapped for the new one. |
| `RejectedTooLarge` | Estimated size is over the per-entry cap. The cache is unchanged. |
| `RejectedStaleScope` | The `ExpectedScopeVersion` you passed no longer matches. The scope was invalidated while you were computing the answer. |

`Store(...)` returns a `CacheEntry` and throws instead of returning a rejection. It also rejects `ExpectedScopeVersion` with an `ArgumentException`, because it cannot report staleness. Use `TryStore` for late-write protection (`src/Semdis.InMemory/InMemoryStore.cs`).

### Late-write protection in practice

1. Call `GetScopeVersion(scope)` (or read `ScopeVersion` on the scoped cache) before you call the LLM.
2. Call the LLM.
3. Pass the number as `CacheEntryOptions.ExpectedScopeVersion` to `TryStore`.
4. If someone invalidated the scope in between, you get `RejectedStaleScope` and stale data is not put back.

## Options for one entry

`CacheEntryOptions` (`Caching/CacheEntryOptions.cs`) has three init-only properties:

| Property | Meaning |
|---|---|
| `TimeToLive` | Overrides the store's default lifetime. `null` uses the store default. `Timeout.InfiniteTimeSpan` means never expire. |
| `Tags` | Labels for `RemoveByTag`. At most `CacheEntryOptions.MaxTags` (16) distinct tags, each 1 to `MaxTagLength` (128) chars. |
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

Why it matters: object ids and version tokens only mean something inside one process. The fingerprint is the only thing that identifies a scope across processes. A future networked store or server would use it as the scope key.

## Experimental SEMDIS001

Thirteen types are marked `[Experimental("SEMDIS001")]`: `IVectorIndex`, `IVectorIndexFactory`, `IMatchGuard`, `IEvictionPolicy`, `ISizeEstimator`, `IQuestionNormalizer`, `QuestionNormalizerBase`, `EvictionPolicyBase`, `ISemdisStoreFactory`, `SemdisStoreFactoryBase`, `StoreCapabilities`, `StoreSettings` and `StoreCreationContext`. In `Semdis.InMemory`, `IQuestionNormalizerFactory` is marked too. The id string lives in `AbstractionsConstants.Diagnostics.ExperimentalId`.

What it means for you:

- These are the plug-in contracts for the engine. They may change in a minor release while the engine redesign settles.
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
