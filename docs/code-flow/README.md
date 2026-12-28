# Code flow

**What this is:** the eleven main paths a request takes through Semdis, each with a diagram and a short summary. Read this page for a quick tour. For the full version, with a step table (type, method and file for every step) and "why it works this way" notes, open the illustrated page: [`index.html`](index.html). Locally, open that file in a browser; on GitHub, view it from a clone or a docs site, because GitHub shows HTML as source.

Paths below are relative to the repository root. Flows 2 to 7 describe the engine in `src/Semdis.InMemory` as it is today; it changes in small steps ([ADR 0007](../decisions/0007-core-engine-frozen-until-redesign.md)). Anything that does not exist yet is marked PLANNED.

> **PLANNED - not built yet:** a SQL Server store (the plug-in seam exists, and the other database stores use it, see [storage providers](../extending/storage-providers.md)), more vector index algorithms (IVF, quantization), a hybrid lexical guard and a standalone dockerized server. The flows below only describe what exists today.

## The big picture

You get an `ISemdisCache` from DI and call `ForScope(...)` to get an `ISemdisScopedCache`. The scoped cache (`src/Semdis/SemdisScopedCache.cs`) uses an `IEmbedder` to turn text into a vector and an `ISemdisStore` (`InMemoryStore` unless the cache chose another store with `UseStore`) to keep and find entries. The chat middleware (`src/Semdis.Extensions.AI`) sits in an `IChatClient` pipeline and uses the cache without changing the caller's request or response.

## 1. Startup and composition

![Six numbered boxes: AddSemdis, AddCache, optional AddSemdisChat, options layering, startup validation, and first resolve, which goes from the factory through CacheComposer to a SemdisCache around an InMemoryStore.](../assets/images/code-flow/startup-and-composition.svg)

`AddSemdis` and `AddCache` register services and named options. Options are layered (config `Defaults`, config `Caches:{name}`, `ConfigureDefaults`, the cache's own `Configure`; later wins). Validators run at host start and force each cache to be composed. Composing a cache picks its store factory (the one from `UseStore`/`UseInMemory`, else the container's default, which is `InMemoryStoreFactory`), checks that the store supports what the cache settings need (for example `TimeToLive`), and only then asks the factory to create the store. A missing capability stops the host with a plain message naming the cache, the setting and the capability. The first resolve builds a `SemdisCache` around the store (an `InMemoryStore` by default).
Source: `src/Semdis/DependencyInjection/`, `src/Semdis/Composition/CacheComposer.cs`, `src/Semdis/Stores/`.

When the container has [store decorators](../components/hosting-and-di/README.md#store-decorators), such as the one `AddMetrics()` registers, the composer wraps the new store in them before it builds the cache. Every store call in the flows below then passes through them.

## 2. Write path (`SetAsync`)

![Sequence diagram: caller, SemdisScopedCache, IEmbedder and InMemoryStore. SetAsync reads the scope version, embeds, then TryStoreAsync validates, inserts under a write lock and runs housekeeping.](../assets/images/code-flow/write-path.svg)

The scoped cache reads the scope version (`GetScopeVersionAsync`), embeds the question, then calls `TryStoreAsync` with the version as `ExpectedScopeVersion`. Every store call is asynchronous and takes the caller's cancellation token ([ADR 0014](../decisions/0014-async-store-contract.md)); `InMemoryStore` implements each one by calling its own synchronous method of the same name (`TryStore`, `FindExact` and so on), which is what flows 2 to 7 describe. The store validates the vector and tags, builds a canonical key, estimates the size, then inserts or replaces under the partition write lock. It refuses only if the entry is too large or the version is stale. Afterwards it drains expired entries and evicts if over budget.
Source: `src/Semdis/SemdisScopedCache.cs`, `src/Semdis.InMemory/InMemoryStore.cs`.

## 3. Read path: exact match

![Six numbered boxes: GetAsync, canonical form, find partition, key lookup, live check, result.](../assets/images/code-flow/read-exact.svg)

`GetAsync` always tries `FindExactAsync` first (`FindExact` in the engine). The question is put in canonical form (no allocation when it already is), the scope's partition is found, the key is looked up under a read lock, and an expired entry counts as a miss. A hit has similarity 1.0 and never calls the embedding model. (The figure shows canonicalizing first. On the non-canonical path the code looks up the partition first, and an unknown scope returns a miss without canonicalizing; a white-space-only question still throws.)
Source: `src/Semdis.InMemory/InMemoryStore.cs` (`FindExact`).

## 4. Read path: semantic match

![Seven numbered boxes: embed, validate, partition, scan index, threshold, match guard, result.](../assets/images/code-flow/read-semantic.svg)

After an exact miss the question is embedded and `FindSimilarAsync` (`FindSimilar` in the engine) scans the partition with a SIMD dot product. The best live score must reach the threshold (inclusive); the store re-checks it, and an optional `IMatchGuard` can veto it. Only the top candidate is considered; `FindCandidatesAsync` returns several.
Source: `src/Semdis.InMemory/Indexing/FlatVectorIndex.cs`, `src/Semdis.InMemory/InMemoryStore.cs` (`FindSimilarCore`).

## 5. GetOrCreate

![Sequence diagram: GetOrCreateAsync reads the scope version, tries FindExactAsync, embeds once, tries FindSimilarAsync, calls the caller's factory, stores with the expected version.](../assets/images/code-flow/get-or-create.svg)

Look up exactly, embed once, look up semantically, and only on a full miss call your factory and store the result. The vector from the lookup is reused for the store. Once the factory returns you always get its answer, even if the store rejects the entry, the write fails or you cancelled after the factory returned. If the version read, a lookup or the embedding fails, the factory runs at once and its answer is returned without being stored ([when the cache fails](../components/hosting-and-di/README.md#when-the-cache-fails)). A supplied `ExpectedScopeVersion` is used as it is and not read again. With `ShareConcurrentMisses` on, concurrent identical misses run everything after the exact lookup [once, for all of them](../components/hosting-and-di/README.md#sharing-concurrent-misses).
Source: `src/Semdis/SemdisScopedCache.cs` (`GetOrCreateAsync`).

## 6. Invalidation and late-write protection

![Three removal operations lead to one unlink-and-bump-version step; below, a late TryStoreAsync with an old version is rejected as stale.](../assets/images/code-flow/invalidation.svg)

`RemoveAsync`, `RemoveByTagAsync` and `InvalidateScopeAsync` unlink entries under the partition write lock. Explicit removals (`RemoveAsync` when it removes something, `RemoveByTagAsync`, `RemoveScopeAsync`) bump the scope version. Eviction and expiry do not. A write that read an older version (because its slow work started before the invalidation) is rejected with `RejectedStaleScope`, so it cannot bring back removed data. `ISemdisCache.RemoveTenantAsync` does the same for every scope of a tenant.
`RemoveAsync(entryId)` is scope-checked: the handle calls `ISemdisStore.RemoveAsync(scope, entryId, ct)`, which removes the entry only if it belongs to the handle's scope. A handle for tenant A that passes tenant B's entry id gets `false`, and tenant B's entry and scope version are untouched. This is the only remove of a single entry on the contract. The unscoped `InMemoryStore.Remove(entryId)` stays on the concrete store as a store-wide admin method.

Source: `src/Semdis.InMemory/InMemoryStore.cs` (`Remove`, `RemoveByTag`, `RemoveScope`, `TryStore`) and `InMemoryStore.Async.cs`.

## 7. Eviction and expiry

![Two lanes: expiry (stamp, queue, ignore, drain) and eviction (check budget, drop expired, pick a victim, unlink).](../assets/images/code-flow/eviction-and-expiry.svg)

There is no background thread, unless [`AddSweeper()`](../components/hosting-and-di/README.md#removing-expired-entries-on-a-timer) calls `CompactAsync` on a timer. Expired entries are hidden from lookups at once and removed later by writes (up to 64 each), by eviction, or by `CompactAsync`. When `MaxEntries` or `MaxBytes` is exceeded, expired entries go first, then the CLOCK policy picks victims until the store is within budget. With [`MaxTenantShare`](../components/cache-engine/README.md#the-share-of-a-tenant), a tenant over its share evicts its own entries before that.
Source: `src/Semdis.InMemory/Expiry/ExpiryTracker.cs`, `src/Semdis.InMemory/Eviction/ClockEvictionPolicy.cs`.

## 8. Chat middleware: Observe mode, non-streaming

![Sequence diagram: caller, ObserveChatHandler, cache side and provider. Prepare, then a probe and the provider call run at the same time; the handler waits briefly for the probe, admits a would-miss answer, emits one outcome and returns the provider's own response.](../assets/images/code-flow/chat-observe-request.svg)

The provider is called exactly once with the caller's own data and its response is returned as the same object. Beside it, a probe resolves the scope, checks exact then semantic matches (embedding only after an exact miss) and reports "would hit" or "would miss". A would-miss answer is stored with the expected scope version. Every cache stage has a deadline, and each store call is raced against its stage deadline and cancelled when it passes; a failure falls back to the provider alone. Observe never answers from the cache; the opt-in Serve mode is flow 11.
Source: `src/Semdis.Extensions.AI/Runtime/ObserveChatHandler.cs`, `ObserveSession.cs`, `ChatProbeRunner.cs`.

## 9. Chat middleware: streaming

![Sequence diagram: the iterator starts on the first MoveNextAsync, each update is accumulated and yielded unchanged; only a clean end leads to admission.](../assets/images/code-flow/chat-streaming.svg)

Updates reach the caller unchanged and immediately. A copy goes into a capped accumulator. Only a clean end can lead to admission; an early stop, error or cancellation emits an outcome with `ProviderResult = Abandoned` and stores nothing. The outcome kind still comes from the probe (or is `CacheUnavailable` if the probe did not finish); `Abandoned` is a provider result, not an outcome kind. In Serve mode a cached answer is replayed as a stream (flow 11).
Source: `src/Semdis.Extensions.AI/Runtime/ObserveChatHandler.cs`, `StreamAccumulator.cs`.

## 10. Chat middleware: Bypass mode and bypass rules

![Two lanes: Bypass mode counts one metric and calls the provider; in Observe mode a bypass rule matches in Prepare, the outcome is Bypassed and the provider is called once.](../assets/images/code-flow/chat-bypass.svg)

Mode `Bypass` turns the middleware into a pass-through that counts one metric. In Observe mode, fifteen built-in rules (streaming, tools, conversation id, multi-turn, non-text content, temperature, and more) run in a fixed order, then custom rules; the first match skips the cache for that request only. See the full rule table in [`index.html`](index.html#chat-bypass).
Source: `src/Semdis.Extensions.AI/Runtime/BypassChatHandler.cs`, `src/Semdis.Extensions.AI/Eligibility/Rules/BuiltInChatBypassRules.cs`.

## 11. Chat middleware: Serve mode

![Flow diagram: prepare and start the probe, wait for it within the budget, check for a hit. A hit goes to the optional verifier and is served from the cache without calling the provider. Anything else calls the provider once and admits the answer. One outcome is emitted and the response is returned.](../assets/images/code-flow/chat-serve-request.svg)

Serve mode is Observe plus one step, and you opt in with `Mode = Serve`. The numbers match the diagram.

1. **Prepare and start the probe**, as in flow 8. In Serve the provider waits for the probe, because the answer is needed first. The probe runs on the thread pool, as in every mode. Source: `ObserveChatHandler.cs`, `ObserveSession.StartProbe`.
2. **Wait for the probe**, at most `TotalPreProviderBudget` (400 ms) counted from the start of the request; a probe that finishes later is not used. A timeout or fault falls through to step 6. Source: `ServeChatHandler.TryServeAsync`, `ObserveSession.AwaitProbeAsync`.
3. **Hit check.** The probe must report an exact or semantic hit and carry the matched entry (`ChatProbe.Entry`). A miss, an ineligible request or a failed probe goes to step 6. So does a hit that is too distant (`ServeSimilarityThreshold`), too old (`MaxServedAge`) or without its sources: outcome `HitRejected`.
4. **Verify (optional).** A registered `IChatHitVerifier` runs under the smaller of `Timeouts.Verifier` (100 ms) and the budget that is left. Reject, exception or timeout means not served: outcome `HitRejected`, then step 6. With `MaxCandidates` above 1, a refused semantic match is followed by the next best one, which goes through steps 3 and 4 in the same time. After an exception or a timeout no other match is tried.
5. **Serve.** `IChatReplayFactory` rebuilds the response (one assistant message with the cached text and its saved citations, finish reason Stop, `semdis.served` markers) or, for a stream, the chunked updates. The provider is not called. Outcome `ServedExact` or `ServedSemantic`.
6. **Call the provider once**, with the caller's own data and token (the unchanged Observe path).
7. **Admit the answer** with the tag `semdis:serve`, after a clean end for streams. After a refused semantic hit the answer gets an entry of its own. An exact hit that the verifier rejected is not replaced.
8. **Emit one outcome**, then 9. **return** the response.

Why: Serve inherits the provider call, admission and failure handling from Observe, so the "exactly once" tests guard both. The probe wait and the verifier share one budget, so the worst extra delay is that budget. Source: `src/Semdis.Extensions.AI/Runtime/ServeChatHandler.cs`, `ChatReplayFactory.cs`, `ObserveSession.cs`. Details: [chat middleware](../components/chat-middleware/README.md#serve-mode) and [ADR 0012](../decisions/0012-serve-mode.md).

## Related

- [Illustrated code flow (HTML)](index.html)
- [Docs home](../README.md)
- [Overview](../overview/README.md)
- [Component: cache engine](../components/cache-engine/README.md)
- [Component: hosting and DI](../components/hosting-and-di/README.md)
- [Component: chat middleware](../components/chat-middleware/README.md)
- [Extending Semdis](../extending/README.md)
- [Decisions](../decisions/README.md)
