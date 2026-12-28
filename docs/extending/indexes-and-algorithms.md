# Indexes and algorithms

**What this is:** the guide to the parts that decide *which cached entry matches a question*: the vector index (how the nearest neighbour is found), the similarity scorer (the math), the match guard (a last veto), the question normalizer (exact-match keys) and the eviction policy (what to drop when full). Read it when you want a faster or smarter matcher, such as IVF, or a simple custom rule. All of these plug into `Semdis.InMemory` today.

> **Experimental:** `IVectorIndex`, `IVectorIndexFactory`, `IMatchGuard`, `IQuestionNormalizer`, `QuestionNormalizerBase`, `IEvictionPolicy`, `EvictionPolicyBase`, `ISizeEstimator` and `IQuestionNormalizerFactory` carry `[Experimental("SEMDIS001")]`. Add `<NoWarn>SEMDIS001</NoWarn>` to your project to use them. They may change in any release, and the engine plug-ins among them [stay experimental after 1.0](../../STABILITY.md#experimental-apis). `ISimilarityScorer` is not experimental.

## Where these parts run

`InMemoryStore` (`src/Semdis.InMemory/InMemoryStore.cs`) splits data into one partition per `CacheScope`. Each partition owns its own vector index, made by your `IVectorIndexFactory` with the scope's embedding dimensions. A reader-writer lock guards each partition: lookups take the read lock, changes take the write lock. Your index, guard and eviction hooks run **inside those locks**, which is why the rules below are strict.

Lookup order for a semantic hit: normalizer (exact key, no embedding) then, on a miss, vector index (best neighbour at or above the threshold), then match guard (veto).

## The vector index

`IVectorIndex` is in `src/Semdis.Abstractions/Interfaces/IVectorIndex.cs`. The default is `FlatVectorIndex<CosineUnitScorer>`, an exhaustive scan (`src/Semdis.InMemory/Indexing/FlatVectorIndex.cs`). `UseTwoStepIndex()` switches to a [faster one with the same answers](#the-two-step-index), and `UseHnswIndex()` to an [approximate one for very large scopes](#the-hnsw-index).

### Which index to choose

| Entries in one scope | Choose | Why |
|---|---|---|
| up to a few hundred | the default flat scan | exact, and it takes only microseconds |
| up to about 100,000 | `UseTwoStepIndex()` | exact, and writes stay cheap |
| more | `UseHnswIndex()` | faster lookups, but they can miss a match, an insert takes about half a millisecond, and [removing many entries at once](#the-hnsw-index) takes seconds |

With 29,000 real questions both take about the same time, 0.2 to 0.4 ms. With 100,000 real questions on x64 servers the HNSW index took about 0.3 ms and the two-step index 0.6 to 1.7 ms. We would still take the exact answers at that size. We have not timed any index in a larger scope, so measure your own data before you choose it. The times are for 384 dimensions, those for 29,000 on an Apple M1 Pro ([all numbers](../engineering/benchmarks.md#hnsw-index)). Count the entries of **one scope**, not of the cache: each tenant and context has an index of its own. A cache has one kind of index, so the last `Use...Index()` call wins.

### The contract

| Member | Contract |
|---|---|
| `int Dimensions`, `int Count` | Fixed dimensions; number of vectors held. |
| `int Add(float[] unitVector)` | Add a unit-length vector and return its slot. Slots are **dense and positional**: slot `i` is entry `i` of the partition. |
| `void Replace(int slot, float[] unitVector)` | Overwrite the vector in a slot (the exact-key replace path). |
| `int RemoveAt(int slot)` | Remove with **swap-with-last**: the last vector moves into `slot`. Return the old slot of the moved vector, or -1 when none moved. The store depends on this. |
| `void Clear()` | Drop everything. |
| `bool TryFindBest(ReadOnlySpan<float> query, float queryNorm, float minScore, ReadOnlySpan<long> expiresAtTimestamps, long now, out VectorMatch best)` | Find the single best live slot with a score of at least `minScore`. `VectorMatch` is `(int Slot, float Score)`. |
| `int FindBest(ReadOnlySpan<float> query, float queryNorm, float minScore, ReadOnlySpan<long> expiresAtTimestamps, long now, Span<VectorMatch> best)` | Find up to `best.Length` different live slots, best first, and return how many. Optional: the default calls `TryFindBest` again for each one, with the slots already found marked as expired. Implement it if your index can find several in one search. |

Rules the store relies on (from the XML docs and `tests/Semdis.InMemory.Tests`):

- **Not thread-safe by itself.** The partition lock protects it. Search runs under the read lock, so concurrent searches must be safe and must not mutate anything. Add, replace, remove and clear run under the write lock.
- **Mutators must not throw.** The store calls them before it changes its own state.
- **Skip expired slots.** A slot is expired when `now >= expiresAtTimestamps[slot]`. `long.MaxValue` means never expires.
- **Vectors are unit length; the query is not.** Divide a raw dot product by `queryNorm` to get cosine.
- **Return a cosine-like score in [-1, 1].** Scores within 1e-5 of 1 are snapped to 1 (`InMemoryConstants.Scoring.NearIdenticalTolerance`).
- **No tag filter.** A search sees every live slot of the scope.
- **The store does not trust you.** A slot out of range, an expired entry, a NaN or a score under the threshold is treated as a miss.
- **No async, no persistence.**

`IVectorIndexFactory` has two members:

- `Create(int dimensions)` is called once per scope partition.
- `EstimateBytesPerVector(int dimensions)` is the memory your index keeps per vector *besides* the vector itself. The default is 0. The `Semdis` package adds it to every entry's estimated size, so it counts against `MaxBytes`. A factory that wraps another one should forward the call. If you build an `InMemoryStore` by hand, wrap the size estimator yourself:

```csharp
var index = new TwoStepVectorIndexFactory();
var store = new InMemoryStore(
    new InMemoryStoreOptions { SimilarityThreshold = 0.9f, MaxBytes = 256 * 1024 * 1024 },
    new InMemoryStoreComponents
    {
        VectorIndexFactory = index,
        SizeEstimator = new IndexAwareSizeEstimator(new DefaultSizeEstimator(), index),
    });
```

### The two-step index

`TwoStepVectorIndex` (`src/Semdis.InMemory/Indexing/TwoStepVectorIndex.cs`) returns the same slot and score as the flat scan, much sooner. Turn it on with `UseTwoStepIndex()`; the [settings](../components/configuration/README.md#twostepindexoptions) are on the configuration page.

It also keeps each vector as one signed byte per dimension, split in a *slice* (the first third) and the *rest*. For each vector, a lookup works out the **most** it could score:

1. From the slice alone, assuming the rest matches perfectly. Below the threshold? Skip it. Most vectors stop here.
2. From the slice and the rest. Below the threshold, or below the best so far? Skip it. Nearly all others stop here.
3. What is left gets the full comparison, exactly as in the flat scan.

The maximum includes the error made by compressing and by rounding, so a vector that could win is never skipped. Compression decides what to skip, never what to return.

| Use it when | Stay with the flat scan when |
|---|---|
| a scope holds more than a few hundred entries | scopes are small (under `MinEntries` it scans directly anyway) |
| vectors have 192 to about 25,000 dimensions | memory matters more than lookup time: it adds about a quarter to the vectors |

How much faster depends on the processor, the model and the threshold: about 6x to 12x in [our measurements](../engineering/benchmarks.md#flat-scan-against-two-step-index) on an ARM processor, and 3x to 22x on four x64 server processors. Measure on your own server with `dotnet run -c Release --project eval/Semdis.Eval -- --search 29200`.

### The HNSW index

`HnswVectorIndex` (`src/Semdis.InMemory/Indexing/HnswVectorIndex.cs`) finds matches in very large scopes without looking at every entry. Turn it on with `UseHnswIndex()`; the [settings](../components/configuration/README.md#hnswindexoptions) are on the configuration page.

> **It is approximate.** A lookup can miss a stored match. That costs a call to the model, as any miss does. It never gives a wrong answer: the score is the exact one, and an entry below the threshold is never returned.

It keeps a graph, in which every vector is linked to some near ones. A lookup starts at one vector and always goes on to the nearest one it has seen, until the best 64 (`SearchCandidates`) do not get better. Some vectors are also on higher levels with fewer vectors and longer links, so the first steps cover a long way.

What you should know:

- **Scopes under `MinEntries` (10,000) are scanned** and stay exact. When a scope reaches it, each write links four entries, and lookups scan until all are linked.
- **Writes are slower**: about 0.4 to 0.5 ms for an insert and 0.15 ms for a removal, while lookups of that scope wait. If a scope is written to hundreds of times a second, prefer the two-step index.
- **Removing a large tag takes long.** `RemoveByTagAsync` and `RemoveBySourceAsync` repair the graph for each entry: 50,000 of 100,000 made-up entries took 7 seconds, against 0.1 seconds with the two-step index. Lookups of the scope run in between, and can find entries that are not removed yet. One waited 0.1 seconds at most in our measurements. Writes to the scope run in between too, but [an answer whose computation began before the removal ended is not saved](../components/cache-engine/README.md#invalidation-and-late-writes). To drop everything, use `InvalidateScopeAsync`: it drops the whole graph and stays fast.
- **Removed entries leave the graph at once.** Their neighbours are linked to each other, so the graph does not get worse with time and is never rebuilt.
- **Expired entries slow lookups down until they are removed**, because a lookup walks past them without counting them. When it has met too many it scans the scope instead, which is exact. So with nearly everything expired a lookup takes about 1.5 times as long as the flat scan, not longer ([numbers](../engineering/benchmarks.md#hnsw-index)). Use the [sweeper](../components/hosting-and-di/README.md#removing-expired-entries-on-a-timer) if a cache has many expiring entries and few writes.

In our measurements the default settings missed no match at 0.80 or higher. Your data can differ. Measure it with `dotnet run -c Release --project eval/Semdis.Eval -- --search 29200`, which counts the different answers. If there are any, raise `SearchCandidates`. It has not been measured on x64.

The parts: `HnswNodes` stores the links, `HnswLinker` decides which there are, `HnswSearch` walks through them, `HnswSlots` knows which slots a node stands for, and `HnswGraph` puts them together. Why it is built this way is in [ADR 0031](../decisions/0031-hnsw-index-is-opt-in-and-keeps-its-graph-whole.md).

### Sketch: wrap the flat index (compiles)

Start from a decorator. It shows every member without writing search code, and it is the skeleton where another index would go.

```csharp
using Semdis.Abstractions.Indexing;
using Semdis.Abstractions.Interfaces;
using Semdis.InMemory.Indexing;

public class CountingIndex(IVectorIndex inner) : IVectorIndex
{
    public long Searches { get; private set; }
    public int Dimensions => inner.Dimensions;
    public int Count => inner.Count;
    public int Add(float[] unitVector) => inner.Add(unitVector);
    public void Replace(int slot, float[] unitVector) => inner.Replace(slot, unitVector);
    public int RemoveAt(int slot) => inner.RemoveAt(slot);
    public void Clear() => inner.Clear();

    public bool TryFindBest(ReadOnlySpan<float> query, float queryNorm, float minScore,
        ReadOnlySpan<long> expiresAtTimestamps, long now, out VectorMatch best)
    {
        Searches++; // sketch only; real code would use Interlocked
        return inner.TryFindBest(query, queryNorm, minScore, expiresAtTimestamps, now, out best);
    }
}

public class CountingIndexFactory : IVectorIndexFactory
{
    public IVectorIndex Create(int dimensions) =>
        new CountingIndex(new FlatVectorIndex<CosineUnitScorer>(dimensions));

    // Wrapping an index that keeps extra memory? Forward EstimateBytesPerVector too.
}

// Plug it in:
var cache = SemdisCache.Create("faq", b => b
    .UseEmbeddingGenerator(generator)
    .Configure(o => o.SimilarityThreshold = 0.9f)
    .UseVectorIndex(_ => new CountingIndexFactory()));
```

## The similarity scorer

`ISimilarityScorer` (`src/Semdis.InMemory/Interfaces/ISimilarityScorer.cs`) has two **static abstract** members:

```csharp
static abstract float Score(ReadOnlySpan<float> query, float[] unitVector);
static abstract float Finish(float bestRawScore, float queryNorm);
```

`Score` runs for every stored vector; `Finish` runs once on the winner to turn the raw best score into the reported similarity.

**Why a struct with static members?** `FlatVectorIndex<TScorer>` requires `where TScorer : struct, ISimilarityScorer`. The JIT builds a separate copy of the scan loop for each scorer struct and inlines `Score`. There is no interface call and no allocation in the hottest loop. The cost is that you cannot hold a scorer as a normal interface instance, and it is not reachable from the builder.

```csharp
using Semdis.InMemory.Indexing;
using Semdis.InMemory.Interfaces;

public readonly struct PlainDotScorer : ISimilarityScorer
{
    public static float Score(ReadOnlySpan<float> query, float[] unitVector)
    {
        float sum = 0f;
        for (int i = 0; i < unitVector.Length; i++) { sum += query[i] * unitVector[i]; }
        return sum;
    }

    public static float Finish(float bestRawScore, float queryNorm) =>
        Math.Clamp(bestRawScore / queryNorm, -1f, 1f);
}

public class PlainDotIndexFactory : IVectorIndexFactory
{
    public IVectorIndex Create(int dimensions) => new FlatVectorIndex<PlainDotScorer>(dimensions);
}
```

The shipped `CosineUnitScorer` does the same with `TensorPrimitives.Dot` and snaps near-1 results to 1 (`src/Semdis.InMemory/Indexing/CosineUnitScorer.cs`). Copy its `Finish`, because the store re-checks the score against the threshold. The metric is assumed to be cosine over unit vectors. A different metric (L2, say) must still report a value comparable with a cosine threshold, or the threshold loses its meaning.

## Adding IVF or another quantization (PLANNED)

> **PLANNED - not built yet:** no other index ships than the three above. The notes below say how to add one *today* through `IVectorIndexFactory`, and where the contract fights you.

| Algorithm | Idea | Fit with the contract | Watch out for |
|---|---|---|---|
| **IVF** (clusters) | Cluster vectors, search only the nearest clusters | Good for large scopes | Needs training data to build centroids. Start flat, train after N entries, rebuild when the data drifts. A rebuild must not break the "mutators must not throw" rule |
| **Quantization** (product, binary) | Store smaller vectors, score faster. The two-step index already does this with signed bytes, without approximating | Good as an inner step | The index receives the full `float[]` and may keep it. Keep a compact copy for the scan, then **re-score the best few with the exact vector** so the reported score is a true cosine. The store re-checks the threshold on what you return |
| **Flat with SIMD or GPU** | Same search, faster math | Use `ISimilarityScorer` | Only the scoring step changes |

Constraints that apply to all of them (from the contract above):

1. One index per scope partition, created by your factory. Many small scopes means many small indexes. Make small indexes cheap, for example fall back to a flat scan below a size limit.
2. Slots are dense. If your structure uses its own ids, keep a map and honour swap-remove.
3. Return only live results. Check `expiresAtTimestamps[slot]` and keep searching if the best candidate is expired.
4. `TryFindBest` returns one result. If your algorithm finds top-k internally, re-rank and return the best, and implement `FindBest` to return them all.
5. Keep memory in mind: the in-memory size budget (`ISizeEstimator`) counts the entry, not your index structure. Return what your index adds per vector from `EstimateBytesPerVector`, so the budget sees it.
6. Add tests in the style of `tests/Semdis.InMemory.Tests` (`EngineHardeningTests` covers misbehaving indexes): a result with a bad slot, an expired entry and a result below the threshold must each be a miss.

For an exact index, copy `tests/Semdis.InMemory.Tests/TwoStepIndexEquivalenceTests.cs`, which makes the same random changes to both indexes and compares every answer. For an approximate one, start from `HnswIndexModel.cs` and `HnswIndexTests.cs` there: whatever the index returns must be live and have the exact score, and the tests count how often it is the best.

## The match guard and hybrid lexical matching

`IMatchGuard` (`src/Semdis.Abstractions/Interfaces/IMatchGuard.cs`) is a single method:

```csharp
bool Accept(in MatchCandidate candidate);
```

`MatchCandidate` is a `readonly ref struct` with `Query` (the query vector span), `Entry` (the winning `CacheEntry`) and `Score`. The store calls it **once, on the winner only**, while the scope read lock is held. If you reject, the result is a miss; the store does not try the second-best. A caller that asks for several candidates (`FindCandidatesAsync`) gets each entry found checked, without those you reject.

```csharp
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Matching;

public class StrictTagGuard(float minScoreForUntagged) : IMatchGuard
{
    public bool Accept(in MatchCandidate candidate) =>
        candidate.Entry.Tags.Count > 0 || candidate.Score >= minScoreForUntagged;
}

// .UseMatchGuard(_ => new StrictTagGuard(0.95f))
```

Rules: fast, thread-safe, no calls back into the store, and any lock you take must be a leaf lock.

> **PLANNED - not built yet:** a hybrid lexical guard (also require shared keywords, numbers or names between the question and the cached question) would stop "How do I cancel my order?" matching "How do I cancel my subscription?" when the embedding score is high but the nouns differ. **It cannot be written on today's signature.** The guard sees the cached entry's `Question`, but not the *query text*: `ISemdisStore.FindSimilar(scope, embedding[, threshold])` takes only a vector. Two designs are possible and neither is decided: (a) pass the query text through `FindSimilar` and `MatchCandidate`, which changes `ISemdisStore` and every provider; (b) add a separate "re-rank" step in the facade before the store result is returned, which keeps the store contract stable. The second one can now build on `FindCandidatesAsync`, which returns the second-best too.

## Sparse and lexical retrieval (PLANNED)

There is no seam for sparse retrieval (BM25, SPLADE and similar). `IEmbedder` returns only a dense `ReadOnlyMemory<float>`, `IVectorIndex.TryFindBest` takes only a dense span, and `ISemdisStore.FindSimilarAsync` has no text or sparse input.

A plan would need, in order:

1. A way for an embedder (or a second component) to produce a sparse representation next to the dense one. Pseudocode only, names not decided: `ISparseEncoder.Encode(string) -> SparseVector`.
2. A store or index method that accepts dense and sparse queries and fuses the scores, for example reciprocal-rank fusion or a weighted sum. Pseudocode: `FindHybrid(scope, dense, sparse, text)`.
3. A scope rule: sparse vocabulary or model changes must also change the scope, as dense model id does now.
4. Provider support: pgvector plus full-text search, Redis search, Qdrant sparse vectors and MongoDB text search could carry it natively, which argues for doing it in the store contract rather than the in-memory index.

This is a design direction, not a commitment.

## Question normalizers

The normalizer defines when two questions are "the same text" for the exact-match fast path. It does not affect semantic matching.

`IQuestionNormalizer` (`src/Semdis.Abstractions/Interfaces/IQuestionNormalizer.cs`) has `KeyComparer`, `IsCanonical(ReadOnlySpan<char>)`, `Canonicalize(string)` and `CanonicalizeInto(ReadOnlySpan<char>, Span<char>)`. Derive from `QuestionNormalizerBase` (`src/Semdis.Abstractions/Matching/QuestionNormalizerBase.cs`): you write `KeyComparer`, `IsCanonical` and `CanonicalizeInto`, and the base builds `Canonicalize` with a growing buffer.

Contract:

- `IsCanonical(text)` is true when `Canonicalize(text)` would return the same text. It must not allocate; the store uses it to skip work on already-clean input.
- `CanonicalizeInto` writes into `destination` and returns the length, or **-1** when the buffer is too small. The base class then retries with a bigger buffer (starts at 16 chars, doubles up to 8 times, then throws `InvalidOperationException`; constants in `AbstractionsConstants.Buffers`).
- `KeyComparer` compares canonical keys. It must also implement `IAlternateEqualityComparer<ReadOnlySpan<char>, string>`, so the store can look up without allocating. `StringComparer.Ordinal` does.
- Thread-safe. An empty canonical form means "no content": the store rejects the question with `ArgumentException`.
- The normalizer decides *exact* matches only. If you strip too much, two different questions can share a key and the second **replaces** the first.

```csharp
using Semdis.Abstractions.Matching;

public class PunctuationFreeNormalizer : QuestionNormalizerBase
{
    public override StringComparer KeyComparer => StringComparer.Ordinal;

    public override bool IsCanonical(ReadOnlySpan<char> text)
    {
        bool previousSpace = true; // also catches a leading space
        foreach (char c in text)
        {
            if (char.IsUpper(c) || !(char.IsLetterOrDigit(c) || c == ' ') || (c == ' ' && previousSpace))
            {
                return false;
            }
            previousSpace = c == ' ';
        }
        return text.IsEmpty || !previousSpace;
    }

    public override int CanonicalizeInto(ReadOnlySpan<char> text, Span<char> destination)
    {
        int written = 0;
        bool pendingSpace = false;
        foreach (char c in text)
        {
            if (!char.IsLetterOrDigit(c)) { pendingSpace = true; continue; }
            int needed = written + (pendingSpace && written > 0 ? 2 : 1);
            if (needed > destination.Length) { return -1; }
            if (pendingSpace && written > 0) { destination[written++] = ' '; }
            pendingSpace = false;
            destination[written++] = char.ToLowerInvariant(c);
        }
        return written;
    }
}

// .UseNormalizer(_ => new PunctuationFreeNormalizer())
```

Built-ins for comparison: `UnicodeQuestionNormalizer` (Unicode NFC; trims and collapses white space on one line, keeps line breaks and indentation on several; optional ignore-case) and `OrdinalQuestionNormalizer` (no change), both in `src/Semdis.Abstractions/Matching/`, so a store provider can reuse them. `ExactMatchMode` (`Normalized`, `NormalizedIgnoreCase`, `Ordinal`) picks between them through `IQuestionNormalizerFactory`.

## Eviction policies

When the cache goes over `MaxEntries` or `MaxBytes`, the store asks the eviction policy for victims. Derive from `EvictionPolicyBase` (`src/Semdis.Abstractions/Eviction/EvictionPolicyBase.cs`). You must write `Length`, `OnAdded`, `TryTakeVictim` and `Compact`. `ObservesAccess` (default `false`) and `OnAccessed` (default no-op) are virtual.

| Member | Called | Rules |
|---|---|---|
| `OnAdded(entry, liveCount)` | Under the entry's partition **write** lock | Track the entry. Do not call back into the store |
| `OnAccessed(entry)` | Under the partition **read** lock, only if `ObservesAccess` is true | Must be wait-free |
| `TryTakeVictim(ref justAdded, ref reprieveBudget, out victim)` | No partition lock | Return a *distinct, still-tracked* entry each time, or false when empty. The store skips victims it cannot remove and gives up after a bounded number of failures |
| `Compact()` | No partition lock | Drop bookkeeping for removed entries. It only runs when the application calls `CompactAsync` (or `InMemoryStore.Compact`) |
| `Length` | Any time | Number of tracked entries |

The store does not tell a policy when it removes an entry (a replaced answer, expiry, `RemoveScope` and so on). An entry you hold with a normal reference keeps its answer and vector in memory, and `MaxBytes` no longer counts it. So hold entries weakly (`WeakReference<CacheEntry>`), and drop dead slots yourself in `OnAdded` when they outnumber the live entries, as the sample below does.

All members can run concurrently, so the policy locks itself, and any lock it takes must be a **leaf** lock (never held while calling the store). One policy instance serves one store, which is why `UseEvictionPolicy` takes a factory. `ISemdisCacheBuilder.UseEvictionPolicy(ctx => policy)` is the entry point.

```csharp
using System.Diagnostics.CodeAnalysis;
using Semdis.Abstractions.Eviction;
using Semdis.Abstractions.Results;

public class FifoEvictionPolicy : EvictionPolicyBase
{
    private readonly Lock _gate = new();
    private Queue<WeakReference<CacheEntry>> _queue = new(); // weak, so a removed entry is not kept alive

    public override int Length { get { lock (_gate) { return _queue.Count; } } }

    public override void OnAdded(CacheEntry entry, int liveCount)
    {
        lock (_gate)
        {
            _queue.Enqueue(new WeakReference<CacheEntry>(entry));
            // Removed entries leave empty or dead slots behind. Drop them before they outnumber the live ones.
            if (_queue.Count > (2 * liveCount) + 16) { Rebuild(); }
        }
    }

    public override bool TryTakeVictim(ref CacheEntry? justAdded, ref int reprieveBudget,
        [NotNullWhen(true)] out CacheEntry? victim)
    {
        lock (_gate)
        {
            while (_queue.TryDequeue(out WeakReference<CacheEntry>? slot))
            {
                if (slot.TryGetTarget(out victim) && !victim.IsRemoved) { return true; }
            }
        }
        victim = null;
        return false;
    }

    public override void Compact()
    {
        lock (_gate) { Rebuild(); }
    }

    private void Rebuild() =>
        _queue = new(_queue.Where(slot => slot.TryGetTarget(out CacheEntry? entry) && !entry.IsRemoved));
}
```

The default `ClockEvictionPolicy` (`src/Semdis.InMemory/Eviction/ClockEvictionPolicy.cs`) is a second-chance CLOCK. It sets only a flag on the entry on a hit (`CacheEntry.MarkReferenced`), so hits stay allocation-free. A policy that needs every access (LFU, LRU) sets `ObservesAccess` to true and pays a cost on the read path, so keep `OnAccessed` tiny.

> **Careful:** `ObservesAccess` is read once when the store is created. Do not change it later.

With [`MaxTenantShare`](../components/cache-engine/README.md#the-share-of-a-tenant), a tenant over its share evicts its own entries with CLOCK, not with your policy. Your policy still decides the evictions of the whole cache.

## Size estimators

`ISizeEstimator.Estimate(question, canonicalKey, response, dimensions, tags, hasExpiry)` returns the byte count that becomes `CacheEntry.EstimatedBytes` and is counted against `MaxBytes` and `MaxEntryBytes`. It runs with no lock held. The default, `DefaultSizeEstimator` (`src/Semdis.InMemory/Sizing/DefaultSizeEstimator.cs`), assumes 64-bit .NET object layout. Memory that belongs to the vector index does not need a new estimator: report it from `IVectorIndexFactory.EstimateBytesPerVector`. Replace the estimator only if something else uses memory the default cannot see.

## Putting it together

```csharp
var cache = SemdisCache.Create("faq", b => b
    .UseEmbeddingGenerator(generator)
    .Configure(o => o.SimilarityThreshold = 0.9f)
    .UseVectorIndex(_ => new CountingIndexFactory())
    .UseMatchGuard(_ => new StrictTagGuard(0.95f))
    .UseEvictionPolicy(_ => new FifoEvictionPolicy()));
```

All sketches on this page were compiled against the repo with `SEMDIS001` suppressed. They are illustrations, not tuned or tested for production.

## Related

- [Extending Semdis](README.md)
- [Storage providers](storage-providers.md), where a database index replaces `IVectorIndex`
- [Embedders](embedders.md)
- [Components: cache engine](../components/cache-engine/README.md)
- [Components: abstractions](../components/abstractions/README.md)
- [Code flow](../code-flow/README.md)
- [Decisions](../decisions/README.md)
