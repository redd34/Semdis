# Extending Semdis

**What this is:** the guide to adding your own parts to Semdis: a different embedder, a smarter vector index, a chat rule, a database store, or (planned) a network server. Read this page first. It lists every extension point (a "seam"), says which one to use for which job, and links to a deeper guide for each area. Anything not built yet is marked **PLANNED**.

## The extension model in five ideas

1. **Contracts live in `Semdis.Abstractions`.** The interfaces (`IEmbedder`, `ISemdisStore`, `IVectorIndex` and so on) sit in `src/Semdis.Abstractions/Interfaces/`. That package has no dependency on any other Semdis package, so a provider package can depend on it alone. This is enforced by a test (`tests/Semdis.Architecture.Tests/ArchitectureRulesTests.cs`).
2. **Every part has a default.** Out of the box you get the in-memory store, a flat vector index, CLOCK eviction, Unicode normalizing, and (for chat) a safe eligibility policy. You replace one part at a time and keep the rest.
3. **You plug in through a builder.** `ISemdisCacheBuilder` has `Use...` methods that take a factory (`Func<ComponentContext, T>`). `ISemdisChatBuilder` has `Use...`, `Add...` and `Replace...` methods for the chat middleware (`src/Semdis/Interfaces/ISemdisCacheBuilder.cs`, `src/Semdis.Extensions.AI/Interfaces/ISemdisChatBuilder.cs`).
4. **Template base classes do the boring half.** For some seams there is an abstract `<Concept>Base` class that implements the interface and handles the shared logic. Examples: `EvictionPolicyBase`, `QuestionNormalizerBase`, `ChatAdmissionPolicyBase`. Prefer deriving from the base when one exists. Small seams with nothing to share, such as `IMatchGuard` and `ISemdisStoreDecorator`, have none.
5. **Some seams are experimental.** Types marked `[Experimental("SEMDIS001")]` can change in any release ([when that ends](../../STABILITY.md#experimental-apis)). To use them you must suppress the `SEMDIS001` warning (`<NoWarn>SEMDIS001</NoWarn>` or `#pragma warning disable SEMDIS001`). The id is defined in `src/Semdis.Abstractions/Constants/AbstractionsConstants.cs`.

![Map of every extension point, grouped by package](../assets/images/extending/extension-points-map.svg)

*Figure 1. All seams by package. Teal is experimental, dashed coral is planned. The [illustrated version](extension-points.html) has a legend and a reading guide.*

## Seams table

"Plug in" shows the entry point you call. "Exp." means `[Experimental("SEMDIS001")]`.

### Engine seams (store, index, matching)

| Seam | Package | What it is for | Default | Plug in | Exp. |
|---|---|---|---|---|---|
| `ISemdisStore` | Abstractions | Where entries live and how lookups run: exact, semantic, TTL, tags, scope versions. Fully asynchronous (`ValueTask`, `ReadOnlyMemory<float>`, a `CancellationToken` on every call) | `InMemoryStore` (`src/Semdis.InMemory/InMemoryStore.cs`); `PgVectorStore` (`src/Semdis.Storage.PostgreSql/PgVectorStore.cs`); the six stores on `SemdisStoreBase` | `new SemdisCache(name, store, embedder)` by hand. `UseStore(factory)` on the builder (wrap your store in an `ISemdisStoreFactory`). See [storage providers](storage-providers.md) | no |
| `IVectorIndexFactory` / `IVectorIndex` | Abstractions | How the best semantic neighbour is found inside one scope | `FlatVectorIndexFactory` (exhaustive scan); `TwoStepVectorIndexFactory` and the approximate `HnswVectorIndexFactory` ship too | `UseVectorIndex(ctx => factory)`, `UseTwoStepIndex()` or `UseHnswIndex()` | yes |
| `ISimilarityScorer` | InMemory (`Semdis.InMemory.Interfaces`) | The math inside `FlatVectorIndex<TScorer>` (a `struct` with static members) | `CosineUnitScorer` | Only by returning `new FlatVectorIndex<MyScorer>(dims)` from your own index factory | no |
| `IMatchGuard` | Abstractions | A last yes/no check on the winning semantic candidate | none (accept everything) | `UseMatchGuard(ctx => guard)` | yes |
| `IQuestionNormalizer` (+ `QuestionNormalizerBase`) | Abstractions | Turns a question into the canonical key used for exact matching | `UnicodeQuestionNormalizer` or `OrdinalQuestionNormalizer`, picked by `ExactMatchMode` | `UseNormalizer(ctx => normalizer)` | yes |
| `IQuestionNormalizerFactory` | Abstractions | Picks a normalizer for an `ExactMatchMode` | `QuestionNormalizerFactory` | Register your own in DI before `AddSemdis` | yes |
| `IEvictionPolicy` (+ `EvictionPolicyBase`) | Abstractions | Chooses which entry to drop when the cache is over its limits | `ClockEvictionPolicy` | `UseEvictionPolicy(ctx => policy)` | yes |
| `ISizeEstimator` | Abstractions | Estimates an entry's bytes for the memory budget | `DefaultSizeEstimator` | `UseSizeEstimator(ctx => estimator)` | yes |

### Embedding seam

| Seam | Package | What it is for | Default | Plug in | Exp. |
|---|---|---|---|---|---|
| `IEmbedder` | Abstractions | Turns text into a vector and reports model id and dimensions | `MeaiEmbedder` wrapping a Microsoft.Extensions.AI `IEmbeddingGenerator<string, Embedding<float>>` | `UseEmbedder(ctx => embedder)`, or `UseEmbeddingGenerator(...)`. See [embedders](embedders.md) | no |
| `IEmbedderResolver` | Semdis | Decides which embedder a cache gets (precedence rules) | `EmbedderResolver` | Register your own in DI before `AddSemdis` | no |
| `IEmbedderDecorator` | Semdis | Wraps the embedder of every cache in the container. Several apply in registration order, the last one outermost | none; `AddCircuitBreaker()` adds `CircuitBreakerDecorator` | `services.AddSingleton<IEmbedderDecorator, Mine>()` (DI path only) | yes |

### Facade and composition seams

| Seam | Package | What it is for | Default | Plug in | Exp. |
|---|---|---|---|---|---|
| `ISemdisCache` / `ISemdisScopedCache` | Abstractions | The public, async cache API your application calls | `SemdisCache` / `SemdisScopedCache` | Implement them to build a remote client. See [servers and hosting](servers-and-hosting.md) | no |
| `ISemdisCacheEngine` | Abstractions | Exposes `Store` and `Embedder` so the chat middleware can time each stage | `SemdisCache` | Implement it next to `ISemdisCache` | no |
| `ISemdisStoreDecorator` | Abstractions | Wraps the store of every cache in the container, for example to measure or log it. Several apply in registration order, the last one outermost | none; `AddMetrics()` adds `MetricsStoreDecorator`, `AddCircuitBreaker()` adds `CircuitBreakerDecorator` | `services.AddSingleton<ISemdisStoreDecorator, Mine>()` (DI path only). See [store decorators](../components/hosting-and-di/README.md#store-decorators) | yes |
| `ISemdisCacheProvider` | Abstractions | Looks up named caches | `SemdisCacheProvider` | Register your own in DI | no |
| `ICacheComposer` | Semdis | Builds the `SemdisCache` from options and components. Gets the store from the cache's store factory (`UseStore`, else `InMemoryStoreFactory`), then applies the store decorators. The embedder decorators come before that | `CacheComposer` | Register your own in DI before `AddSemdis` (DI path only) | no |
| `IComponentRegistry`, `ISemdisCacheBuilder`, `ISemdisBuilder`, `ISemdisRegistrations`, `ISemdisCacheFactory` | Semdis | Build-time wiring. Replace only for deep changes | `ComponentRegistry`, `SemdisCacheBuilder`, `SemdisBuilder`, `SemdisRegistrations`, `SemdisCacheFactory` | Register an instance (registrations) or service before `AddSemdis` | no |

### Chat middleware seams (`Semdis.Extensions.AI`)

| Seam | What it is for | Default | Plug in |
|---|---|---|---|
| `ISemdisChatScopeResolver` | Decides tenant, authorization scope and knowledge revision per request | none: **required** | `UseScopeResolver(...)` (four overloads), `UseSingleTenantScope(...)` |
| `IChatBypassRule` | Adds a reason to skip the cache for a request | none | `AddBypassRule(rule)` |
| `IChatEligibilityPolicy` (+ `ChatEligibilityPolicyBase`) | The whole "may this request use the cache" decision | `DefaultChatEligibilityPolicy` | `ReplaceEligibilityPolicy(policy)` (advanced, unsafe) |
| `IChatProviderAdapter` | Declares which provider-specific options are safe to ignore | none | `AddProviderAdapter(adapter)` |
| `IChatRequestFingerprinter` (+ `ChatRequestFingerprinterBase`) | Hashes everything that changes an answer into the scope's request context | `Sha256ChatRequestFingerprinter` | `UseFingerprinter(f)` |
| `IFingerprintContributor` | Adds your own fields to the fingerprint | none | `AddFingerprintContributor(c)` |
| `IChatAdmissionPolicy` (+ `ChatAdmissionPolicyBase`) | Decides whether a provider answer may be stored | `DefaultChatAdmissionPolicy.Instance` | `UseAdmissionPolicy(p)` |
| `ISemdisChatObserver` (+ `SemdisChatObserverBase`) | Receives one outcome per request, for metrics and logs | none | `AddObserver(o)`, `services.AddSemdisOutcomeObserver<T>()` |
| `IChatProbeRunner` | Runs the exact then semantic lookup with deadlines | `ChatProbeRunner` | Register in DI before `AddSemdisChat` |
| `IChatModeHandler` | One handler per mode (bypass, observe) | `BypassChatHandler`, `ObserveChatHandler` | **Not pluggable today.** `SemdisChatClient` holds two fixed fields (`src/Semdis.Extensions.AI/SemdisChatClient.cs`) |

Details for each chat seam are in [chat policies](chat-policies.md).

## Decision guide: "I want to..."

| I want to... | Implement or use | Guide |
|---|---|---|
| Use a different embedding model or vendor | `IEmbeddingGenerator<string, Embedding<float>>` (preferred) or `IEmbedder` | [embedders](embedders.md) |
| Store entries in a database so they survive restarts or are shared | A `Semdis.Storage.*` package (PostgreSQL, Cosmos DB, DynamoDB, Qdrant, Redis, MongoDB, SQLite), or your own on `SemdisStoreBase` | [storage providers](storage-providers.md) |
| Search faster with many entries (IVF, quantization) | `IVectorIndexFactory` + `IVectorIndex` | [indexes and algorithms](indexes-and-algorithms.md) |
| Change the similarity math of the flat scan | `ISimilarityScorer` struct in a custom index factory | [indexes and algorithms](indexes-and-algorithms.md) |
| Reject near-misses that "feel" wrong | `IMatchGuard` | [indexes and algorithms](indexes-and-algorithms.md) |
| Match questions that differ only in spacing, case or punctuation | `QuestionNormalizerBase` | [indexes and algorithms](indexes-and-algorithms.md) |
| Evict by a different rule (FIFO, LFU, cost-aware) | `EvictionPolicyBase` | [indexes and algorithms](indexes-and-algorithms.md) |
| Keep private questions out of the cache | `IChatBypassRule` | [chat policies](chat-policies.md) |
| Separate tenants or users in the chat cache | `ISemdisChatScopeResolver` | [chat policies](chat-policies.md) |
| Match only the question in a prompt that also holds context | `UseQuestionSelector` | [chat policies](chat-policies.md#question-selector) |
| Save the documents my application put into the prompt | `UseSourceProvider`, `ICachedSourceMapper<T>` | [caching sources](../guides/source-caching.md#documents-you-search-for-yourself) |
| Keep answers from some documents out of the cache | `ISourcePolicy` | [caching sources](../guides/source-caching.md#a-rule-of-your-own) |
| Stop storing short or odd answers | `ChatAdmissionPolicyBase` | [chat policies](chat-policies.md) |
| Send hit-rate numbers to my metrics system | Nothing to write: `AddMetrics()` and the `Semdis` meter. For one record per chat request, `SemdisChatObserverBase` | [telemetry](../components/telemetry/README.md#cache-metrics), [chat policies](chat-policies.md) |
| Do something around every store call (log, measure, inject faults) | `ISemdisStoreDecorator` | [store decorators](../components/hosting-and-di/README.md#store-decorators) |
| Change who may open the dashboard, or add a panel | `DashboardRequestHandler`, or the page's `PANELS` list | [dashboard](../components/dashboard/README.md#add-a-panel) |
| Make a provider's custom option part of the cache key | `IChatProviderAdapter` or `IFingerprintContributor` | [chat policies](chat-policies.md) |
| Share one cache between many apps over the network | A Semdis server and an `ISemdisCache` client (**PLANNED**) | [servers and hosting](servers-and-hosting.md) |
| Serve cached answers to the user in chat | `Mode = Serve`, plus an optional `IChatHitVerifier` | [chat policies](chat-policies.md#hit-verifier-and-serve-mode) |

## Rules every extension follows

These come from the project's engineering rules and are checked by `tests/Semdis.Architecture.Tests/StructureRulesTests.cs`.

- **Namespaces follow folders.** A type in `src/Semdis.InMemory/Eviction/` lives in `Semdis.InMemory.Eviction`.
- **Interfaces live in an `Interfaces/` folder** (namespace `...Interfaces`), one per file.
- **Public types sit behind an interface or an abstract base.** Extension classes are public, not sealed, and have virtual members where it makes sense.
- **Constants live in one `Constants/<X>Constants.cs` per package.** Do not scatter magic numbers.
- **Thread safety is your job.** The cache is a singleton used by many threads. Each seam's guide states the locking contract.
- **Do not rely on the engine to catch your mistakes.** It does double-check an index result (a bad slot, an expired entry or a score under the threshold counts as a miss), but it cannot repair a broken plug-in. Test yours.

> **Note:** the engine in `Semdis.InMemory` changes in small, measured steps ([ADR 0007](../decisions/0007-core-engine-frozen-until-redesign.md)). Plug-in work should happen through the seams, not by editing the engine.

## What is not pluggable yet

Stated plainly so you do not go looking:

- There are database stores for PostgreSQL, Azure Cosmos DB, DynamoDB, Qdrant, Redis, MongoDB and SQLite ([storage providers](storage-providers.md)). SQL Server has none yet, and no database store has size limits.
- Scope versions are per process for the in-memory store; a database provider needs a durable counter ([storage providers](storage-providers.md#gaps-in-the-repo-today)), as `SemdisStoreBase` and the PostgreSQL store do.
- A chat-middleware stage deadline cancels the store call's token and stops waiting for it, but cannot cut short a store call that blocks its thread. That is bounded only by the probe-level wait.
- No sparse or lexical retrieval seam; `IMatchGuard` does not see the query text.
- The only built-in verifier for Serve mode compares [numbers and negation](../components/chat-middleware/README.md#numbers-and-negation). Anything more is yours to write with `IChatHitVerifier`.
- No server project, Dockerfile or wire contract in the repo.

## Pages in this section

| Page | Read it when |
|---|---|
| [Extension points (illustrated)](extension-points.html) | You want the picture first |
| [Storage providers](storage-providers.md) | You want to back the cache with a database, or write a provider |
| [Indexes and algorithms](indexes-and-algorithms.md) | You want a faster index, a guard, a normalizer or an eviction policy |
| [Embedders](embedders.md) | You want a different embedding source |
| [Chat policies](chat-policies.md) | You want to change what the chat middleware caches |
| [Servers and hosting](servers-and-hosting.md) | You want to run Semdis as a service (PLANNED) |

## Related

- [Docs home](../README.md)
- [Components: abstractions](../components/abstractions/README.md)
- [Components: cache engine](../components/cache-engine/README.md)
- [Components: hosting and DI](../components/hosting-and-di/README.md)
- [Components: chat middleware](../components/chat-middleware/README.md)
- [Components: dashboard](../components/dashboard/README.md)
- [Code flow](../code-flow/README.md)
- [Engineering rules](../engineering/README.md)
- [Decisions](../decisions/README.md)
