# Configuration reference

**What this is:** every option you can set in Semdis, with its type, its default, what it means and what values are valid. It covers the cache options, the embedding settings, the limits, the in-memory store options, the chat middleware options (including timeouts and bypass switches) and the dashboard options. It ends with a full `appsettings.json` example, the same settings in code, and the reason constants live in one file per package. Read it when you tune a cache or when a startup validation message tells you a value is wrong.

Defaults on this page come from the constants files, so they are the real values: `src/Semdis/Constants/SemdisConstants.cs`, `src/Semdis.InMemory/Constants/InMemoryConstants.cs` and `src/Semdis.Extensions.AI/Constants/ChatConstants.cs`. (The two dashboard options are plain switches that default to `false`.) How layers combine is explained in [hosting-and-di](../hosting-and-di/README.md#options-layering).

## Which options class is for what

| Class | Package | Used for | Source |
|---|---|---|---|
| `SemdisCacheOptions` | `Semdis` | One named cache: threshold, matching mode, TTL | `src/Semdis/SemdisCacheOptions.cs` |
| `SemdisLimitsOptions` | `Semdis` | Size limits, at `SemdisCacheOptions.Limits` | `src/Semdis/SemdisLimitsOptions.cs` |
| `SemdisEmbeddingOptions` | `Semdis` | Embedding model identity, at `SemdisCacheOptions.Embedding` | `src/Semdis/SemdisEmbeddingOptions.cs` |
| `SemdisSweeperOptions` | `Semdis` | The background removal of expired entries, turned on with `AddSweeper()` | `src/Semdis/SemdisSweeperOptions.cs` |
| `SemdisCircuitBreakerOptions` | `Semdis` | The circuit breakers in front of the store and the embedder, turned on with `AddCircuitBreaker()` | `src/Semdis/SemdisCircuitBreakerOptions.cs` |
| `InMemoryStoreOptions` | `Semdis.InMemory` | The engine itself. You set it directly only when you build an `InMemoryStore` by hand. `CacheComposer` fills it from `SemdisCacheOptions`. | `src/Semdis.InMemory/InMemoryStoreOptions.cs` |
| `HnswIndexOptions` | `Semdis.InMemory` | The approximate HNSW vector index of one cache, turned on with `UseHnswIndex()` | `src/Semdis.InMemory/Indexing/HnswIndexOptions.cs` |
| `TwoStepIndexOptions` | `Semdis.InMemory` | The two-step vector index of one cache, turned on with `UseTwoStepIndex()` | `src/Semdis.InMemory/Indexing/TwoStepIndexOptions.cs` |
| `SemdisChatOptions` | `Semdis.Extensions.AI` | The chat middleware of one cache, with `Timeouts` and `Bypass` inside | `src/Semdis.Extensions.AI/Options/SemdisChatOptions.cs` |
| `SemdisDashboardOptions` | `Semdis.Dashboard` | Who may open the dashboard | `src/Semdis.Dashboard/SemdisDashboardOptions.cs` |

Cache metrics have no options: they are on when you call `AddMetrics()` and off when you do not. Only `semdis.cache.fallbacks` is always on. See [telemetry](../telemetry/README.md#turn-cache-metrics-on).

## SemdisCacheOptions

Config path: `Semdis:Defaults:<name>` (all caches) or `Semdis:Caches:{cacheName}:<name>` (one cache). In code: `ConfigureDefaults(o => ...)` or `AddCache("x", c => c.Configure(o => ...))`.

| Name | Type | Default | Meaning | Valid range |
|---|---|---|---|---|
| `SimilarityThreshold` | `float?` | none, **required** | Minimum cosine similarity the nearest entry must reach for a semantic hit. There is no default on purpose: the right value depends on your embedding model and your data. | greater than 0 and at most 1 |
| `ExactMatch` | `ExactMatchMode` | `Normalized` (`SemdisConstants.Defaults.ExactMatch`) | How the exact lookup compares question text. | `Normalized`, `NormalizedIgnoreCase`, `Ordinal` |
| `TimeToLive` | `TimeSpan?` | `null` (no expiry) | How long entries live. A single entry can override it. | positive, or `Timeout.InfiniteTimeSpan` |
| `ShareConcurrentMisses` | `bool` | `false` | Concurrent `GetOrCreateAsync` calls that miss with the same question in the same scope share one embedding and one factory call. Read once, when the cache is created. See [sharing concurrent misses](../hosting-and-di/README.md#sharing-concurrent-misses). | |
| `ThrowOnCacheFailure` | `bool` | `false` | `GetOrCreateAsync` throws when the store or the embedder fails, instead of calling the factory without the cache. Read once, when the cache is created. See [when the cache fails](../hosting-and-di/README.md#when-the-cache-fails). | |
| `OnCacheFailure` | `Action<string, Exception>?` | `null` | Called with the cache name and the exception when `GetOrCreateAsync` goes on without the cache. In code only. It runs inside the request, so it must return quickly; what it throws is ignored. Read once, when the cache is created. | |
| `Limits` | `SemdisLimitsOptions` | all unlimited | See next table. | |
| `Embedding` | `SemdisEmbeddingOptions` | all from the generator | See the table after next. | |

The three `ExactMatch` values (`src/Semdis.Abstractions/Matching/ExactMatchMode.cs`):

- `Normalized`: apply Unicode NFC and compare ordinally. Text on one line is trimmed and its runs of white space become one space. Text on several lines keeps its line breaks and indentation ([details](../cache-engine/README.md#normalization-and-exact-keys)). Case still matters.
- `NormalizedIgnoreCase`: the same normalization, compared ignoring letter case.
- `Ordinal`: compare the text exactly as given.

Why `SimilarityThreshold` has no default: a threshold that is good for one embedding model can return wrong answers on another. Making you choose it removes a quiet way to get wrong cache hits. The range check is `[Range(SemdisConstants.Limits.MinSimilarityThreshold, SemdisConstants.Limits.MaxSimilarityThresholdRange)]`, that is 0.0000001 to 1.0.

### SemdisLimitsOptions (`Limits`)

| Name | Type | Default | Meaning | Valid range |
|---|---|---|---|---|
| `MaxEntries` | `int?` | `null` (unlimited) | Most entries across all scopes of the cache. | greater than 0 when set |
| `MaxBytes` | `long?` | `null` (unlimited) | Most estimated bytes across all scopes. | greater than 0 when set |
| `MaxEntryBytes` | `long?` | `null` | Largest single entry; bigger entries are rejected. It works with every store. The in-memory store compares its memory estimate; for a store without limits of its own it is the bytes of the question, answer, tags and sources in UTF-8 plus 4 for each vector component. If null, the in-memory limit is `MaxBytes` when that is set. | greater than 0 when set, and not above `MaxBytes` |
| `MaxTenantShare` | `double?` | `null` (off) | The largest share of `MaxEntries` and of `MaxBytes`, whichever are set, that one tenant may hold over all its scopes. A tenant over it evicts its own entries. An entry larger than its share of `MaxBytes` is rejected. In-memory store only. | greater than 0 and at most 1; needs `MaxEntries` or `MaxBytes`, and must come to at least one entry |

`MaxTenantShare` keeps one busy tenant from evicting everyone else. **It is a cap, not a reservation:** with 0.25, five busy tenants can still fill the cache, and then entries of every tenant can be evicted. See [the share of a tenant](../cache-engine/README.md#the-share-of-a-tenant).

### SemdisSourceOptions (`Sources`)

What the cache saves of the documents an answer came from (`CachedResponse.Sources`), and how much. By default it saves nothing. The reasons are in [ADR 0025](../../decisions/0025-saving-sources-is-set-per-cache-and-guarded-in-one-place.md).

| Name | Type | Default | Meaning | Valid range |
|---|---|---|---|---|
| `Save` | `SemdisSourceContent` | `None` | What is saved of each source; see the next table. | a defined value; the store must report `StoreCapabilities.Sources` |
| `MetadataFields` | `ISet<string>` | empty | The metadata fields that are saved. Every other field is dropped; a named field is saved with everything nested in it. The names of all layers are added together; call `Clear` in code to start again. | empty when `Save` is `Ids` |
| `MaxSources` | `int` | 20 | Most sources of one answer. | 1 to 64 |
| `MaxPassageChars` | `int` | 2000 | Longest passage. | greater than 0 |
| `MaxTotalBytes` | `int` | 65536 | Most bytes the sources of one answer take together, as they are stored. | greater than 0 |
| `AllowRemovalBySource` | `bool` | `true` | Adds a tag for each document to the entry, so `RemoveBySourceAsync` can find it. Turn it off if you never remove by document. Entries written while it is off are not found later. | needs a store with tags |

| `Save` | What is saved |
|---|---|
| `None` | Nothing |
| `Ids` | `Id`, `Version` |
| `References` | Also `Uri`, `Title`, `Citations` and the named metadata fields |
| `Passages` | Also `Passage` |

```json
"Semdis": {
  "Caches": {
    "support": {
      "SimilarityThreshold": 0.9,
      "Sources": { "Save": "References", "MetadataFields": [ "page", "department" ], "MaxSources": 10 }
    }
  }
}
```

```csharp
ISemdisScopedCache cache = provider.GetCache("support").ForScope(scope);
await cache.SetAsync(question, new CachedResponse(answer, [new CachedSource("kb/returns.md") { Title = "Returns", Version = "7" }]));

CacheLookupResult hit = await cache.GetAsync(question);   // hit.Entry.Response.Sources
await cache.RemoveBySourceAsync("kb/returns.md");         // the document changed: every answer of this scope that used it goes
```

- **An answer that breaks a limit is not cached**, and nothing is cut short. `SetAsync` returns `null`, `GetOrCreateAsync` still returns the answer, and the write is counted as `rejected_too_large`, with the reason when a limit of `Sources` refused.
- **Only a list of documents** can be cached too: `new CachedResponse(sources)`, with `HasAnswer` `false`. Use a cache of its own for it, because one question has one entry.
- **Your own rule** decides last: `c.UseSourcePolicy(_ => new TrustedSourcesOnly())`, an `ISourcePolicy`. It must be fast and do no I/O. If it throws, the answer is not cached.
- A stricter `Save` also holds for entries written before it. A looser one does not bring back what was not saved. The limits and the policy apply to writes only.
- **Upgrade every instance first, then set `Save`.** An earlier version that shares the database cannot read an entry with more than 16 tags, and takes a list without an answer for an empty answer.
- **In chat**, citations of the model are saved too, and `UseSourceProvider` adds your own documents: see [the guide](../../guides/source-caching.md). After a change to `None`, chat answers that were saved with sources are not served any more.
- The limits stop floods, not a small wrong passage. See [what protects you](../../guides/privacy-and-isolation.md#sources-of-answers).

### SemdisEmbeddingOptions (`Embedding`)

These describe the embedding model. They are optional when your generator reports its own metadata. If you set them and they disagree with the metadata, startup fails.

| Name | Type | Default | Meaning | Valid range |
|---|---|---|---|---|
| `ModelId` | `string?` | `null`: taken from the generator's metadata | Model name. It becomes part of every scope, so changing it starts an empty partition. | not blank after resolution; must equal the generator's model id when both are known (ordinal compare) |
| `Dimensions` | `int?` | `null`: taken from the generator's metadata | Vector length. Also part of every scope. | greater than 0 after resolution; must equal the metadata value when both are known |
| `GeneratorKey` | `string?` | `null` | Key of the `IEmbeddingGenerator<string, Embedding<float>>` in DI (looked up as a keyed service). Config can only supply a string. | a registered key |

### SemdisSweeperOptions

One set for every cache of the container. Set it with `AddSweeper(o => ...)`, or bind a section yourself with `services.Configure<SemdisSweeperOptions>(section)`: the `Semdis` section is not read for it. It is read when a cache is created, so a later change has no effect.

| Name | Type | Default | Meaning | Valid range |
|---|---|---|---|---|
| `Interval` | `TimeSpan` | 5 minutes | Time between two sweeps of a cache. The first sweep runs one interval after the cache is created. | 1 second to 49 days |
| `OnError` | `Action<string, Exception>?` | `null` | Called with the cache name and the exception when a sweep fails, for example to log it. Code only. It may run for several caches at once, and what it throws is ignored. | |

### SemdisCircuitBreakerOptions

One set for every cache of the container. Set it with `AddCircuitBreaker(o => ...)`, or bind a section yourself with `services.Configure<SemdisCircuitBreakerOptions>(section)`: the `Semdis` section is not read for it. It is read when a cache is created, so a later change has no effect. See [circuit breakers](../hosting-and-di/README.md#circuit-breakers).

| Name | Type | Default | Meaning | Valid range |
|---|---|---|---|---|
| `FailureThreshold` | `int` | 5 | Failures in a row after which the store or embedder is no longer called. A cancelled call counts only if it was too slow. | 1 or more |
| `BreakDuration` | `TimeSpan` | 30 seconds | How long it is then left alone before one call tries it again. | 1 second to 1 day |
| `MinCancelledCallDuration` | `TimeSpan` | 1 second | How long a call must have run for its cancellation to count as a failure. Set it to your own timeout if that is shorter. Zero counts every cancelled call. The deadlines of the chat middleware always count. | 0 to 1 day |

### Fixed values in SemdisConstants

These are not options, but they shape behavior (`src/Semdis/Constants/SemdisConstants.cs`):

| Constant | Value | Meaning |
|---|---|---|
| `Defaults.CacheName` | `"default"` | The cache that unkeyed `ISemdisCache` resolution falls back to. |
| `Defaults.UnnamedCacheDisplayName` | `"(default)"` | Name shown in validation messages when no name is given. |
| `Limits.MaxMemoizedHandles` | 1024 | How many scoped-cache handles one cache remembers. Past this a new handle is made per call. |
| `Configuration.DefaultsSection` / `CachesSection` / `ComponentsSection` | `"Defaults"` / `"Caches"` / `"Components"` | Section names under the Semdis section. |

## InMemoryStoreOptions

Set by `CacheComposer` from the cache options. Setters are `init`-only and **throw `ArgumentOutOfRangeException` immediately** on a bad value. The relations between the limits (`MaxEntryBytes` and `MaxBytes`, `MaxTenantShare` and the two totals) are checked when the `InMemoryStore` is constructed (`ArgumentException`).

| Name | Type | Default | Meaning | Valid range |
|---|---|---|---|---|
| `SimilarityThreshold` | `float` (`required`) | none | Minimum cosine similarity for a semantic hit. The comparison is inclusive. Scores within `1e-5` of 1 count as exactly 1 to absorb rounding (`InMemoryConstants.Scoring.NearIdenticalTolerance`). | finite, greater than 0, at most 1 |
| `ExactMatch` | `ExactMatchMode` | `Normalized` (`InMemoryConstants.Defaults.ExactMatch`) | Exact-lookup comparison. | a defined enum value |
| `TimeToLive` | `TimeSpan?` | `null` (never expires) | Default entry lifetime unless an entry sets its own. | positive, or infinite |
| `MaxEntries` | `int?` | `null` | Entry cap across all scopes. | greater than 0 |
| `MaxBytes` | `long?` | `null` | Estimated-byte cap across all scopes. | greater than 0 |
| `MaxEntryBytes` | `long?` | `null` | Per-entry cap; falls back to `MaxBytes` if that is set. | greater than 0; not above `MaxBytes` (checked by the store constructor) |
| `MaxTenantShare` | `double?` | `null` | Largest share of `MaxEntries` and `MaxBytes` for the entries of one tenant. | greater than 0, at most 1; the store constructor checks that a limit is set and that the share is at least one entry |
| `TimeProvider` | `TimeProvider` | `TimeProvider.System` | Clock used for expiry. Replace it in tests. | not null |

The engine has more internal tuning numbers (buffer sizes, size-estimator constants, slack values). They are engine bookkeeping, are not options, and live in `src/Semdis.InMemory/Constants/InMemoryConstants.cs`. This page does not document them one by one.

## TwoStepIndexOptions

A faster semantic lookup for the in-memory store, with the same answers and scores, for about a quarter more vector memory. It is off until you call `UseTwoStepIndex()` on the cache. How it works: [the two-step index](../../extending/indexes-and-algorithms.md#the-two-step-index).

```csharp
services.AddSemdis(builder.Configuration.GetSection("Semdis"))
    .AddCache("faq", c => c.UseTwoStepIndex());                                // defaults, or configuration
    // .AddCache("faq", c => c.UseTwoStepIndex(o => o.MinEntries = 1024));     // in code
```

Settings bind from `Semdis:Caches:{name}:Components:TwoStepIndex`. There is no `Defaults` layer for them. They are read once, when the cache is built.

| Name | Type | Default | Meaning | Valid range |
|---|---|---|---|---|
| `Enabled` | `bool` | `true` | `false` returns to the flat scan and keeps no compressed copies. The answers do not change. | |
| `MinEntries` | `int` | 256 | Entries in a scope at which compressed copies start. They are dropped again below half of it. | at least 128 |
| `SliceDimensions` | `int?` | `null` (about a third) | Leading dimensions the first step compares. A larger slice can help a model whose scores sit close to the threshold, and costs a little when they do not. Measure before you change it. Ignored for a scope whose vectors are not longer. | a positive multiple of 64 |

**Switch it off on one server** without a code change, for example with an environment variable:

```sh
Semdis__Caches__faq__Components__TwoStepIndex__Enabled=false
```

> **Careful:** code runs after configuration. Leave `Enabled` out of the code, or configuration can no longer switch the index off.

`MaxBytes` and `MaxEntryBytes` include the compressed copies: 413 bytes per entry at 384 dimensions, 1,565 at 1,536. **Every entry is charged from the first one**, also in scopes that never reach `MinEntries` and so have no copies, because an entry's size is fixed when it is stored. Two things follow:

- With the same `MaxBytes`, a full cache holds fewer entries than before.
- `MaxEntryBytes` can reject an entry that it accepted before. If you set it tightly, raise it by the amount above.

These amounts are for the default slice. With your own `SliceDimensions` they can differ by a few bytes; `TwoStepVectorIndexFactory.EstimateBytesPerVector(dimensions)` returns the exact one.

So "the same answers" means for the same stored entries: when a limit is reached, the two indexes can hold different ones.

**Not counted:** copies are kept in blocks of up to 64 vectors, and the empty end of the last block is not part of any entry. That is less than 26 KB at 384 dimensions and 100 KB at 1,536 for each scope that has copies: every scope that reached `MinEntries` and has not shrunk below half of it since. With 1,000 such scopes, allow up to 26 or 100 MB on top of `MaxBytes`.

Vectors under 192 or over about 25,000 dimensions, and processors without the needed instructions (`TwoStepVectorIndexFactory.IsHardwareSupported` is `false`) always use the flat scan. Only the in-memory store has this index: with another store, startup fails, as for every in-memory component.

## HnswIndexOptions

An approximate index for in-memory scopes with very many entries. A lookup hardly gets slower as the scope grows, but it can miss a match, and writes are slower. It is off until you call `UseHnswIndex()` on the cache. Read [which index to choose](../../extending/indexes-and-algorithms.md#which-index-to-choose) first: up to about 100,000 entries in a scope the two-step index is usually the better one.

```csharp
services.AddSemdis(builder.Configuration.GetSection("Semdis"))
    .AddCache("faq", c => c.UseHnswIndex());                                   // defaults, or configuration
    // .AddCache("faq", c => c.UseHnswIndex(o => o.SearchCandidates = 128));   // in code
```

Settings bind from `Semdis:Caches:{name}:Components:HnswIndex`. There is no `Defaults` layer for them. They are read once, when the cache is built.

| Name | Type | Default | Meaning | Valid range |
|---|---|---|---|---|
| `Enabled` | `bool` | `true` | `false` returns to the flat scan, which is exact. Leave it out of the code, or configuration can no longer switch the index off. | |
| `MinEntries` | `int` | 10,000 | Entries in a scope at which its graph starts. Smaller scopes are scanned and stay exact. The graph is dropped again below half of it. | at least 128 |
| `MaxLinks` | `int` | 16 | Links a new entry gets on each level. An entry can hold twice as many on the lowest level. More links miss fewer matches, and cost memory and slower writes. | 8 to 32 |
| `BuildCandidates` | `int` | 100 | Near entries a write collects before it chooses the links. More gives a better graph and slower writes. | `MaxLinks` to 1,000 |
| `SearchCandidates` | `int` | 64 | Live entries a lookup collects before it returns the best. More misses fewer matches and makes lookups slower. Change this one first. | 1 to 1,000 |

`MaxBytes` and `MaxEntryBytes` include the graph: 212 bytes per entry with the default `MaxLinks`, whatever the dimensions. As with the two-step index, **every entry is charged from the first one**, also in scopes that never reach `MinEntries`. `HnswVectorIndexFactory.EstimateBytesPerVector(dimensions)` returns the amount for your settings.

Only the in-memory store has this index: with another store, startup fails, as for every in-memory component. The PostgreSQL store has its own option, [`UseHnswIndex`](../../extending/storage-providers.md#exact-search-and-the-optional-hnsw-index).

## SemdisChatOptions

Config path: `Semdis:Defaults:Chat:<name>` (all caches) then `Semdis:Caches:{cacheName}:Chat:<name>` (one cache), then code from `AddSemdisChat(..., configure)`. The chat options are **reloadable** at run time: change the configuration and the next request sees the new value (`Mode` is explicitly documented this way).

| Name | Type | Default | Meaning | Valid range |
|---|---|---|---|---|
| `Mode` | `SemdisChatMode` | `Observe` | `Bypass`: pure pass-through, no cache work. `Observe`: measure only; the provider is always called once and a cached answer is never returned. `Serve`: opt in; a verified hit is returned and the provider is not called, everything else calls the provider once (see [Serve mode](../chat-middleware/README.md#serve-mode)). | `Bypass`, `Observe`, `Serve` |
| `ConcurrentProbe` | `bool` | `true` | Run the cache probe at the same time as the provider call (adds about zero latency) instead of before it. | |
| `ObserveStreaming` | `bool` | `true` | Observe streaming calls (pass through, then admit on clean completion); in Serve mode it also governs serving: a hit is replayed as a stream. When false, streaming calls bypass in every mode. The name is kept so existing configuration keeps working. | |
| `ReplayChunkChars` | `int` | `32` | In Serve mode, how many characters each update carries when a cached answer is replayed as a stream. An answer with citations is always one update. | 1 to 4096 |
| `ServeSimilarityThreshold` | `float?` | none | In Serve mode, the lowest similarity at which a semantic hit is served. Below it the provider is called once and the outcome is `HitRejected` (`below_serve_threshold`). Exact hits are not affected. Live reloadable. When the middleware can read the cache's own similarity threshold, a lower value is refused; otherwise a lower value has no effect. | above 0, at most 1 |
| `MaxCandidates` | `int` | `1` | In Serve mode, how many semantic matches one request may try. With more than 1, the next closest cached question is tried when the one before it is refused. All verifier calls of a request share `Timeouts:Verifier`. Live reloadable. See [more than one match](../chat-middleware/README.md#more-than-one-match). | 1 to 8 |
| `NearMissFloor` | `float?` | none | How close a cached question must be for a miss to report it, in Observe and Serve mode. It is only reported (`NearMissSimilarity`), never served. Live reloadable. When the middleware can read the cache's own similarity threshold, a value at or above it is refused. See [near misses](../chat-middleware/README.md#near-misses). | above 0, below the cache's threshold |
| `MaxServedAge` | `TimeSpan?` | none | In Serve mode, the oldest answer that is served, counted from when it was stored. For an older hit, exact or semantic, the provider is called once, its answer is stored, and the outcome is `HitRejected` (`too_old`, or `age_unknown` when the store does not say). Live reloadable. See [the age of a served answer](../chat-middleware/README.md#the-age-of-a-served-answer). | greater than 0 |
| `MaxTemperature` | `float` | `0.2` | Highest request temperature that is still eligible. | 0 to 2 |
| `UnsetTemperature` | `UnsetTemperaturePolicy` | `Bypass` | What to do with requests that set no temperature. `Allow` treats them as eligible (the fingerprint still separates "unset" from explicit values). | `Bypass`, `Allow` |
| `MaxQuestionChars` | `int` | `4096` | Longest eligible question, in characters. | greater than 0 |
| `MaxSemanticQuestionChars` | `int` | `512` | Longest question matched by meaning, in characters. A longer one hits only on an exact match ([why](../chat-middleware/README.md)). With a [question selector](../chat-middleware/README.md#context-in-the-user-message-select-the-question), both limits are about the selected part. | greater than 0 |
| `MaxAdmitChars` | `int` | `16384` | Longest response that may be admitted. | greater than 0 |
| `MaxStreamBufferChars` | `int` | `16384` | Stream accumulation cap. Past it the stream still passes through but nothing is admitted. | greater than 0 |
| `RequireFinishReasonStop` | `bool` | `true` | Admit only responses that finished with `Stop`. | |
| `AllowUnknownProvider` | `bool` | `false` | Allow fingerprinting when provider and model identity are unknown. When false such requests bypass. | |
| `ProviderIdentityOverride` | `string?` | `null` | Replaces the provider name in the fingerprint. | |
| `FingerprintSalt` | `string?` | `null` | Application salt (for example a prompt template version) mixed into the fingerprint. | |
| `EntryTimeToLive` | `TimeSpan?` | `null` (use the cache default) | Lifetime of admitted entries. | positive, or infinite |
| `TrustedAdditionalProperties` | `ISet<string>` | empty | `AdditionalProperties` keys that are safe to ignore for isolation; their values are mixed into the fingerprint. | no blank keys |
| `CaptureText` | `bool` | `false` | May question text be captured into the outcome, an activity tag and a debug log. After a hit, the outcome also gets the matched cached question, and after a miss that of a near miss (`NearMissFloor`). | |
| `CaptureReviewSamples` | `bool` | `false` | In Observe mode, may the outcome of a semantic would-hit carry both questions and both answers, to be checked by hand. The cached ones can be the words of another user in the same scope. Independent of `CaptureText`. See [review samples](../chat-middleware/README.md#review-samples). | |
| `MaxCapturedChars` | `int` | `256` | Longest captured text: a question, or an answer in a review sample. | 1 to 4096 |
| `CaptureFailureDetail` | `bool` | `false` | Write the full exception of a cache, scope-resolver or observer failure to a debug log (event 2012). Exception text can hold question text, tenant ids or credentials, so turn it on only while diagnosing. Independent of `CaptureText`. | |
| `LogThrottle` | `TimeSpan` | 30 seconds | Minimum gap between repeated warning logs of the same kind. | not negative |
| `Timeouts` | `SemdisChatTimeouts` | see below | Stage deadlines. | |
| `Bypass` | `SemdisChatBypassToggles` | all `true` | Switches for the built-in bypass rules. | |

Privacy note: `CaptureText`, `CaptureReviewSamples` and `CaptureFailureDetail` are separate switches on purpose, and all default to off.

### Timeouts (`SemdisChatTimeouts`)

A stage that overruns is a **fallback, never an error for the caller**: the request goes to the provider as if there were no cache.

The three *store stages* (exact lookup, semantic lookup, admission) pass the store a cancellation token that is cancelled at the stage deadline. A store call that goes asynchronous, as a database call does, is raced against the deadline: when the deadline wins, the middleware stops waiting and cancels the token, even if the store ignores it. Some limits:

- **The exact stage covers two store calls.** It reads the scope version (`GetScopeVersionAsync`) and then looks up the question (`FindExactAsync`), both under `ExactLookup`. With a database store that is two round trips, so the 25 ms default usually needs raising.
- **A store that blocks its thread is not stopped per stage.** A call that completes synchronously, like the in-memory store's, cannot be cut short. It is bounded only by the probe-level wait (`TotalPreProviderBudget` or `MaxPostProviderWait`). A lookup that completes after its deadline is logged (event 2008), counted as a timeout and its result is discarded.
- **Admission runs off the caller's thread,** so even a blocking write never holds the response past `Admission`. The write's token is its own, not linked to the caller's, and is cancelled at the deadline or when the caller cancels.
- **A cache with no engine** (the degraded path) runs its lookup as one stage under the sum of `ExactLookup`, `Embedding` and `SemanticLookup`, raced the same way.

Config path: `Chat:Timeouts:<name>`. Values are `TimeSpan` strings such as `00:00:00.050`.

| Name | Default | Meaning | Kind |
|---|---|---|---|
| `ScopeResolution` | 50 ms | Resolving the tenant scope. | |
| `ExactLookup` | 25 ms | Scope version read, then exact lookup. | store stage |
| `Embedding` | 300 ms | Embedding the question. Observe mode with `ConcurrentProbe` on uses `ObserveEmbedding` instead, if that is longer. | |
| `ObserveEmbedding` | 5 s | Embedding the question in Observe mode while `ConcurrentProbe` is on: the provider is running then, so nobody waits. After the provider has answered, `MaxPostProviderWait` ends it. A value of `Embedding` or lower turns it off. Not used by a cache with no engine. | |
| `SemanticLookup` | 50 ms | Semantic lookup. | store stage |
| `Admission` | 100 ms | Storing a response. | store stage |
| `MaxPostProviderWait` | 100 ms | How long to wait for a concurrent probe after the provider returned. Used only when `ConcurrentProbe` is on. | |
| `TotalPreProviderBudget` | 400 ms | Total time a sequential probe may take before the provider call. Used when `ConcurrentProbe` is off, and always in Serve mode, where it also covers the verifier. | |
| `Verifier` | 100 ms | Deadline of the hit verifier in Serve mode. It runs inside `TotalPreProviderBudget`, so it gets the smaller of this value and the time left in the budget. All matches that a request checks (`MaxCandidates`) share it. | |

Valid range: every timeout must be greater than zero and at most 30 seconds (`ChatConstants.Limits.MaxTimeout`). In addition, `ScopeResolution`, `ExactLookup`, `Embedding` and `SemanticLookup` must each fit inside `TotalPreProviderBudget`. Validation messages state the enclosing budget. `ObserveEmbedding` and `Verifier` are only checked against the 30 second cap. For `Verifier` a small budget is still valid, and at run time the verifier is given no more than what is left of it.

### Bypass toggles (`SemdisChatBypassToggles`)

Config path: `Chat:Bypass:<name>`. `true` means the rule is **active** (the request bypasses the cache when it matches). All default to `true`. Turning one off is allowed but is logged as a warning, because it can make a response unsafe to share.

| Name | When active, a request bypasses if... |
|---|---|
| `Tools` | it has tools or a tool mode |
| `NonTextContent` | it has non-text content |
| `ConversationId` | it has a conversation id |
| `MultiTurn` | it has multi-turn history |
| `Temperature` | its temperature is above `MaxTemperature` |
| `RawRepresentation` | it uses a raw representation factory |
| `UnknownAdditionalProperties` | it has additional properties that are not trusted |
| `BackgroundResponses` | it uses background responses or continuation tokens |

Serve mode is configured with `Mode = Serve` (live reloadable), `ServeSimilarityThreshold`, `MaxCandidates`, `MaxServedAge`, `Timeouts:Verifier` and `ReplayChunkChars`. The hit verifier itself is code, not configuration: register it with `UseHitVerifier` on the chat builder or as an `IChatHitVerifier` service. See the [chat middleware](../chat-middleware/README.md#serve-mode) page before you turn it on.

Semdis has one verifier of its own, for [numbers and negation](../chat-middleware/README.md#numbers-and-negation). It is off until you register it.

## SemdisDashboardOptions

Set in code only: `AddSemdisDashboard(o => ...)`. The dashboard does not read the `Semdis` configuration section, so a settings file cannot open it by accident. Both options are read once, at startup.

| Option | Type | Default | What it does |
|---|---|---|---|
| `AllowOutsideDevelopment` | `bool` | `false` | Maps the dashboard in every environment, not only Development. |
| `AllowRemoteRequests` | `bool` | `false` | Answers other machines and other host names, not only requests from this machine for a local name. |

> **Warning:** with either one on, add `RequireAuthorization()` to `MapSemdisDashboard()`. Behind a reverse proxy on the same machine every visitor looks local. See [who may see it](../dashboard/README.md#who-may-see-it).

The address is not an option. It is the argument of `MapSemdisDashboard`, by default `/semdis`.

## A full appsettings.json

Pass `builder.Configuration.GetSection("Semdis")` to `AddSemdis` (and to `AddSemdisChat`). Declare each cache in code too, because config alone does not create a cache.

```json
{
  "Semdis": {
    "Defaults": {
      "ExactMatch": "Normalized",
      "TimeToLive": "06:00:00",
      "Limits": {
        "MaxEntries": 10000,
        "MaxBytes": 104857600,
        "MaxEntryBytes": 1048576
      },
      "Chat": {
        "Mode": "Observe",
        "MaxTemperature": 0.2
      }
    },
    "Caches": {
      "faq": {
        "SimilarityThreshold": 0.9,
        "ExactMatch": "NormalizedIgnoreCase",
        "TimeToLive": "1.00:00:00",
        "Limits": { "MaxEntries": 500 },
        "Embedding": {
          "ModelId": "text-embedding-3-small",
          "Dimensions": 1536,
          "GeneratorKey": "openai-embeddings"
        },
        "Components": {
          "TwoStepIndex": { "Enabled": true, "MinEntries": 256 }
        },
        "Chat": {
          "Mode": "Serve",
          "ReplayChunkChars": 32,
          "ServeSimilarityThreshold": 0.95,
          "MaxServedAge": "06:00:00",
          "FingerprintSalt": "faq-prompt-v3",
          "Timeouts": {
            "Embedding": "00:00:00.500",
            "TotalPreProviderBudget": "00:00:00.800",
            "Verifier": "00:00:00.150"
          },
          "Bypass": { "MultiTurn": true }
        }
      },
      "docs": {
        "SimilarityThreshold": 0.8
      }
    }
  }
}
```

Notes:

- `SimilarityThreshold` must be set for every cache, here or in `Defaults`.
- `TimeToLive` uses the .NET `TimeSpan` text format: `d.hh:mm:ss`.
- `ExactMatch` accepts `Normalized`, `NormalizedIgnoreCase` or `Ordinal`.
- `Components:TwoStepIndex` has an effect only when the code calls `UseTwoStepIndex()`, and `Components:HnswIndex` only with `UseHnswIndex()`.
- The `Embedding` values are optional when the generator reports its metadata; they must not conflict with it.
- The matching code registers a keyed generator under `"openai-embeddings"`:

```csharp
services.AddKeyedSingleton<IEmbeddingGenerator<string, Embedding<float>>>("openai-embeddings", generator);
services.AddSemdis(builder.Configuration.GetSection("Semdis"))
    .AddCache("faq", c => c.UseTwoStepIndex())
    .AddCache("docs");
```

## The same settings in code

```csharp
services.AddSemdis()
    .ConfigureDefaults(o =>
    {
        o.TimeToLive = TimeSpan.FromHours(6);
        o.Limits.MaxEntries = 10_000;
    })
    .AddCache("faq", c => c.Configure(o =>
    {
        o.SimilarityThreshold = 0.9f;
        o.ExactMatch = ExactMatchMode.NormalizedIgnoreCase;
        o.Embedding.GeneratorKey = "openai-embeddings";
    }));

services.AddSemdisChat("faq", configure: b =>
{
    b.Configure(o =>
    {
        o.Mode = SemdisChatMode.Observe;
        o.Timeouts.ObserveEmbedding = TimeSpan.FromSeconds(10);
    });
    b.UseSingleTenantScope("public", "kb-1");   // a scope resolver is required
});
```

A scope resolver is required: `UseSemdis("faq")` throws `InvalidOperationException` if none is configured, because tenant isolation is never guessed. `UseSingleTenantScope(authorizationScope, knowledgeRevision, tenantId)` is the shortest option. See [chat-middleware](../chat-middleware/README.md).

`Limits` and `Embedding` are get-only properties already holding an instance, so you set their members (`o.Limits.MaxEntries = ...`) and never assign the property itself. `AddSemdisChat` is in `src/Semdis.Extensions.AI/SemdisChatServiceCollectionExtensions.cs`; add the middleware with `UseSemdis("faq")` (see [chat-middleware](../chat-middleware/README.md)).

When the same value is set in several places, the later layer wins: config `Defaults`, then config `Caches:{name}`, then `ConfigureDefaults`, then the cache's `Configure`. For chat: config `Defaults:Chat`, then config `Caches:{name}:Chat`, then code.

## Validation at a glance

| Where | What fails | How it shows up |
|---|---|---|
| `SemdisCacheOptions` DataAnnotations | `SimilarityThreshold` outside 0 to 1 | `OptionsValidationException` at startup (or first resolve without a host) |
| `SemdisCacheOptionsValidator` | missing threshold, undefined `ExactMatch`, bad TTL, non-positive limits, `MaxEntryBytes` above `MaxBytes`, a `MaxTenantShare` that cannot work, a bad `Sources` setting | all failures listed together, each naming the cache |
| `SemdisChatOptionsValidator` (`src/Semdis.Extensions.AI/Options/`) | undefined `Mode`, `MaxTemperature` outside 0 to 2, non-positive char limits, `MaxCapturedChars` outside 1 to 4096, `ReplayChunkChars` outside 1 to 4096, `MaxCandidates` outside 1 to 8, `ServeSimilarityThreshold` outside (0, 1] or below the cache's threshold (only when the middleware can read it), `NearMissFloor` outside (0, 1] or not below the cache's threshold (only when the middleware can read it), `MaxServedAge` of zero or less, negative `LogThrottle`, bad TTL, bad timeouts, blank trusted keys, or a configuration binding error | all failures listed together |
| `SemdisSweeperOptions` DataAnnotations | `Interval` outside 1 second to 49 days | `OptionsValidationException` at startup (or first resolve without a host) |
| `SemdisCircuitBreakerOptions` DataAnnotations | `FailureThreshold` below 1, `BreakDuration` outside 1 second to 1 day, or `MinCancelledCallDuration` outside 0 to 1 day | `OptionsValidationException` at startup (or first resolve without a host) |
| `InMemoryStoreOptions` setters and `InMemoryStore` constructor | a bad value, `MaxEntryBytes` above `MaxBytes`, or a `MaxTenantShare` that cannot work | `ArgumentOutOfRangeException` / `ArgumentException` at construction |
| `HnswIndexOptions` | A value outside the valid range | As for `TwoStepIndexOptions`; `ArgumentException` from the `HnswVectorIndexFactory` constructor |
| `TwoStepIndexOptions` | `MinEntries` below 128, `SliceDimensions` not a positive multiple of 64 | `OptionsValidationException` when the cache is first composed (at startup with a host); `ValidationException` from `SemdisCache.Create`; `ArgumentException` from the `TwoStepVectorIndexFactory` constructor |
| Embedder resolution | blank model id, missing dimensions, config versus metadata conflict | `InvalidOperationException` when the cache is first composed |

A configuration value that cannot be converted (for example `"MaxTemperature": "hot"`) does not throw inside the options monitor. The chat configurer records the binding error and the validator reports it, so a live reload with a typo keeps the last good options instead of crashing a running service.

## Where constants live, and why

![Four option classes each read defaults from a constants file in the Constants folder of their own package](../../assets/images/components/config-where-constants-live.svg)

The rule (see [engineering](../../engineering/README.md)): **one `Constants/<Name>Constants.cs` file per package holds every constant and default.** No magic numbers or default values are scattered through the classes.

| Package | File | Holds |
|---|---|---|
| `Semdis.Abstractions` | `src/Semdis.Abstractions/Constants/AbstractionsConstants.cs` | limits on tags, the scope fingerprint domain and prefix, buffer growth numbers, fixed messages, the experimental diagnostic id |
| `Semdis.InMemory` | `src/Semdis.InMemory/Constants/InMemoryConstants.cs` | store defaults, buffer and size-estimator numbers, scoring tolerance, validation messages |
| `Semdis` | `src/Semdis/Constants/SemdisConstants.cs` | limits, defaults, configuration section names, fixed messages, cache metric names and buckets |
| `Semdis.Extensions.AI` | `src/Semdis.Extensions.AI/Constants/ChatConstants.cs` | option defaults, timeouts, limits, bypass and admission codes, telemetry names, log templates |
| `Semdis.Dashboard` | `src/Semdis.Dashboard/Constants/DashboardConstants.cs` | series limits, routes, response headers, feed property names, log ids and templates |

Why this way:

- **One place to look.** To learn a default, or change it, open one file. This page lists defaults by reading those files.
- **Options classes stay short.** They point at a constant instead of carrying a literal, so the default is documented once.
- **Packages stay decoupled.** `Semdis` cannot see `Semdis.InMemory`'s internals, so `SemdisConstants.Defaults.ExactMatch` duplicates the engine default on purpose and says so in its comment. If you change one, change both.
- **The classes are `internal`.** They are implementation detail, not public API, so users cannot depend on them. The values that users depend on are the option defaults, and those are documented here.

When you add an option, add its default to the package's constants file first, reference it from the option class, then add a row to the tables above.

## Related

- [Components index](../README.md)
- [Hosting and DI](../hosting-and-di/README.md): how layers combine, startup checks
- [Cache engine](../cache-engine/README.md): what the store options do at run time
- [Chat middleware](../chat-middleware/README.md): what the chat options control
- [Telemetry](../telemetry/README.md): the telemetry names live in `SemdisConstants` and `ChatConstants`
- [Dashboard](../dashboard/README.md): what the dashboard options protect
- [Engineering rules](../../engineering/README.md): the constants rule and the other repo rules
