# Changelog

All notable changes to this project are written here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow [Semantic Versioning](https://semver.org/) (see [STABILITY.md](STABILITY.md) for what that means before 1.0).

## [Unreleased]

Fixes for defects found by trying Semdis the way a new user would, and for two ways Serve mode could return a wrong answer. Some changes can affect an upgrade: exact matching of text on several lines, a stricter store conformance kit, the lifetime of a hit verifier, a new member of `ISemdisChatBuilder`, a chat fingerprinter of your own (it must now write `ChatOptions.Reasoning`), and build failures with some service providers of your own (one that gives no keyed services, or one that wraps the root provider). Also new: `SemdisStoreBase`, and database stores for Azure Cosmos DB, DynamoDB, Qdrant, Redis, MongoDB and SQLite.

### Security

- Chat: a scoped or transient `IChatHitVerifier` behind a singleton client is taken from a new service scope for every check. Before, the first instance was kept, so a verifier that read the user when constructed checked every later request as the first user. A type passed to `UseHitVerifier<T>()` without being registered is also created for each check, with every client. Register a verifier that is slow to create or shares state between requests as a singleton, and then read the user inside the check.
- Chat: a registered `IChatHitVerifier` that resolves to `null` now rejects the hit, or fails the build when the client is not built from the root provider. Before, it meant that hits were not verified.

### Added

- Six database stores, each a package of its own: `Semdis.Storage.CosmosDb`, `Semdis.Storage.DynamoDb`, `Semdis.Storage.Qdrant`, `Semdis.Storage.Redis`, `Semdis.Storage.MongoDb` and `Semdis.Storage.Sqlite`. They keep tags, time to live and scope versions, search a scope exactly, and have no size limits. They are experimental (`SEMDIS001`) and tested against containers and emulators, not managed services or clusters. Read what each needs, costs and cannot do before you use it: [storage providers](docs/extending/storage-providers.md#the-stores-built-on-semdisstorebase).
- **Sources of answers.** `CachedResponse` can carry the documents an answer came from (`CachedSource`), or be only a list of them. Each cache sets what it saves (`Sources:Save`: nothing by default, ids, references or passages), which metadata fields, and limits on number, passage length and size. `UseSourcePolicy` adds your own rule, and `RemoveBySourceAsync` removes the answers that used a document. Every store keeps them. See [the settings](docs/components/configuration/README.md#semdissourceoptions-sources) and [ADR 0025](docs/decisions/0025-saving-sources-is-set-per-cache-and-guarded-in-one-place.md).
- **Citations in chat.** A cache that saves sources also caches chat answers with citations, normal and streamed, and a served answer has them again. `UseSourceProvider` on the chat builder adds the documents your application put into the prompt, and a hit verifier sees the sources of the cached answer (`ChatHitCandidate.Sources`). An answer with a citation that cannot be saved is not cached (`unsupported_citation`). See [the guide](docs/guides/source-caching.md) and [ADR 0026](docs/decisions/0026-a-chat-answer-is-cached-with-all-its-citations-or-not-at-all.md).
- **Erase a tenant.** `ISemdisCache.RemoveTenantAsync(tenantId)` removes every cached answer of a tenant, over all its scopes, also those of the chat middleware. An answer that `GetOrCreateAsync` is computing meanwhile is not stored; in Observe mode, the answer to a chat request that has only just begun still can be. Every store in this repository supports it. It covers one cache (in memory, in one process), and `0` can mean a wrong id. A store, decorator or cache of your own compiles as before and throws until it passes the call on (`ISemdisStore.RemoveTenantAsync`, `StoreCapabilities.TenantRemoval`). Metrics count it with the reason `tenant`. See [erase a tenant](docs/guides/privacy-and-isolation.md#erase-a-tenant) and [ADR 0032](docs/decisions/0032-erasing-a-tenant-refuses-first-and-deletes-after.md).
- **PostgreSQL: two new columns, `tenant` and `usage`.** The store adds them to a table made by an earlier version, in the background: no request waits for it, and until it is done the cache works without them. The role needs to own the table; otherwise, or with `CreateSchema = false`, run the statement in [removing a tenant](docs/extending/storage-providers.md#removing-a-tenant), and until then `RemoveTenantAsync` fails with it. **The first `RemoveTenantAsync` after the upgrade deletes the entries of every tenant that were stored before it**, because nobody can tell whose they are. **An instance of an earlier version can still store an answer of a removed tenant**: upgrade every instance first, and call it again when the last old one has stopped.
- `CachedResponse.Usage` (`TokenUsage`): the input and output tokens an answer cost. Set it with `WithUsage`, and a hit can say what it saves. Every store keeps it, and the chat middleware does not set it yet. In memory it adds 56 bytes to the size estimate of an entry that has it. `CacheEntry.CreatedAt` says when an entry was stored, with every store and also for entries stored before. See [what an answer cost, and when it was stored](docs/components/abstractions/README.md#what-an-answer-cost-and-when-it-was-stored).
- `Limits:MaxTenantShare` for the in-memory store: a tenant whose entries, over all its scopes, go over this share of `MaxEntries` or `MaxBytes` evicts its own entries, not those of others. Off by default. It is a cap, not a reservation. See [the share of a tenant](docs/components/cache-engine/README.md#the-share-of-a-tenant) and [ADR 0030](docs/decisions/0030-a-tenant-share-is-a-cap-not-a-reservation.md).
- `UseHnswIndex()`: an opt-in, approximate vector index for in-memory scopes with very many entries. A lookup can miss a stored match, but a returned score is always exact. Over 100,000 real questions on x64 servers, a lookup took about 0.3 ms, against 0.6 to 1.7 ms with `UseTwoStepIndex()`, and an insert about 0.5 ms. Removing many entries at once by tag takes seconds, and lookups run in between. Scopes under 10,000 entries are still scanned. Up to about 100,000 entries in a scope, `UseTwoStepIndex()` is usually the better choice. Settings (`Enabled`, `MinEntries`, `MaxLinks`, `BuildCandidates`, `SearchCandidates`) bind from `Semdis:Caches:{name}:Components:HnswIndex`. See [which index to choose](docs/extending/indexes-and-algorithms.md#which-index-to-choose).
- Chat: requests that set `ChatOptions.Reasoning` are cached. Effort and output are part of the fingerprint, so requests with different settings never share an answer. Before, they always bypassed as `unknown_options`. All other fingerprints stay the same. Many reasoning models refuse a temperature, and then you also need `UnsetTemperature = Allow`. A served answer has no reasoning text. If your own `IChatProviderAdapter` already vouched for `Reasoning`, those requests miss once. **If you replaced the fingerprinter with one of your own, it must now write `Reasoning`**, or requests that differ only in it share answers. See [fingerprinting](docs/components/chat-middleware/README.md#fingerprinting-chatctx-v2).
- `ThresholdCalibrator`: give it would-be hits that you checked by hand and the highest wrong rate you accept, and it returns the lowest threshold that is safe with 95% confidence. If it finds none, it says how many labels are needed at the least. With that many or more, it means that too many hits were wrong or that more labels are needed. It corrects for trying many thresholds, so it asks for more labels than a guess from the same sample. See [calibrate with your own traffic](docs/guides/choosing-a-threshold.md#calibrate-with-your-own-traffic) and [ADR 0033](docs/decisions/0033-the-calibrator-corrects-for-trying-many-thresholds.md).
- `samples/Semdis.Sample` also shows the chat middleware in Serve mode: it asks a made-up model a question twice, in other words, and the second answer comes from the cache. It needs no API key.
- `ICachedSourceMapper<T>` turns your own type into a source, and `QdrantSourceMapper` in `Semdis.Storage.Qdrant` does it for Qdrant points.
- `SemdisStoreBase` (experimental): a template for a database store, with `StoreRecord`, `StoreScopeState` and `StoreWriteOutcome`. A provider implements six members; the base does validation, expiry, scoring, invalidation and late-write rejection. See [write a provider](docs/extending/storage-providers.md#write-a-provider-on-semdisstorebase) and [ADR 0021](docs/decisions/0021-store-base-and-scope-ledger.md).
- `Semdis.Testing`: `SharesDataBetweenStores` and `OpenSameCache`, for a store whose instances share data.
- `ChatCacheOutcome.MatchedEntry` and `StoredEntry`: handles (`IChatEntryHandle`) that remove one cached chat answer without showing its scope. A handle works only in the process that created it. See [removing a cached answer](docs/components/chat-middleware/README.md#removing-a-cached-answer).
- `ChatCacheOutcome.MatchedQuestion`: with `CaptureText` on, the cached question a hit matched, cut to `MaxCapturedChars`, so you can review matches in Observe mode. It comes from an earlier request in the same scope, so it may be another user's text. It is never added to metrics, traces or logs.
- `UseQuestionSelector` on the chat builder: marks the question inside a user message that also holds other text, such as retrieved context. Only the question is matched, and the text around it separates entries. Without it, shared context makes different questions look alike. A message in which it finds no question bypasses. See [select the question](docs/components/chat-middleware/README.md#context-in-the-user-message-select-the-question).
- `AddSweeper()` on the `AddSemdis` builder: removes the expired entries of every cache, on any store, on a timer (every 5 minutes unless you set `Interval`). Off by default. A cache whose sweep fails is reported to `OnError` and tried again, and does not affect the others. Disposing the container, as a host does on shutdown, stops it. See [removing expired entries on a timer](docs/components/hosting-and-di/README.md#removing-expired-entries-on-a-timer).
- `AddCircuitBreaker()` on the `AddSemdis` builder: after 5 failures in a row, the store or embedder of a cache is not called for 30 seconds, then tried again with one call. A timeout counts as a failure, and a caller that gives up early does not (`MinCancelledCallDuration`, 1 second by default). In that time a call fails at once with `CircuitOpenException`, so an outage no longer costs every chat request a timeout, and the chat middleware calls the model as for any other cache failure. Removals always reach the store. Off by default. See [circuit breakers](docs/components/hosting-and-di/README.md#circuit-breakers).
- `SemdisCacheOptions.ShareConcurrentMisses`: concurrent `GetOrCreateAsync` calls that miss with the same question in the same scope share one embedding and one factory call. A caller that cancels leaves alone; the shared call is cancelled only when every caller has gone, and new callers no longer join it, so a call that hangs does not hold them up. A failure reaches every caller and is not remembered. Off by default, per process, and not used by the chat middleware. See [sharing concurrent misses](docs/components/hosting-and-di/README.md#sharing-concurrent-misses).
- An application that keeps every cache in a database can leave out the in-memory engine with one `PackageReference` line. A cache that then still needs the in-memory store fails at startup with an error that says what to do, instead of a bare `FileNotFoundException`. Nothing changes for other applications. See [leave out the in-memory engine](docs/components/hosting-and-di/README.md#leave-out-the-in-memory-engine) and [ADR 0029](docs/decisions/0029-the-in-memory-engine-is-the-default-and-can-be-left-out.md).
- `IEmbedderDecorator` (experimental): wraps the embedder of every cache in the container, as `ISemdisStoreDecorator` does for the store. `CacheComposer` has a new optional constructor argument for it, so code compiled against an older preview must be rebuilt.
- `IChatProviderAdapter.TrustsOptionsProperty`: an adapter can vouch for a property of a derived `ChatOptions` type that it covers in the fingerprint. The default is `false`. The chat middleware guide has [an adapter for Semantic Kernel](docs/components/chat-middleware/README.md#an-adapter-for-semantic-kernel), so calls that carry a `Kernel` can use the cache.
- The privacy guide shows how to stop someone who reads the database from guessing tenant ids: pass an HMAC of the id as `TenantId`. Semdis does not key its scope fingerprint itself ([ADR 0027](docs/decisions/0027-semdis-does-not-key-the-scope-fingerprint.md)).

### Changed

- In-memory store: the time in an entry id comes from the `TimeProvider` of the cache, as in the other stores, and no longer from the system clock. A clock set before 1970 now makes a write throw, also as in the other stores.
- In-memory store: `RemoveByTagAsync` and `RemoveBySourceAsync` find their entries in an index instead of comparing the tags of every entry in the scope. Removing 10 entries from a scope of 100,000 took 5 microseconds instead of 1.3 milliseconds in our measurements. Removing half of a scope is slower than before (1.1 to 1.7 times the time), and writing an entry with tags takes a little longer. A removal of many entries no longer blocks the lookups of its scope until it ends: they run in between, and can still find entries that are not removed yet. The size estimate adds 80 bytes for each tag of an entry (each source is a tag too), so a cache with `MaxBytes` holds fewer entries with tags than before. See [the numbers](docs/decisions/0007-core-engine-frozen-until-redesign.md#amendment-of-2026-12-24).
- **Breaking for your own implementations:** `ISemdisChatBuilder` has a new method with two overloads, `UseSourceProvider`; `IStreamAccumulator` has `Sources` and `HasUnsupportedCitation`; and `IObserveSession.AdmitAsync` takes the answer as a `CachedResponse`. A cache of your own that wraps another one must pass on the new `ISemdisCacheEngine.KeepsSources`, or it does not cache cited answers. An `IChatReplayFactory` of your own must put `ChatServedAnswer.Sources` on the content as citation annotations: an answer with sources that is rebuilt without any is not served (`replay_error`).
- Chat: an answer that a limit or the source policy of the cache refuses is reported as `RejectedTooLarge` or `RejectedByPolicy`, with the reason in `AdmissionCode`.
- `Limits:MaxEntryBytes` works with every store. Before, a cache that set it on a database store failed at startup.
- PostgreSQL: new tables have a nullable `sources` column. An existing table gets it only when its cache saves sources and `CreateSchema` is on; without `CreateSchema` the error gives the statement to run.
- **Breaking for your own implementations:** `ISemdisScopedCache` has a new member, `RemoveBySourceAsync`, and `ISemdisCacheBuilder` and `IComponentRegistry` have one for the source policy.
- PostgreSQL: new tables keep each entry's vector and scope in the table row, so semantic lookups are about 2 to 4.5 times faster in our measurements at 384 and 1,536 dimensions. Above about 2,000 dimensions there is little gain. The storage of tables that exist already is not changed; the docs give the statement to run by hand. Bulk inserts, exact lookups on a table larger than memory, and `EntryCount` after many unvacuumed writes are slower. See [storage of the vectors](docs/extending/storage-providers.md#storage-of-the-vectors).
- **Breaking with a service provider of your own that wraps the root provider:** building a chat client fails when the type given to `UseHitVerifier<T>()` is not registered. It would be created for every check, and the root provider would keep its disposable dependencies until the application stops. Pass an instance, register the type as a singleton that reads the user inside the check, or build the client with Microsoft's root provider.
- Building a chat client from the root provider no longer creates a scope resolver or hit verifier to try it. A missing resolver still fails at that point. One that cannot be created now shows as `scope_error` on each request, and a verifier that cannot be created rejects each hit as `verifier_error`.
- **Breaking for your own `ISemdisChatBuilder` implementations:** the interface has a new member, `UseQuestionSelector`. Code that only calls the builder is not affected.
- **Exact matching keeps the layout of text on several lines.** Line breaks, indentation and the spaces inside each line now count, so a multi-line question no longer matches its one-line form. Line endings (CRLF, CR, LF), white space at the end of each line and blank lines around the text are still ignored, and text on one line matches as before. Multi-line entries that older versions stored in PostgreSQL miss on exact lookup. See [ADR 0019](docs/decisions/0019-multi-line-text-keeps-its-layout.md).
- `Semdis.Testing`: four new conformance tests fail a store that scores vectors without making them unit length, keeps the old tags or time to live when an entry is replaced, or lets an expired entry hide a live one. The exact-match test now also covers text on several lines, so a store that joins lines fails. A third-party store that passed before may newly fail.
- The `NothingCached` warning (event 2017) for `unknown_options` names the options type and the unknown properties, never their values.
- When an embedding generator reports no vector size, as the common OpenAI and Ollama adapters do, the error names the model and says how to give the size.
- `Semdis.Testing`: twenty-five more conformance tests (82 in all) check what a database makes hard, such as large scopes, unusual text, separate caches, sources, the removal of a tenant, the usage of a replaced answer, and the members of a `SemdisStoreBase` provider. A third-party store that passed before may newly fail.
- A store may now differ from the in-memory one in these ways: it keeps text exactly or refuses it; its removal counts and statistics may be approximate under concurrency, as may the status of writes that race on one question; it may give `RejectedTooLarge`, or throw `CacheEntryTooLargeException`, for a database item limit without reporting `SizeLimits`; and a versioned write is ordered at its version check, so in a `SemdisStoreBase` store an invalidation that does not target the entry and lands during the write does not reject it.

### Fixed

- Building a chat client from the root provider failed when the scope resolver was scoped or transient and implemented only `IAsyncDisposable`.
- With a service provider that gives no keyed services, `UseSemdis` applied the options of `AddSemdisChat`, Serve mode included, but silently dropped its resolver, verifier, rules and observers. Building the client now fails, also when a hit verifier or scope resolver for the cache is registered as a keyed service that the provider cannot give. A provider of your own must implement `IKeyedServiceProvider`. This holds when the provider hides the list of set-up caches (`ISemdisChatRegistry`) but still reports the setup as a registered keyed service.
- A scope resolver type that was not registered was never disposed. It is now created for each request and disposed after it, also for a client built in a service scope or without dependency injection.
- Calling `UseScopeResolver` on a `SemdisChatBuilder` again changed the clients that it had already built.
- Two texts that differ only in line breaks or indentation, such as two Python programs, were an exact hit, so one got the other's answer.
- The privacy guide said that `RemoveByTagAsync` and `InvalidateScopeAsync` remove chat entries. They do not reach them; the guide now gives steps that work and their limits.
- The README quickstart did not compile as written. It is now one complete `Program.cs`, and a test keeps it identical to `samples/Semdis.Quickstart`.
- The sample eviction policy in the docs kept removed answers in memory and grew without limit.
- The docs said lookups never wait for each other. A lookup can wait while a write to its scope waits behind a long lookup.
- `CanonicalizeInto` of the built-in Unicode normalizer threw when the text needed NFC composition and the source and destination overlapped.

## [0.1.0-preview.4] - 2026-12-22

Cache metrics, a local dashboard to look at them, and a faster vector index for the in-memory store. All are off until you turn them on.

### Added

- `AddMetrics()` on the `AddSemdis` builder: every cache of the container, on any store, reports lookups, lookup and write times, writes, removals and errors on the `Semdis` meter. Stores that track their own size, like the in-memory one, also report entries, size and limits. The instruments are named `semdis.cache.*`; `AddMeter("Semdis")` finds them together with the chat metrics. No question, answer, tenant or scope is recorded. See [cache metrics](docs/components/telemetry/README.md#cache-metrics).
- `MeteredStore`: the `ISemdisStore` that does the measuring. With metrics on, `SemdisCache.Store` returns it, and the real store is its `Inner`. Wrap a store by hand to measure a cache built without dependency injection.
- `ISemdisStoreDecorator` (experimental): wraps the store of every cache in the container, for example to log or measure it. See [store decorators](docs/components/hosting-and-di/README.md#store-decorators).
- `Semdis.Dashboard`, a new package: `AddSemdisDashboard()` and `MapSemdisDashboard()` add a read-only page at `/semdis` that shows hit rate, lookup time, size, errors and chat outcomes live, and the same numbers as JSON at `/semdis/feed`. By default it is mapped only in Development and answers only requests from the same machine. See [dashboard](docs/components/dashboard/README.md).
- `samples/Semdis.DashboardSample`: a web app with made-up traffic that shows the dashboard. It needs no API key.
- `UseTwoStepIndex()`: an opt-in vector index for the in-memory store that gives the same entries and scores as the default scan, faster: about 6x to 12x at the median over 29,000 real embeddings on an Apple M4 Max, and 3x to 22x on four x64 server processors. It adds about a quarter to the vector memory, which counts against `MaxBytes`. Settings (`Enabled`, `MinEntries`, `SliceDimensions`) bind from `Semdis:Caches:{name}:Components:TwoStepIndex`. See [the two-step index](docs/extending/indexes-and-algorithms.md#the-two-step-index).
- `IVectorIndexFactory.EstimateBytesPerVector`: the memory an index keeps per vector, added to the size estimate of each entry. The default is 0, so existing factories keep working. `IndexAwareSizeEstimator` does the adding for a store you build by hand.
- `eval/Semdis.Eval --search N`: times both indexes on real embeddings and checks that their answers are equal.

### Changed

- The `CacheComposer` constructor has a new optional last argument, `storeDecorators`. No source change is needed, but code compiled against an older preview must be rebuilt.

## [0.1.0-preview.3] - 2026-12-22

A security and correctness release. **Upgrade if you use Serve mode in the chat middleware.** Chat caches start cold after the upgrade, and the PostgreSQL store now searches a scope exactly.

### Security

- Chat: a response that carries a `ConversationId` is never stored. Before, Serve mode replayed it without the id, so the caller's next turn reached the provider without its history, and that answer could be stored and served to others. Requests to a provider that keeps conversations (the OpenAI Responses API stores output by default) are therefore no longer cached unless you make them stateless.
- Chat: a scoped or transient `ISemdisChatScopeResolver` behind a singleton client is taken from a new service scope for every request. Before, the first instance was kept, so a resolver that read the tenant when constructed gave every later request the first tenant's scope.
- Chat: with `Bypass.Tools` off, a request with a hosted tool (web search, file search, MCP server) bypasses as `fingerprint_unavailable`. Before, tools that differed only in their settings shared answers.
- Chat: the request fingerprint is now `chatctx-v2`, so entries stored by earlier previews, which may be affected by the problems above, are never matched again. Chat caches start cold after the upgrade. Old rows stay in PostgreSQL until they expire or you delete them.

### Added

- `SemdisChatOptions.MaxSemanticQuestionChars` (512): a longer question hits only on an exact match, because text shared between long prompts makes different questions look alike.
- `ChatAdmissionCandidate.HasConversationId` and `IStreamAccumulator.HasConversationId`.
- Chat: one warning per reason (event 2017) when the setup keeps requests from being cached, with the remedy. The most common one is an unset temperature.
- `PgVectorStoreOptions.UseHnswIndex` (default `false`): lets semantic lookups in the PostgreSQL store use an approximate HNSW index, for very large single scopes. It can miss stored matches; see [exact search and the optional HNSW index](docs/extending/storage-providers.md#exact-search-and-the-optional-hnsw-index).

### Changed

- The PostgreSQL store no longer creates an HNSW index by default. Tables made by `0.1.0-preview.2` keep theirs: the store ignores it and never drops it, but it still slows writes, so [drop it](docs/extending/storage-providers.md#exact-search-and-the-optional-hnsw-index) once no process runs preview.2. Semantic lookup time now grows with the size of the scope (roughly 10 ms for 10,000 rows of 384 dimensions, 44 ms for 1,536); with large scopes, check the chat middleware's 50 ms `SemanticLookup` timeout.

### Fixed

- Chat: the fresh answer is stored after a semantic hit below `ServeSimilarityThreshold`. Before, the same question went to the provider every time.
- Chat: text with annotations, such as citations, is not stored, because a replay would lose them.
- The privacy guide said nothing is written to disk; the PostgreSQL store writes questions and answers in plain text.
- The PostgreSQL store no longer misses stored answers when other scopes hold the same or similar questions. Semantic lookups went through one HNSW index over all scopes, so nearer rows of other scopes could hide a match; they are now exact within the scope ([ADR 0015](docs/decisions/0015-postgresql-search-is-exact-by-default.md)).
- The in-memory store releases the question, answer and vector of a removed entry at once. Before, the eviction queue and the expiry heap kept replaced, invalidated and (with a time to live) evicted entries alive until they were rebuilt, so memory could grow far past `MaxBytes` and data stayed in memory after `RemoveScope`, `RemoveByTag` or `Remove`. Custom `IEvictionPolicy` implementations that keep their own references should drop removed entries themselves.

## [0.1.0-preview.2] - 2026-12-21

A breaking preview for anyone who implements `ISemdisStore`, `ISemdisScopedCache` or `IQuestionNormalizer`: the store contract is asynchronous. Code that only calls the cache through `ISemdisCache` and `SemdisCache` is not affected. See [ADR 0014](docs/decisions/0014-async-store-contract.md).

### Added

- `Semdis.Storage.PostgreSql`: a store on PostgreSQL with pgvector (`PgVectorStoreFactory`, `PgVectorStore`, `PgVectorStoreOptions`). Entries and scope versions are durable and shared by every process; it supports tags and time to live, checks its tables on first use and creates only what is missing, needs pgvector 0.8 or later, and passes the conformance kit against a real database. See [PostgreSQL with pgvector](docs/extending/storage-providers.md#postgresql-with-pgvector).
- `SemdisStoreConformanceTests.CacheNameFor(int)`: a protected virtual hook that names the cache of each store a kit test creates.
- `eval/Semdis.Eval`: a threshold evaluation harness that runs a real embedding model (all-MiniLM-L6-v2 or bge-small-en-v1.5, in process with ONNX Runtime) over Quora Question Pairs through the cache, and the [choosing a threshold](docs/guides/choosing-a-threshold.md) guide with its measured results. Not packed, never run in CI.
- `StoreResult.Stored`, `StoreResult.Replaced`, `StoreResult.RejectedTooLarge` and `StoreResult.RejectedStaleScope`, so a store provider can report every outcome.
- A public `CacheEntryTooLargeException(long estimatedBytes, long limitBytes)` constructor.
- A provider constructor `CacheEntry(Guid, CacheScope, string, CachedResponse, IReadOnlyCollection<string>?, DateTimeOffset?)` that needs no in-memory bookkeeping.
- `StoreStats` and `ISemdisStore.GetStatsAsync`.
- `EmbeddingValidator` (`Semdis.Abstractions.Embeddings`): the embedding checks and unit normalization every store applies, with the in-memory store's messages.
- `IQuestionNormalizer.GetStorageKey`: a key a store can compare with plain equality (for example a database column with `=`) that matches exactly the questions the in-memory store matches, including `NormalizedIgnoreCase`. Custom normalizers that implement the interface directly must add it; `QuestionNormalizerBase` supplies it for ordinal and ordinal ignore-case comparers.
- Six conformance kit tests (53 in all): a cancelled token stops every call and changes nothing, `TryStore` results carry a status that matches their entry, stats move the right way, exact matching of non-ASCII text agrees with the shared normalizer in every mode, a hit returns the entry as stored, and a stress test that late writes never survive a concurrent invalidation.

### Changed

- The conformance kit gives every store a test creates its own cache name (`conformance_1`, `conformance_2`, ...) instead of `conformance` for all of them, so a store that keeps one table per cache name is not forced to treat different `ExactMatch` modes of one name as separate caches.
- **Breaking:** `ISemdisStore` is asynchronous ([ADR 0014](docs/decisions/0014-async-store-contract.md)). Every operation returns a `ValueTask`, takes embeddings as `ReadOnlyMemory<float>` and accepts a `CancellationToken`: `StoreAsync`, `TryStoreAsync`, `FindExactAsync`, `FindSimilarAsync` (one member with an optional threshold), `GetScopeVersionAsync`, `RemoveAsync(CacheScope, Guid)`, `RemoveScopeAsync`, `RemoveByTagAsync` and `CompactAsync`. `Count` and `EstimatedBytes` are replaced by `GetStatsAsync`, which returns `StoreStats`. The unscoped `Remove(Guid)` is no longer on the interface; `InMemoryStore` keeps it.
- **Breaking:** `ISemdisScopedCache.ScopeVersion` is replaced by `GetScopeVersionAsync(CancellationToken)`.
- **Breaking:** `UnicodeQuestionNormalizer`, `OrdinalQuestionNormalizer` and `QuestionNormalizerFactory` moved from `Semdis.InMemory.Matching` to `Semdis.Abstractions.Matching`, and `IQuestionNormalizerFactory` from `Semdis.InMemory.Interfaces` to `Semdis.Abstractions.Interfaces`. Their behaviour is unchanged.
- **Breaking:** the `CacheEntry` constructor that takes the in-memory store's bookkeeping is now internal; stores use the new public constructor.
- **Breaking:** the conformance kit (`Semdis.Testing`) is asynchronous: its tests return `Task` and its `Put` helper is now `PutAsync`.
- `InMemoryStore` keeps its synchronous, span-based methods and also implements the async contract; its async members complete synchronously and allocate nothing extra.
- The scope handle's `RemoveAsync`, `RemoveByTagAsync`, `InvalidateScopeAsync` and the cache's `CompactAsync` now pass their cancellation token to the store instead of ignoring it.
- `default(StoreResult)` no longer reads as stored: its status is the new `StoreStatus.None`.
- `GetOrCreateAsync` always returns the factory's answer once the factory has returned: storing it ignores cancellation, and a store failure leaves the answer uncached instead of failing the call. `SetAsync` still throws store failures.
- `SetAsync` and `GetOrCreateAsync` no longer read the scope version when `CacheEntryOptions.ExpectedScopeVersion` is supplied.
- The provider `CacheEntry` constructor checks tags and drops duplicates like the in-memory store.
- The chat middleware's store stages are pre-emptive: the scope version read, the exact and semantic lookups and admission each give the store a token that is cancelled at the stage deadline, and stop waiting at the deadline even when the store ignores it. The scope version is now read inside the exact-lookup stage, under its deadline, so a slow or failing read is an `exact` timeout or error instead of an unbounded wait or a `scope_error` bypass.

### Fixed

- Chat middleware: a cache with no engine (the degraded path) whose lookup ignored its token held the probe, and its registration on the caller's token, until the call returned. The degraded lookup now stops waiting at its deadline. An admission write that never returned kept a registration on the caller's token for every request; the write now gets a token of its own, cancelled at the deadline or when the caller cancels. The message of event 2008 (`SlowSyncLookup`) now fits asynchronous stores.

## [0.1.0-preview.1] - 2026-12-21

First preview. Nothing is guaranteed to stay the same; see [STABILITY.md](STABILITY.md).

### Added

- In-memory store (`InMemoryStore`) with exact matching (normalized by default) and semantic matching by cosine similarity, strictly inside an explicit scope.
- Scopes: tenant, authorization scope, knowledge revision, request context, embedding model and dimensions, with a stable SHA-256 fingerprint.
- Expiry (default and per-entry lifetimes), entry and byte limits, second-chance (CLOCK) eviction, removal by id, tag or scope, and a scope version token that rejects late answers.
- `SemdisCache` facade with scope handles: `GetAsync`, `SetAsync`, `GetOrCreateAsync`, `RemoveAsync`, `RemoveByTagAsync`, `InvalidateScopeAsync`.
- `CacheEntryOptions.Validate`: checks tags and time to live with the store's own exceptions and messages. `SetAsync` and `GetOrCreateAsync` call it before embedding or calling the factory, so invalid options throw before any paid work, even on what would be an exact hit.
- `ISemdisStore.Remove(CacheScope, Guid)`: removes an entry only if it belongs to the scope. The scope handle's `RemoveAsync` uses it, so a handle for one tenant can no longer remove another tenant's entry by id.
- Dependency injection (`AddSemdis`): named caches, settings layered from configuration and code, startup validation.
- Embedding support through `Microsoft.Extensions.AI` generators, including keyed generators and custom embedders.
- `IChatClient` middleware (`UseSemdis`, `AddSemdisChat`) in Observe mode: measures would-be hits without changing any answer; bypass rules, request fingerprinting, scope resolvers, per-stage timeouts and streaming support.
- Opt-in Serve mode for the chat middleware (`SemdisChatMode.Serve`): a hit returns the cached answer without calling the provider; a miss, timeout, ineligible request or cache failure calls the provider exactly once and stores the answer like Observe. Observe stays the default. The probe and an optional hit verifier share one `TotalPreProviderBudget`.
- `ServeSimilarityThreshold` on the chat options: in Serve mode a semantic hit is served only at or above this similarity (default off). Below it the provider is called once and the outcome is `HitRejected` with code `below_serve_threshold`. Exact hits are not affected. When the middleware can read the cache's own similarity threshold (a cache with engine access), a lower value is refused.
- Hit verifier (`IChatHitVerifier`, `ChatHitVerifierBase`, `UseHitVerifier`, `Timeouts.Verifier`): a last check on every hit before it is served. Reject, exception and timeout all fail closed to a provider call.
- Served responses are built by `IChatReplayFactory` (default `ChatReplayFactory`) and marked with `semdis.served` in `AdditionalProperties`; streaming replays a cached answer in chunks of `ReplayChunkChars`.
- New outcome kinds `ServedExact`, `ServedSemantic` and `HitRejected` (with `ChatCacheOutcome.RejectionCode`), and `OnServed` / `OnHitRejected` on `SemdisChatObserverBase`.
- Store factory (`ISemdisStoreFactory`, `SemdisStoreFactoryBase`, `UseStore` on the cache builder) and `StoreCapabilities`: each cache picks its store through a factory, and a store that lacks a capability the cache's settings need fails at startup. Marked `[Experimental("SEMDIS001")]`. The in-memory store stays the default.
- `Semdis.Testing`: a store conformance kit (`SemdisStoreConformanceTests`), an abstract xUnit v3 test class a store provider derives from to check its store against the `ISemdisStore` contract.
- Telemetry: a `Semdis` meter and activity source, and structured logs with no question text by default.
- Component interfaces for extending the engine (vector index, question normalizer, eviction policy, size estimator, match guard), marked `[Experimental("SEMDIS001")]`.
- Quality gate: analyzers as errors, public API tracking, tests with coverage, architecture tests, CodeQL, and a local `eng/lint.sh`.
- Project documentation in `docs/`.
- Versions come from git tags (MinVer). See [releasing](docs/engineering/releasing.md).
- Release workflow that publishes to NuGet with trusted publishing, and a package check (`eng/verify-packages.sh`).
- `CONTRIBUTING.md`, `SECURITY.md`, `STABILITY.md`, issue forms and a pull request template.
- Offline quickstart sample, a privacy and data isolation guide, a roadmap and a benchmark project.

[Unreleased]: https://github.com/redd34/Semdis/compare/v0.1.0-preview.4...HEAD
[0.1.0-preview.4]: https://github.com/redd34/Semdis/compare/v0.1.0-preview.3...v0.1.0-preview.4
[0.1.0-preview.3]: https://github.com/redd34/Semdis/compare/v0.1.0-preview.2...v0.1.0-preview.3
[0.1.0-preview.2]: https://github.com/redd34/Semdis/compare/v0.1.0-preview.1...v0.1.0-preview.2
[0.1.0-preview.1]: https://github.com/redd34/Semdis/releases/tag/v0.1.0-preview.1
