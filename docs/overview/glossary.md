# Glossary

**What this is:** plain-language definitions of the words used across the Semdis code and docs, each tied to the place in the code where the idea lives. Read it when a term in another page is unclear. Terms are grouped by topic; use your browser's find to jump to one. Paths are repo-relative.

## Caching basics

| Term | Meaning | Where in code |
|---|---|---|
| **Semantic cache** | A cache that can answer a question that means the same as an earlier one, not only the identical text. | whole repo |
| **Embedding / vector** | A list of floating point numbers produced by an embedding model for a piece of text. Similar meaning gives similar vectors. | `IEmbedder` in `src/Semdis.Abstractions/Interfaces/IEmbedder.cs` |
| **Embedder** | The part that turns a question into a vector. `IEmbedder` is the contract. `MeaiEmbedder` adapts a Microsoft.Extensions.AI `IEmbeddingGenerator<string, Embedding<float>>`. | `src/Semdis/Embeddings/MeaiEmbedder.cs` |
| **Embedder identity** | Model id plus vector size (`EmbedderIdentity`: `ModelId`, `Dimensions`). Vectors from different models are never mixed. | `src/Semdis.Abstractions/Embeddings/EmbedderIdentity.cs` |
| **Cosine similarity** | A score for how closely two vectors point the same way. The engine stores unit-length copies of vectors, so the score is a dot product. | `src/Semdis.InMemory/Indexing/CosineUnitScorer.cs` |
| **Threshold** (`SimilarityThreshold`) | The lowest cosine score that counts as a semantic hit. A float above 0 and at most 1. It is required: there is no default, because the right value depends on the model and the workload. The comparison is inclusive. | `src/Semdis.InMemory/InMemoryStoreOptions.cs` |
| **Hit / miss** | A hit returns a stored entry. `CacheLookupResult` has `IsHit`, `MatchKind` and `Similarity`. | `src/Semdis.Abstractions/Results/CacheLookupResult.cs` |
| **Exact match** | A lookup by canonical question text, with no embedding. `FindExactAsync` on the store. | `src/Semdis.Abstractions/Interfaces/ISemdisStore.cs` |
| **Exact match mode** | How strict "same text" is (`ExactMatchMode`): `Normalized` (default: Unicode NFC, trim and collapse whitespace on one line, keep line breaks and indentation on several, case-sensitive), `NormalizedIgnoreCase`, `Ordinal`. | `src/Semdis.Abstractions/Matching/ExactMatchMode.cs` |
| **Canonical key** | The cleaned-up form of a question produced by `IQuestionNormalizer.Canonicalize`; the dictionary key for exact matches. | `src/Semdis.Abstractions/Interfaces/IQuestionNormalizer.cs`, `src/Semdis.Abstractions/Matching/QuestionKey.cs` |
| **Semantic match** | The entry with the highest cosine score in the scope, if that score reaches the threshold. `FindSimilarAsync` on the store, or `FindCandidatesAsync` for the best few. An optional match guard can veto each. | `src/Semdis.Abstractions/Interfaces/ISemdisStore.cs` |
| **Match guard** (`IMatchGuard`) | A last check on the winning semantic candidate, for example a lexical check. None is installed by default. Planned hybrid matching would use this seam. | `src/Semdis.Abstractions/Interfaces/IMatchGuard.cs` |

## Scope and isolation

| Term | Meaning | Where in code |
|---|---|---|
| **Cache (named)** | One `ISemdisCache`: one store plus one embedder, registered by name (for example `AddCache("faq")`). The name `default` is used when none is given. | `src/Semdis/SemdisCache.cs` |
| **Scope** (`SemdisScope`) | The user-facing partition key with four required strings: `TenantId`, `AuthorizationScope`, `KnowledgeRevision`, `RequestContext`. | `src/Semdis.Abstractions/Scoping/SemdisScope.cs` |
| **CacheScope** | A `SemdisScope` plus `EmbeddingModel` and `EmbeddingDimensions`. This is what the engine uses. Equality is ordinal on every field; blank text is rejected. | `src/Semdis.Abstractions/Scoping/CacheScope.cs` |
| **Bind** | `SemdisScope.Bind(EmbedderIdentity)` produces the `CacheScope`. | `src/Semdis.Abstractions/Scoping/SemdisScope.cs` |
| **Scope handle** (`ISemdisScopedCache`) | What `ISemdisCache.ForScope(scope)` returns: `GetAsync`, `SetAsync`, `SetManyAsync`, `GetOrCreateAsync`, `RemoveAsync`, `RemoveByTagAsync`, `InvalidateScopeAsync`. Handles are memoized up to 1024 per cache. | `src/Semdis.Abstractions/Interfaces/ISemdisScopedCache.cs`, `src/Semdis/SemdisScopedCache.cs` |
| **Partition** | Engine-internal storage for one `CacheScope`: the exact-key dictionary, the entries, expiry times, the vector index, a tag index, a lock, a version and a dead flag. Lookups never cross partitions. Internal to the engine. | `src/Semdis.InMemory/Partitioning/Partition.cs` |
| **Scope fingerprint** (`CacheScope.Fingerprint`) | A stable id for a scope: `v1:` plus 64 hex characters of a SHA-256 hash. It identifies a scope, it does not authorize access. | `src/Semdis.Abstractions/Scoping/CacheScope.cs` |
| **Scope version token** | A `long` that changes when a scope is invalidated. Read it with `GetScopeVersionAsync` (on the scope handle or the store) before any slow work such as a model call. | `src/Semdis.Abstractions/Interfaces/ISemdisStore.cs` |
| **ExpectedScopeVersion** | An option on `CacheEntryOptions`. If the scope was invalidated since the token was read, `TryStoreAsync` returns `RejectedStaleScope` and nothing is stored. This stops a late model answer from reviving cleared data. | `src/Semdis.Abstractions/Caching/CacheEntryOptions.cs` |
| **Version floor** | `_versionFloor` in `InMemoryStore`: the lowest version a new or recreated partition may start at. Invalidated or dropped scopes are normally remembered one by one in `_absentVersions`; the floor is raised only when that bounded record is full or a tenant is removed, so old tokens can never become valid again. Engine bookkeeping. | `src/Semdis.InMemory/InMemoryStore.cs` |
| **InvalidateScope / RemoveScope** | Remove every entry of a scope and invalidate stores still in flight (`InvalidateScopeAsync` on the handle, `RemoveScopeAsync` on the store). | `src/Semdis.Abstractions/Interfaces/ISemdisStore.cs` |
| **RemoveTenant** | Remove every entry of a tenant, over all its scopes, and refuse stores still in flight (`RemoveTenantAsync` on the cache and the store). Every store in this repository supports it. | `src/Semdis.Abstractions/Interfaces/ISemdisStore.cs` |

## Entries and storage

| Term | Meaning | Where in code |
|---|---|---|
| **Store** (`ISemdisStore`) | The asynchronous contract for keeping and finding entries (`ValueTask` results, `ReadOnlyMemory<float>` embeddings, a `CancellationToken` on every call; see [ADR 0014](../decisions/0014-async-store-contract.md)). The caller supplies the embedding. `InMemoryStore` is the only implementation today; it also keeps its own synchronous, span-based methods. | `src/Semdis.Abstractions/Interfaces/ISemdisStore.cs` |
| **Entry** (`CacheEntry`) | One stored item: id (`Guid`), scope, question, canonical key, response, a private unit-normalized copy of the embedding, tags, expiry, estimated size. An entry a provider builds has an empty embedding and size `0`. | `src/Semdis.Abstractions/Results/CacheEntry.cs` |
| **Response** (`CachedResponse`) | The answer `Text`, and the `Sources` it came from (`CachedSource`), if the cache saves them. | `src/Semdis.Abstractions/Results/CachedResponse.cs` |
| **Tag** | A label on an entry for `RemoveByTagAsync`. At most 16 per entry, 1 to 128 characters, no leading or trailing whitespace, case-sensitive, duplicates removed. | `src/Semdis.Abstractions/Caching/CacheEntryOptions.cs` |
| **TTL** (`TimeToLive`) | How long an entry lives. `null` means use the cache default; `Timeout.InfiniteTimeSpan` means never expire; otherwise it must be positive. Expiry uses a monotonic `TimeProvider` clock. | `src/Semdis.Abstractions/Caching/CacheEntryOptions.cs` |
| **Lazy expiry** | The engine has no background thread. Expired entries are removed by later writes (up to 64 per write), by eviction, or by `Compact()` (`CompactAsync` on the contract), which the sweeper calls. | `src/Semdis.InMemory/InMemoryStore.cs`, `src/Semdis.InMemory/Expiry/ExpiryTracker.cs` |
| **Limits** | `MaxEntries`, `MaxBytes`, `MaxEntryBytes`. All default to unbounded (`null`). An entry over `MaxEntryBytes` makes `StoreAsync` throw `CacheEntryTooLargeException` and `TryStoreAsync` return `RejectedTooLarge`. `MaxTenantShare` caps the part of `MaxEntries` and `MaxBytes` that one tenant may hold. | `src/Semdis.InMemory/InMemoryStoreOptions.cs` |
| **Size estimator** (`ISizeEstimator`) | Estimates the bytes an entry uses so limits can be enforced. Default: `DefaultSizeEstimator`. | `src/Semdis.InMemory/Sizing/DefaultSizeEstimator.cs` |
| **Eviction** | When over a limit, an `IEvictionPolicy` picks victims. Default: `ClockEvictionPolicy` (second-chance CLOCK). Extend with `EvictionPolicyBase`. | `src/Semdis.InMemory/Eviction/ClockEvictionPolicy.cs` |
| **Vector index** (`IVectorIndex`) | The per-partition structure that finds nearest vectors. Default: `FlatVectorIndex<CosineUnitScorer>`, an exact brute-force scan using SIMD math from `System.Numerics.Tensors`. Opt-in: `TwoStepVectorIndex`, same answers, faster, and `HnswVectorIndex`, approximate, for very large scopes. Created by an `IVectorIndexFactory`. | `src/Semdis.InMemory/Indexing/FlatVectorIndex.cs` |
| **StoreResult / StoreStatus** | What `TryStoreAsync` returns: `Stored`, `Replaced`, `RejectedTooLarge`, `RejectedStaleScope`. A provider builds a result with `StoreResult.Stored(...)` and the other factories; `default(StoreResult)` has status `None`. | `src/Semdis.Abstractions/Results/StoreResult.cs`, `StoreStatus.cs` |

## Composition and extension

| Term | Meaning | Where in code |
|---|---|---|
| **Component** | A replaceable part of the engine: question normalizer, vector index factory, eviction policy, size estimator, match guard. You register one through `ISemdisCacheBuilder.Use*`; a null part means the default. They travel together as `InMemoryStoreComponents`. | `src/Semdis.InMemory/InMemoryStoreComponents.cs`, `src/Semdis/Interfaces/ISemdisCacheBuilder.cs` |
| **Composer** (`CacheComposer`) | Builds a `SemdisCache` from options, an embedder and components. It picks the cache's store factory (`UseStore`, else the container default, `InMemoryStoreFactory`), checks the store capabilities against the settings, then has the factory create the store and applies the store decorators. | `src/Semdis/Composition/CacheComposer.cs` |
| **Store decorator** (`ISemdisStoreDecorator`) | Wraps the store of every cache in a container, for example to measure it. The last one registered is the outermost. | `src/Semdis.Abstractions/Interfaces/ISemdisStoreDecorator.cs` |
| **Sweeper** (`ExpirySweeper`) | The opt-in timer behind `AddSweeper()` that calls `CompactAsync` on a cache. See [removing expired entries on a timer](../components/hosting-and-di/README.md#removing-expired-entries-on-a-timer). | `src/Semdis/Sweeping/ExpirySweeper.cs` |
| **Circuit breaker** | The opt-in wrappers behind `AddCircuitBreaker()` that stop calling a store or embedder for a while after it failed several times in a row. See [circuit breakers](../components/hosting-and-di/README.md#circuit-breakers). | `src/Semdis/Resilience/CircuitBreaker.cs` |
| **Shared miss** (single-flight) | With `ShareConcurrentMisses` on, concurrent identical `GetOrCreateAsync` misses wait for one factory call. See [sharing concurrent misses](../components/hosting-and-di/README.md#sharing-concurrent-misses). | `src/Semdis/Concurrency/SharedCalls.cs` |
| **Metered store** (`MeteredStore`) | The wrapper that `AddMetrics()` puts around a store to record [cache metrics](../components/telemetry/README.md#cache-metrics). The real store is its `Inner`. | `src/Semdis/Telemetry/MeteredStore.cs` |
| **Hit rate** | All hits, exact and semantic, divided by the exact lookups that finished. A hit means an answer was found, not that it was served. | [Telemetry](../components/telemetry/README.md#hit-rate) |
| **Dashboard** | The local, read-only page of the `Semdis.Dashboard` package that shows the metrics of one app. | [Dashboard](../components/dashboard/README.md) |
| **Registrations / registry** | `ISemdisRegistrations` holds what `AddSemdis` collected (names, builders, defaults, configuration). `ISemdisChatRegistry` holds the cache names from `AddSemdisChat`. You may replace them by registering an instance before the `Add*` call. | `src/Semdis/Interfaces/ISemdisRegistrations.cs`, `src/Semdis.Extensions.AI/Interfaces/ISemdisChatRegistry.cs` |
| **Template (base) class** | An abstract `<Concept>Base` class that implements an extension-point interface and handles the boring parts, so you override only what you need. Seven exist: `QuestionNormalizerBase`, `EvictionPolicyBase`, `ChatAdmissionPolicyBase`, `ChatEligibilityPolicyBase`, `ChatRequestFingerprinterBase`, `SemdisChatObserverBase`, `ChatHitVerifierBase`. | `tests/Semdis.Architecture.Tests/StructureRulesTests.cs` (rule F) |
| **Experimental (SEMDIS001)** | An attribute on extension SPIs that may still change: `IEvictionPolicy`, `IMatchGuard`, `IQuestionNormalizer`, `IQuestionNormalizerFactory`, `ISizeEstimator`, `IVectorIndex`, `IVectorIndexFactory`, the store factory types, `ISemdisStoreDecorator` and the base classes in Abstractions. The repo suppresses the warning for itself. | `Directory.Build.props`, `src/Semdis.Abstractions/PublicAPI.Unshipped.txt` |

## Chat middleware (`Semdis.Extensions.AI`)

| Term | Meaning | Where in code |
|---|---|---|
| **Chat middleware** | `SemdisChatClient`, a `DelegatingChatClient` added with `UseSemdis`. | `src/Semdis.Extensions.AI/SemdisChatClient.cs` |
| **Observe mode** | `SemdisChatMode.Observe`, the default. The provider is called exactly once, the cache never serves an answer, and the middleware records what would have happened and stores admitted answers. | `src/Semdis.Extensions.AI/Options/SemdisChatMode.cs` |
| **Bypass mode** | `SemdisChatMode.Bypass`. A transparent pass-through with no cache work. | same file |
| **Serve mode** | `SemdisChatMode.Serve`, opt in. A verified hit is returned and the provider is not called; every other path calls the provider exactly once and admits the answer (tag `semdis:serve`). | `src/Semdis.Extensions.AI/Runtime/ServeChatHandler.cs` |
| **Hit verifier** | `IChatHitVerifier`: an optional last check on a hit before it is served. It fails closed: reject, exception or timeout means the hit is not served and the provider is called. Only after a reject can the next best match be tried first (`MaxCandidates`). None by default; `NumberAndNegationVerifier` is built in. | `src/Semdis.Extensions.AI/Interfaces/IChatHitVerifier.cs` |
| **Replay factory** | `IChatReplayFactory`: builds the served response from the cached text and sources. The default is registered in dependency injection; register your own to change how served answers look. | `src/Semdis.Extensions.AI/Interfaces/IChatReplayFactory.cs` |
| **Served response** | A response rebuilt from the cached text and its saved citations (one assistant message, finish reason Stop, no usage) and marked with `semdis.served` in its additional properties. | `src/Semdis.Extensions.AI/Runtime/ChatReplayFactory.cs` |
| **Bypass (per request)** | A request ruled ineligible. Outcome `Bypassed` with a `BypassReason` code such as `tools` or `temperature_unset`. | `src/Semdis.Extensions.AI/Eligibility/BypassReason.cs` |
| **Eligibility policy** | `IChatEligibilityPolicy` decides whether a request may touch the cache. Built-in rules run first; custom `IChatBypassRule`s run after and can only add bypasses. | `src/Semdis.Extensions.AI/Eligibility/` |
| **Request fingerprint** | `chatctx-v2:` plus a SHA-256 hash of everything that can change the answer (provider, model, options, system messages and so on). It becomes the scope's `RequestContext`. The question, tenant and embedder identity are not part of it. | `src/Semdis.Extensions.AI/Fingerprinting/Sha256ChatRequestFingerprinter.cs` |
| **Scope resolver** | `ISemdisChatScopeResolver` works out tenant, authorization scope and knowledge revision for each request. There is no default; an unresolved scope means bypass. `SingleTenantScopeResolver` is a helper for one-tenant apps. | `src/Semdis.Extensions.AI/Interfaces/ISemdisChatScopeResolver.cs` |
| **Provider adapter** | `IChatProviderAdapter`: a trusted adapter that declares which provider-specific options are safe to ignore and adds them to the fingerprint. | `src/Semdis.Extensions.AI/Interfaces/IChatProviderAdapter.cs` |
| **Probe** | The cache-side lookup run beside the provider call: resolve scope, exact lookup, embed, similar lookup. Result type `ChatProbe`, run by `ChatProbeRunner`. It never throws; failures become fallbacks. | `src/Semdis.Extensions.AI/Runtime/ChatProbeRunner.cs` |
| **Admission** | Deciding and performing the store of a completed answer. `IChatAdmissionPolicy` decides; the default accepts only complete, `Stop`-finished, single, text-only answers within a size limit, with citations only when the cache saves sources. Entries carry the tag `semdis:observe` (`semdis:serve` when written in Serve mode). | `src/Semdis.Extensions.AI/Admission/DefaultChatAdmissionPolicy.cs` |
| **Outcome** | One `ChatCacheOutcome` per request, with a `ChatOutcomeKind`: `Bypassed`, `WouldHitExact`, `WouldHitSemantic`, `WouldMiss`, `CacheUnavailable`, and in Serve mode `ServedExact`, `ServedSemantic`, `HitRejected`. Sent to `ISemdisChatObserver`s, trace tags and metrics. | `src/Semdis.Extensions.AI/Observation/ChatOutcomeKind.cs` |
| **Fallback** | A cache-side stage that timed out, failed or was abandoned. The request still goes to the provider; the stage and reason are recorded. | `src/Semdis.Extensions.AI/Runtime/ChatProbeRunner.cs` |

## Related

- [Overview](README.md)
- [Codebase tour](codebase.html)
- [Components](../components/README.md)
- [Extending Semdis](../extending/README.md)
