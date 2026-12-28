# Components: Cache engine

**What this is:** a deep dive on `Semdis.InMemory`, the in-memory engine behind Semdis. It covers how data is laid out, how locking works, how lookups and writes run, how entries leave (eviction and expiry), the limits you can set, the rules the code keeps true, and what is open. Read it before you touch the engine, write a new store provider, or debug a cache behaviour. For pictures of the internals, see the [internals page](internals.html). For the contracts the engine implements, see [Abstractions](../abstractions/README.md).

> **Changing the engine:** it takes small steps, each with a reason, tests, and numbers from before and after ([ADR 0007](../../decisions/0007-core-engine-frozen-until-redesign.md)). This page documents how it works today. Items listed under [known follow-ups](#known-follow-ups) are noted, not scheduled.

## The one-minute version

- `InMemoryStore` (`src/Semdis.InMemory/InMemoryStore.cs`) is the engine. It has its own synchronous, span-based methods and also implements the asynchronous `ISemdisStore` contract (`InMemoryStore.Async.cs`). See [two APIs, one engine](#two-apis-one-engine).
- Entries live in **partitions**, one per `CacheScope`. A lookup picks the partition first, so one tenant's text and vectors are never compared with another's.
- Exact lookup uses a dictionary of canonical question keys. It needs no embedding.
- Semantic lookup scans the partition's vectors (a flat index) and returns the best live entry at or above the similarity threshold.
- Entries can expire (time to live) and the cache can be bounded by entry count and estimated bytes. When full it evicts with a CLOCK (second chance) policy. A tenant can be held to a share of the limits.
- Everything is thread-safe. Lookups share a reader lock and allocate nothing on the normal path.
- The engine has no background thread. Cleanup happens on writes, on eviction, and when you call `Compact()` (or `CompactAsync`).
- Each process owns its own cache. Nothing is shared between processes.

![Main data structures inside InMemoryStore](../../assets/images/components/engine-data-structures.svg)

*Figure 1. The store owns a partition map, an id map, an expiry tracker, an eviction policy and counters. Replaceable parts come from `InMemoryStoreComponents`.*

## Source map

All paths are under `src/Semdis.InMemory/`. Namespaces follow folders.

| File | Type | Visibility | Role |
|---|---|---|---|
| `InMemoryStore.cs` | `InMemoryStore` | public, not sealed (partial) | The engine and its synchronous API. About 1000 lines. |
| `InMemoryStore.Async.cs` | `InMemoryStore` (partial) | public | The `ISemdisStore` implementation: each async member checks its token, calls the synchronous method and returns a completed `ValueTask`. |
| `InMemoryStoreOptions.cs` | `InMemoryStoreOptions` | public | Validated, init-only settings. |
| `InMemoryStoreComponents.cs` | `InMemoryStoreComponents` | public sealed record | The five replaceable parts. (`sealed` is allowed for equality records and for the internal engine types on the architecture-test allowlist.) |
| `Partitioning/Partition.cs` | `Partition` | internal sealed | Per-scope data and lock. |
| `Partitioning/TagIndex.cs` | `TagIndex` | internal sealed | The entries of one scope by tag, for `RemoveByTag`. |
| `Indexing/FlatVectorIndex.cs` | `FlatVectorIndex<TScorer>` | public | Brute-force vector index. |
| `Indexing/FlatVectorIndexFactory.cs` | `FlatVectorIndexFactory` | public | Creates `FlatVectorIndex<CosineUnitScorer>`. |
| `Indexing/TwoStepVectorIndex.cs`, `TwoStepVectorIndexFactory.cs`, `TwoStepIndexOptions.cs` | same names | public | Opt-in index with the same answers, faster. |
| `Indexing/TwoStepLayout.cs`, `CompressedVectors.cs`, `CompressedPart.cs`, `CompressedQuery.cs`, `SignedByteDotProduct.cs` | same names | internal | The parts of the two-step index. |
| `Indexing/HnswVectorIndex.cs`, `HnswVectorIndexFactory.cs`, `HnswIndexOptions.cs` | same names | public | Opt-in approximate index for very large scopes. |
| `Indexing/HnswGraph.cs`, `HnswNodes.cs`, `HnswLinker.cs`, `HnswSearch.cs`, `HnswSlots.cs`, `HnswLayout.cs`, `ScoredNode.cs`, `ScoredNodeHeap.cs` | same names | internal | The parts of the HNSW index. |
| `Indexing/CosineUnitScorer.cs` | `CosineUnitScorer` | public readonly struct | Dot-product scorer. |
| `Interfaces/ISimilarityScorer.cs` | `ISimilarityScorer` | public | Static-abstract `Score` and `Finish`. |
| `Eviction/ClockEvictionPolicy.cs` | `ClockEvictionPolicy` | public | CLOCK policy, derives from `EvictionPolicyBase`. |
| `Eviction/TenantShares.cs`, `TenantUsage.cs` | same names | internal sealed | What each tenant holds. Exists only with `MaxTenantShare`. |
| `Expiry/ExpiryTracker.cs` | `ExpiryTracker` | internal sealed | Min-heap of expiry times. |
| `Sizing/DefaultSizeEstimator.cs` | `DefaultSizeEstimator` | public | Byte estimate. |
| `Sizing/IndexAwareSizeEstimator.cs` | `IndexAwareSizeEstimator` | public | Adds the memory of the vector index to another estimate. |
| `Constants/InMemoryConstants.cs` | `InMemoryConstants` | internal static | All engine constants and messages. |

The question normalizers, `QuestionNormalizerFactory`, the internal `QuestionKey` and the public `EmbeddingValidator` used to live in this package. They moved to `Semdis.Abstractions` (`Matching/` and `Embeddings/`) so every store can share them ([ADR 0014](../../decisions/0014-async-store-contract.md)); the sections below still describe how they work. The engine sees some internals of `Semdis.Abstractions` (for example `CacheEntry.CanonicalKey` and `QuestionKey`) through `InternalsVisibleTo` in `src/Semdis.Abstractions/Semdis.Abstractions.csproj`. The engine's own internals are visible only to `Semdis.InMemory.Tests` and `Semdis.Testing.Tests`.

## Two APIs, one engine

`InMemoryStore` is a `partial` class with two surfaces over the same engine logic:

- **The synchronous, span-based methods** are its own API: `Store`, `TryStore`, `FindExact`, `FindSimilar` (two overloads), `FindCandidates`, `GetScopeVersion`, `Remove(Guid)` (store-wide), `Remove(scope, Guid)`, `RemoveScope`, `RemoveTenant`, `RemoveByTag`, `Compact`, and the properties `Count` and `EstimatedBytes`. They take `ReadOnlySpan<float>` and no token. The benchmarks and the allocation tests use them, and the rest of this page names them.
- **The asynchronous methods** implement `ISemdisStore` in `InMemoryStore.Async.cs`: `StoreAsync`, `TryStoreAsync`, `FindExactAsync`, `FindSimilarAsync(scope, embedding, threshold = null)`, `FindCandidatesAsync(scope, embedding, count, threshold = null)`, `GetScopeVersionAsync`, `RemoveAsync(scope, entryId)`, `RemoveScopeAsync`, `RemoveTenantAsync`, `RemoveByTagAsync`, `CompactAsync` and `GetStatsAsync`. Each one checks its `CancellationToken`, calls the synchronous method of the same name and returns a completed `ValueTask`, so the hot paths still allocate nothing. `GetStatsAsync` returns `Count` and `EstimatedBytes` as a `StoreStats`. The unscoped `Remove(Guid)` is not on the contract.

The engine logic did not change for the async contract ([ADR 0014](../../decisions/0014-async-store-contract.md)); only the new file and the `partial` keyword were added.

## Options and defaults

`InMemoryStoreOptions` (`src/Semdis.InMemory/InMemoryStoreOptions.cs`) copies its values when you build the store, so later changes have no effect. Each setter validates its own value. The cross-check `MaxEntryBytes <= MaxBytes` is not done by the setter: it runs when you construct the store (`new InMemoryStore(...)` throws `ArgumentException`, `src/Semdis.InMemory/InMemoryStore.cs`). In the `Semdis` package the same check runs at startup in `SemdisCacheOptionsValidator` (`src/Semdis/SemdisCacheOptionsValidator.cs`).

| Option | Type | Default | Rule |
|---|---|---|---|
| `SimilarityThreshold` | `float`, required | none, on purpose | Must be greater than 0 and at most 1. NaN is rejected. Match test is inclusive (`>=`). |
| `ExactMatch` | `ExactMatchMode` | `Normalized` | Must be a defined value. |
| `TimeToLive` | `TimeSpan?` | `null` (never expire) | `Timeout.InfiniteTimeSpan` also means never. Zero or negative is rejected. |
| `MaxEntries` | `int?` | `null` (no limit) | Must be above zero. |
| `MaxBytes` | `long?` | `null` (no limit) | Must be above zero. |
| `MaxEntryBytes` | `long?` | `null`, falls back to `MaxBytes` | The setter checks it is above zero. Not above `MaxBytes` is checked at store construction (`ArgumentException`). |
| `MaxTenantShare` | `double?` | `null` (off) | Above 0 and at most 1. That `MaxEntries` or `MaxBytes` is set, and that the share is at least one entry, is checked at store construction (`ArgumentException`). |
| `TimeProvider` | `TimeProvider` | `TimeProvider.System` | `null` is rejected. |

Why there is no default threshold: the right value depends on the embedding model, so a default would be a silent guess. The code forces you to choose. Defaults live in `Constants/InMemoryConstants.cs`.

`InMemoryStoreComponents` carries five optional parts: `Normalizer`, `VectorIndexFactory`, `MatchGuard`, `EvictionPolicy`, `SizeEstimator`. A `null` member selects the default: a normalizer from `QuestionNormalizerFactory` for the chosen `ExactMatch`, `FlatVectorIndexFactory`, no guard (every candidate accepted), `ClockEvictionPolicy`, `DefaultSizeEstimator`.

## Partitions and locking

A partition is everything the store keeps for one `CacheScope`: a key map, an entry list, a vector index, expiry times, a tag index, a lock, a version and a dead flag. `Partition` is in `src/Semdis.InMemory/Partitioning/Partition.cs`.

![Anatomy of one partition](../../assets/images/components/engine-partition-anatomy.svg)

*Figure 2. Parallel structures joined by slot number. Removal swaps the last entry into the freed slot.*

### Why slots must stay aligned

The key map, the entry list, the vector index and the expiry-time array all use the same slot number for the same entry. The slot is the join key. If one structure falls out of step, a lookup would return the wrong entry. To keep them dense, removal is a swap-remove: the last entry moves into the hole.

The tag index is the exception: it holds the entries themselves, so it does not change when an entry moves to another slot. It is empty until the first entry with a tag, and it drops a tag when its last entry goes.

`Partition` is careful about order: it calls the vector index **first** (a plug-in may throw), and only changes its own lists after the index call succeeds. That way an exception leaves the store consistent.

### Lock rules

- Each partition has a `ReaderWriterLockSlim` (no recursion). Lookups take the read lock; stores, removals, eviction and expiry take the write lock.
- Lookups in the same scope share the read lock, so they run side by side while no write is waiting. Once a writer waits (behind a long scan or a slow match guard), new lookups of that scope, exact ones too, queue behind it until it has run. Different scopes never touch each other's locks.
- **Lock order:** a partition lock may be held while taking a leaf lock (the eviction policy's lock, the expiry tracker's lock, the usage or queue lock of a tenant, the partition gate, or a concurrent-dictionary internal lock). A partition lock is never taken while one of those leaf locks is held, and a thread never holds two partition locks.
- Eviction and expiry therefore pop a candidate under their own lock, release it, and only then take the partition lock.
- Plug-in code runs under locks. `IVectorIndex` members, `IMatchGuard.Accept` and `IEvictionPolicy.OnAdded` run under the partition lock, and `OnAccessed` runs under the read lock. Such code must not call back into the store. `TryTakeVictim` and `Compact` run with no partition lock held. `TimeProvider` and `ISizeEstimator` are only called with no lock held.
- Counters use `Interlocked` and `Volatile`. `Count` and `EstimatedBytes` are exact only when no write is in progress.

### The dead flag

When `Compact()` or the sweep drops an empty partition, it marks it `Dead` under the write lock. A thread that fetched the partition earlier may still hold a reference. It takes the lock, sees `Dead`, and either retries (write) or reports a miss (read). This is why `Partition` is deliberately not `IDisposable`: the lock may still be in use by such a thread.

### The partition gate

A small lock in the store, `_partitionGate`, makes these actions atomic: "read the scope's absent version and publish a new partition", "record a dropped partition's version and unpublish it", and "record an invalidation of a scope that has no partition". The result: a partition can never appear with a version lower than a token that was already invalidated.

## Flat index and scorer

The default index, `FlatVectorIndex<TScorer>` (`src/Semdis.InMemory/Indexing/FlatVectorIndex.cs`), is a brute-force scan. It keeps a `float[][]` of unit vectors, one per slot. The array starts at 4 slots and doubles.

![Layout and scan of the flat vector index](../../assets/images/components/engine-index-layout.svg)

*Figure 3. One pass over the slots, one division at the end.*

How `TryFindBest` works:

1. Loop over every slot and compute a raw score with `TScorer.Score(query, vector)`.
2. A slot is a candidate only if its raw score beats the best so far **and** it is live (`now < expiresAtTimestamps[i]`). The expiry check only runs for would-be winners.
3. After the loop, call `TScorer.Finish(bestRaw, queryNorm)`.
4. Return a match only if the result is at or above `minScore`.

`FindBest`, for several candidates, is the same single pass. It keeps the best few in order instead of one.

Why it ranks by raw dot product: stored vectors are already unit length, so for one query the order of dot products equals the order of cosine scores. The query never needs normalizing. One division by the query norm at the end gives the real cosine.

`CosineUnitScorer` (`Indexing/CosineUnitScorer.cs`):

- `Score` is `TensorPrimitives.Dot(query, unitVector)` from `System.Numerics.Tensors` (SIMD).
- `Finish` divides by the query norm. A result at or above `1 - 1e-5` is returned as exactly `1`; a result below `-1` becomes `-1`. This "snap" absorbs float rounding, so a threshold of `1.0` still matches a vector pointing the same way. The constant is `InMemoryConstants.Scoring.NearIdenticalTolerance`.

`TScorer` is a struct type argument with `static abstract` members (`ISimilarityScorer`). The JIT builds a specialised copy per scorer, so there are no interface calls inside the loop. To use another scorer, implement `ISimilarityScorer` as a struct and use `FlatVectorIndex<YourScorer>`. No factory for non-cosine scorers ships today.

Cost: a lookup is O(n) in the entries of **one scope**, not the whole cache. That is fine for a cache per tenant and context. It is the reason the index sits behind `IVectorIndex`.

**Larger scopes:** `UseTwoStepIndex()` replaces the flat scan with `TwoStepVectorIndex`, which gives the same slot and score and skips most vectors after comparing a small compressed copy. See [the two-step index](../../extending/indexes-and-algorithms.md#the-two-step-index).

**Very large scopes:** `UseHnswIndex()` uses `HnswVectorIndex`, a graph whose lookup time hardly grows with the scope. It can miss a match, and writes are slower. See [the HNSW index](../../extending/indexes-and-algorithms.md#the-hnsw-index).

## Normalization and exact keys

Exact lookup works on a **canonical key**, so "How do I  reset?" and " How do I reset? " find the same entry. The mode is `ExactMatchMode` (`src/Semdis.Abstractions/Matching/ExactMatchMode.cs`).

| Mode | Normalizer | Key rule | Key comparer |
|---|---|---|---|
| `Normalized` (default) | `UnicodeQuestionNormalizer(false)` | One line: trim, collapse any run of Unicode white space to one space. Several lines: keep line breaks and indentation (see below). Both: Unicode NFC | Ordinal |
| `NormalizedIgnoreCase` | `UnicodeQuestionNormalizer(true)` | Same as above | OrdinalIgnoreCase |
| `Ordinal` | `OrdinalQuestionNormalizer` | Text as given | Ordinal |

Text counts as several lines when a line break is left after the white space around it is trimmed, so a trailing newline does not change a one-line question. On several lines:

- CRLF, CR, U+0085, U+2028 and U+2029 become a line feed.
- White space at the end of each line, and blank lines before and after the text, are removed.
- Indentation (the first line's too), spaces and tabs inside a line, and blank lines inside the text are kept.

So two programs that differ only in indentation have different keys ([ADR 0019](../../decisions/0019-multi-line-text-keeps-its-layout.md)).

Notes:

- `CacheEntry.Question` keeps the text exactly as supplied. Only the internal `CanonicalKey` is normalized.
- Under ignore-case, the dictionary may keep the first spelling it saw as the key. Lookups and removals compare case-insensitively.
- In `Ordinal` mode every string counts as canonical, so a white-space-only question is a valid key. An empty question is still rejected. In the normalized modes a white-space-only question is rejected with an `ArgumentException`.
- Unpaired surrogates or other text that cannot be normalized are matched as given (`QuestionKey.IsNfcOrUnnormalizable`).

### How `QuestionKey` stays allocation-free

`QuestionKey` (`src/Semdis.Abstractions/Matching/QuestionKey.cs`) answers "is this text already canonical?" without allocating:

- Text whose only white space is spaces is one line: it checks the ends and double spaces.
- Text with other white space is canonical only if it has several lines: line feeds as its only line breaks, no white space at the end of a line, and no blank first or last line.
- For NFC, it uses a `SearchValues<char>` built once over all 65,536 chars: surrogates, combining marks, Hangul Jamo, characters that are not NFC alone, and characters that follow in a decomposition. If the text has none of them it is already NFC and the allocating `IsNormalized` call is skipped. Ordinary text with curly quotes, dashes and Latin accents stays on the fast path.
- `CanonicalizeInto(span, destination)` writes into a caller buffer. It returns `-1` if NFC composition would not fit (for example U+0958 gets longer), and the caller then falls back to `Canonicalize`, which allocates.

## The read paths

![Lookup decision tree](../../assets/images/components/engine-lookup-decision.svg)

*Figure 4. Exact path on the left, semantic path on the right. The numbers match the lists below.*

### Exact: `FindExact(scope, question)` (`FindExactAsync`)

1. If `IsCanonical(question)`, use the text directly (fast path, no allocation). Otherwise canonicalize into a `stackalloc` buffer when the question is 512 chars or fewer, or into an `ArrayPool<char>` buffer when longer. A question that normalizes to nothing throws `ArgumentException`.
2. Find the partition for the scope. No partition means miss. Note the order on the non-canonical path: `FindExactSlow` looks up the partition *first*, and an unknown scope returns a miss without canonicalizing (a white-space-only question still throws). The figure shows canonicalizing first for simplicity.
3. Under the read lock, look up the key (for the buffer case, with the span-based alternate lookup so no string is built). Missing key means miss.
4. If `now >= ExpiresAtTimestamp` the entry is treated as a miss. Otherwise mark it referenced and return an exact hit with similarity `1`.

Why use this first: it needs no embedding, and computing an embedding is the expensive call. Callers should try `FindExact`, and embed only after a miss.

### Semantic: `FindSimilar(scope, embedding)` (`FindSimilarAsync`)

1. Validate the embedding: length must equal `scope.EmbeddingDimensions`, and the sum of squares must be a normal float (this rejects NaN, infinity, zero and tiny vectors). Invalid input throws `ArgumentException`, even when the scope is unknown. The overload with a `threshold` also checks it is in (0, 1].
2. Find the partition. None means miss.
3. Under the read lock, call `TryFindBest` on the index.
4. **Do not trust the plug-in:** reject a slot out of range, a score below the threshold (this also catches NaN), and an expired entry, even if the index returned them.
5. If a match guard is configured, call `Accept` on the single best candidate. A refusal means miss.
6. Mark the entry referenced and return a semantic hit with the measured similarity.

Only the single best candidate is considered. If it fails the guard or the threshold, the answer is a miss. There is no fallback to the runner-up; a caller that wants one asks for several candidates.

### Several candidates: `FindCandidates(scope, embedding, count, threshold)` (`FindCandidatesAsync`)

The same steps with `FindBest` instead of `TryFindBest`, in one hold of the read lock. The checks of steps 4 and 5 run on each entry, and one that fails is left out. An entry below `SimilarityThreshold` is a near miss and is not marked as referenced, so looking at it does not keep it in a full cache. Unlike `FindSimilar` it allocates the list it returns. See [several candidates](../abstractions/README.md#several-candidates).

### Threshold rules

- Range is greater than 0 and at most 1. The comparison is inclusive.
- Same direction scores `1`, thanks to the snap above.
- The threshold is per store (`SimilarityThreshold`), and a per-call overload can override it.

> **PLANNED - not built yet:** a hybrid lexical guard and sparse matching. The `IMatchGuard` seam exists and defaults to "no guard", but no lexical guard ships today.

## The write path

![Write path of TryStore](../../assets/images/components/engine-write-path.svg)

*Figure 5. The write path. Steps 5 to 8 run while the write lock is held.*

`Store(...)` (and `StoreAsync`) calls `TryStore(...)` and throws `CacheEntryTooLargeException` if it was rejected for size. `Store` also throws `ArgumentException` when `ExpectedScopeVersion` is set, because it cannot report a stale scope.

A store is always admitted, with two exceptions: the estimated size is above the per-entry cap, or the scope version is stale. Total limits are enforced **after** the insert by eviction, so with concurrent writers the limits can briefly be exceeded by the entries in flight.

Other details worth knowing:

- The embedding is copied into a new unit-length array. The caller's array or span is never kept and never changed.
- Entry ids come from `Guid.CreateVersion7` with the time of the configured `TimeProvider`.
- Tags are checked by `NormalizeTags`: each 1 to 128 chars with no leading or trailing white space, de-duplicated ordinally, at most 16 unique.
- Time to live: the entry value wins, `null` uses the store default, `Infinite` means never. The expiry is stored as a timestamp of the configured `TimeProvider` (`long.MaxValue` is never). A lifetime too long for the clock range counts as never expiring.
- Replacing an entry with the same key reuses the slot, so nothing is reshuffled.

## Eviction (CLOCK)

Eviction runs when `_count > MaxEntries` or `_bytes > MaxBytes` (strictly greater). Source: `EvictUntilWithinBudget` in `InMemoryStore.cs` and `Eviction/ClockEvictionPolicy.cs`.

How it works:

1. First drain every expired entry. Dropping dead data is better than dropping live data.
2. Ask the policy for a victim. `ClockEvictionPolicy` keeps a queue in insertion order. It takes the head and then:
   - skips entries already removed;
   - passes over the entry that was just stored once, so a write does not evict itself;
   - if the entry has the referenced flag (it was hit since the last pass) and the reprieve budget is not used up, clears the flag and puts it back (the "second chance");
   - otherwise returns it as the victim.
3. Take the partition write lock for the victim's scope and unlink it. If the partition is dead or the entry is already gone, count a "futile" attempt.
4. Repeat until within budget, the policy has nothing, or the futile limit is hit. The limit (`2 * (count + 1) + 1024`) stops a bad policy from making a writer spin forever.

Why CLOCK: a hit only sets a flag on the entry (`MarkReferenced`, which reads before writing so repeated hits do not dirty the cache line). The policy needs no call and no lock on the hit path, so `ObservesAccess` is `false`. A strict LRU would need a lock on every read.

The reprieve budget is `count + 16` (`InMemoryConstants.Store.EvictionReprieveSlack`). The queue is rebuilt when it grows past `2 * liveCount + 1024` entries, to drop removed ones. The queue and the expiry heap hold a small box per entry, not the entry itself. The store empties the box when it removes the entry, so the answer and vector are freed at once and only the empty box waits for the rebuild.

### The share of a tenant

One queue for the whole cache means that a tenant that writes a lot evicts everyone. With `MaxTenantShare`, the entries of one `TenantId`, over all its scopes, may hold at most that share of `MaxEntries` and of `MaxBytes`, whichever are set. The share is rounded down.

After a write, the steps above run first for the tenant that wrote, if it is over its share, and then for the whole cache. For the tenant they use a CLOCK queue of its own entries, whatever policy the cache has, so no live entry of another tenant is evicted in that step. In the step for the whole cache, a tenant that is over its share counts for its share only: its own step removes the rest.

It is a cap, not a reservation. What it does **not** promise:

- Shares that add up to more than 1 can still fill the cache. Then the eviction of the whole cache applies to everyone, quiet tenants included. To rule that out, keep the share times the number of tenants at 1 or less. That also holds when many threads write at once.
- A tenant cannot use more than its share, even when the rest of the cache is empty.
- Like the other limits, it can be exceeded briefly under concurrent writes. Other tenants lose no entries because of that.

An entry larger than the tenant's share of `MaxBytes` is rejected as too large. The accounting (`Eviction/TenantShares.cs`) exists only with the option on, and only for tenants that have entries. The reasons and the measured cost are in [ADR 0030](../../decisions/0030-a-tenant-share-is-a-cap-not-a-reservation.md).

## Expiry

- Entries with an expiry are added to `ExpiryTracker`, a `PriorityQueue` min-heap on the expiry timestamp, behind its own leaf lock (`src/Semdis.InMemory/Expiry/ExpiryTracker.cs`).
- **An expired entry is never returned**, even if it has not been physically removed yet. This is checked in the exact path, in the index scan, and again as a defensive check in the semantic path.
- There is **no background thread**. Physical removal happens in three places: up to 64 entries after each write (`DrainPerWrite`), without a limit when eviction is needed, and without a limit in `Compact()`.
- Removed entries stay in the heap until it is rebuilt (when it exceeds `2 * liveCount + 1024`). That is lazy deletion.
- `Compact()` also compacts the eviction queue and the expiry heap, and drops empty partitions. It returns the number of expired entries removed. For read-mostly workloads where few writes happen, call it on a timer: [`AddSweeper()`](../hosting-and-di/README.md#removing-expired-entries-on-a-timer) does that.

To test time, inject a fake `TimeProvider` (the tests use `FakeTimeProvider`, see `tests/Semdis.InMemory.Tests/TtlTests.cs`).

## Sizing

`DefaultSizeEstimator` (`Sizing/DefaultSizeEstimator.cs`) estimates an entry as:

- a fixed overhead of 232 bytes (entry object, response object, dictionary entry, list slot, id index node, eviction slot, rounding), plus
- the question string, the canonical key (only if it is a different string), the response string, and the float array, each rounded up to 8 bytes (`22 + 2 * length` for a string, `24 + 4 * dimensions` for the vectors), plus
- 48 bytes for a tag array and per tag the string size plus 8 for its slot and 80 for its place in the tag index, if there are tags, plus
- 24 bytes if the entry expires, plus
- 56 bytes if the answer has a `Usage` (the store adds these, whatever the estimator).

It assumes a 64-bit runtime. It is an **estimate**, not a measurement from the garbage collector. It does not count the shared `CacheScope`, partition objects, the box that the eviction queue and expiry heap hold for each entry (about 32 bytes), queue slots of removed entries, or the accounting of `MaxTenantShare`. The place of a tag in the tag index costs [less or more than 80 bytes](../../decisions/0007-core-engine-frozen-until-redesign.md#amendment-of-2026-12-24), depending on how many entries share the tag. The estimate is stored in `CacheEntry.EstimatedBytes` and tests pin its values. The estimator is called with no lock held. Numbers are in `InMemoryConstants.SizeEstimator`.

`IndexAwareSizeEstimator` wraps an estimator and adds `IVectorIndexFactory.EstimateBytesPerVector`. The `Semdis` package applies it whenever a vector index is configured. If you build an `InMemoryStore` by hand with an index that keeps extra memory, pass it yourself.

## Validation

| Input | Rule | Failure |
|---|---|---|
| Scope | Not null. Five non-white-space, well-formed UTF-16 strings and dimensions above zero. | `ArgumentNullException`, `ArgumentException` |
| Question | Not null or empty. White-space-only is rejected in the normalized modes. | `ArgumentException` |
| Response | Not null. | `ArgumentNullException` |
| Embedding | Length equals scope dimensions, finite, sum of squares is a normal float. | `ArgumentException` |
| Tags | At most 16, each 1 to 128 chars, no outer white space. | `ArgumentException` |
| Threshold per call | Greater than 0 and at most 1. | `ArgumentOutOfRangeException` |

Why test the squared norm with `float.IsNormal`: a NaN component gives NaN, an overflow gives infinity, and a zero or tiny vector gives zero or a subnormal number. One check rejects all of them, and taking the square root first could hide a sum that had already lost precision. Source: `src/Semdis.Abstractions/Embeddings/EmbeddingValidator.cs`.

## Invalidation and late writes

Every partition has a `Version`. `GetScopeVersion(scope)` (`GetScopeVersionAsync` on the contract) returns it, or, for a scope with no partition, the larger of the cache-wide "version floor" and the version recorded for that scope. Operations that remove data bump the version: the scope-checked `Remove(scope, entryId)` on success (a miss, or an entry of another scope, changes nothing), the store-wide `Remove(entryId)` on success, `RemoveScope`, `RemoveTenant` and `RemoveByTag`.

- `RemoveByTag` bumps the version **even if nothing matched**, because a late store may carry that tag.
- `RemoveByTag` gives up the write lock about every 5 ms (`InMemoryConstants.Store.MaxRemovalHold`), so lookups run between its removals. They can find entries that are not removed yet. It bumps the version before the first removal and again each time it holds the lock.
- `RemoveScope` or `RemoveByTag` on a scope with no partition records a new version for that scope alone and creates no partition, so removals cannot leak empty partitions, and an in-flight write to another scope keeps its token.
- `RemoveTenant` raises the version floor first, because a caller can hold a token for a scope of the tenant that has no partition. Then it runs `RemoveScope` on each partition of the tenant. The new floor also changes the version of scopes of other tenants without a partition, so a write on its way to one of them is refused once ([ADR 0032](../../decisions/0032-erasing-a-tenant-refuses-first-and-deletes-after.md)).
- A dropped partition records its version for its scope before it is unpublished. A new partition starts at the scope's recorded version (or the floor, if higher), and the record is then forgotten. So a token handed out for an old partition is never equal to a later version of the scope.
- The record is bounded (`InMemoryConstants.Store.AbsentScopeVersionCap`, 1024 scopes). When it is full, the store falls back to the old behaviour: it raises the cache-wide floor past every version handed out and clears the record. That is always safe, but it rejects in-flight writes to every scope without a partition, which only costs missed cache fills.
- A `TryStore` with a stale `ExpectedScopeVersion` for a scope with no partition is rejected without creating the partition.

The store compares `ExpectedScopeVersion` for equality under the write lock. See [Abstractions](../abstractions/README.md#late-write-protection-in-practice) for the caller's steps. Tokens only mean something inside one process.

## Invariants the code keeps

| # | Invariant | Why |
|---|---|---|
| 1 | Key map, entry list, index and expiry array stay slot-aligned. | The slot is the join key. |
| 2 | Plug-in call first, then change state. | A plug-in may throw and the store must stay consistent. |
| 3 | One thread unlinks an entry (sets the `Removed` flag under the write lock) and only it refunds bytes, count and the id map. | Counters stay exact while eviction, expiry and removal race. |
| 4 | Lock order and leaf locks. User code never re-enters the store. | No deadlock. |
| 5 | Per-scope absent versions and the version floor change only under the partition gate; a scope's version never goes back; the record holds at most `AbsentScopeVersionCap` scopes and never one with a published partition. | Tokens are never reused after an invalidation or drop. Invalidating one absent scope normally does not reject other scopes' writes; when more than the cap of absent-scope records accumulate, or a tenant is removed, the store raises the cache-wide floor, which is safe but can reject in-flight first writes in other scopes. |
| 6 | Version bump on `RemoveByTag` with no match and on `RemoveScope` of an absent scope. | A late store might still arrive. |
| 7 | Expired entries are never returned. | Correctness of the time to live. |
| 8 | Lazy structures are bounded: heap and queue rebuilt above `2 * live + 1024`, empty partitions swept above `count + 1024`. | Memory does not grow without bound. |
| 9 | The just-stored entry is passed over once, and the futile limit stops a spinning eviction loop. | A store does not evict itself and a writer cannot spin forever. |
| 10 | Stored vectors are private unit-length copies. Queries are never normalized. | Cheap ranking and no caller-owned memory is kept. |
| 11 | Plug-in results are distrusted. | A buggy index cannot return expired or low-scoring entries. |
| 12 | The tag index holds exactly the tags of the linked entries. | Removal by tag misses nothing, and a removed entry does not stay in memory. |
| 13 | With `MaxTenantShare`, what is counted for a tenant equals its linked entries, and a tenant without entries has no accounting. | Eviction takes the right amount, and tenant ids are unbounded. |

The store has internal test hooks for these: `ValidateInvariants()`, `ExpiryHeapLength`, `PartitionCount`, `EvictionQueueLength`, `TrackedTenantCount` and `IsAnyLockHeldByCurrentThread()` (used from `tests/Semdis.InMemory.Tests/`).

## Performance notes and zero-allocation design

The engine is written so the hot path does not allocate. Where it is documented and checked: the engine's class remarks, and tests that measure allocated bytes such as `tests/Semdis.InMemory.Tests/ComponentAllocationTests.cs` and `NormalizedExactTests.cs`. This page gives no timing numbers because none are recorded here.

| Technique | Where | Effect |
|---|---|---|
| Span-based keys with `GetAlternateLookup<ReadOnlySpan<char>>()` | `Partition.SpanIndex` | Exact lookup builds no string. |
| `stackalloc` up to 512 chars, `ArrayPool<char>` beyond | `FindExactSlow` | Canonicalizing is allocation-free except for rare NFC composition. |
| `SearchValues<char>` | `QuestionKey` | Fast "already canonical" test. |
| Struct scorer with static abstract members | `FlatVectorIndex<TScorer>` | No interface calls in the scan loop. |
| SIMD dot and sum of squares | `TensorPrimitives` | Fast scoring. |
| `readonly struct` results | `CacheLookupResult`, `StoreResult` | A hit or miss allocates nothing. |
| Query kept as a span | `FindSimilar` | No copy of the caller's embedding. |
| Reader lock per scope | `Partition.Lock` | Lookups run side by side unless a write is waiting. |
| Referenced flag instead of a policy call | `CacheEntry.MarkReferenced` | No lock on the hit path. |
| `BannedSymbols.Engine.txt` | repo root | The build bans LINQ and `Task.Run` in the engine. |

Costs to be aware of: a semantic lookup is a linear scan of one scope (much cheaper per entry with the two-step index; the HNSW index avoids it), a store allocates (the entry and the unit vector), removing by tag costs what it removes and holds the write lock meanwhile, and a lookup of decomposed Unicode allocates a small buffer.

## Limits at a glance

| Limit | Value |
|---|---|
| Tags per entry | 16 (`CacheEntryOptions.MaxTags`) |
| Tag length | 1 to 128 chars (`MaxTagLength`) |
| Entries, bytes, bytes per entry | Optional. You set them. |
| Drained per write | 64 expired entries |
| Stack buffer for canonicalizing | 512 chars |
| Question length | No maximum. |
| Process scope | One process. Nothing is shared or synchronized across processes or replicas. |

## Open steps, and known follow-ups

Four steps of the engine plan are open: better match checks, scans that do not block writers, limits that are exact under concurrent writes, and smaller contracts ([ADR 0007](../../decisions/0007-core-engine-frozen-until-redesign.md)). The ideas in this page (partitions, flat scan, CLOCK, lazy expiry) describe the current design and may change.

### Known follow-ups

These come from reading the code, not from a tracker.

- A few messages are still inline strings rather than constants: the tag errors in `InMemoryStore.NormalizeTags`, the `InvalidOperationException` messages in `Partition.cs`, and the "Counters drifted" message in `ValidateInvariants`. The repo rule is that constants live in `Constants/InMemoryConstants.cs`.
- `Partition` and `ExpiryTracker` are concrete internal classes with no interface. That fits "internal for bookkeeping", but it means they cannot be swapped.
- `InMemoryStore` is a public class that is not `sealed` and has no `virtual` members. What consumers may rely on (the class, or only `ISemdisStore`) is a question for step 5.
- Only the flat index and cosine scorer ship. A factory for other scorers does not exist.

> **PLANNED - not built yet:** more index algorithms, a hybrid lexical guard, and a standalone Semdis server. None of these exist in the repo today. The other `ISemdisStore` implementations are the [database stores](../../extending/storage-providers.md), which do not use this engine.

## Related

- [Internals page with diagrams](internals.html)
- [Abstractions: the contracts](../abstractions/README.md)
- [Hosting and DI](../hosting-and-di/README.md)
- [Chat middleware](../chat-middleware/README.md)
- [Code flow](../../code-flow/README.md) and [illustrated code flow](../../code-flow/index.html)
- [Extending: stores, indexes, eviction](../../extending/README.md)
- [Engineering rules](../../engineering/README.md)
- [Decisions](../../decisions/README.md)
