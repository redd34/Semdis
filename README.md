# Semdis

**Sem**antic **Di**ctionary **S**erver: a semantic cache for .NET. It answers repeated questions from
cache, first by matching the question text, then by the similarity of question embeddings, strictly
inside an explicit scope (tenant, permissions, knowledge revision, request context, embedding model).

> **Status:** early development. Not yet published to NuGet. The in-memory store is complete and the
> `IChatClient` middleware (passive Observe mode) is in `Semdis.Extensions.AI`; database providers are next.

## Documentation

Full documentation lives in [`docs/`](docs/README.md):

- [Overview](docs/overview/README.md): what Semdis is, the packages, folder map and glossary.
- [Code flow](docs/code-flow/index.html): step-by-step diagrams of every main path (a [Markdown version](docs/code-flow/README.md) renders on GitHub).
- [Components](docs/components/README.md): engine, abstractions, hosting and DI, chat middleware, telemetry, configuration.
- [Extending](docs/extending/README.md): storage providers, index algorithms, embedders, chat policies and the planned server.
- [Engineering](docs/engineering/README.md) and [Decisions](docs/decisions/README.md): conventions, quality tools, and why things are the way they are.

## Packages

| Package | What it contains | Depends on |
|---|---|---|
| `Semdis.Abstractions` | Interfaces and contracts: `ISemdisCache`, `ISemdisStore`, scopes, entries, results, and the component interfaces for extending the engine | nothing |
| `Semdis.InMemory` | The in-memory store (`InMemoryStore`) and its default components | Abstractions, System.Numerics.Tensors |
| `Semdis` | The easy-to-use cache (`SemdisCache`), dependency injection (`AddSemdis`), settings and embedding support | Abstractions, InMemory, Microsoft.Extensions.AI.Abstractions, Microsoft.Extensions.Options |
| `Semdis.Extensions.AI` | The `IChatClient` middleware (`UseSemdis`): passive Observe mode, scope resolution, request fingerprint, bypass rules, telemetry | Semdis, Microsoft.Extensions.AI |
| `Semdis.Testing` | The store conformance kit (`SemdisStoreConformanceTests`): an abstract xUnit v3 test class a store provider derives from to check its store against the `ISemdisStore` contract | Abstractions, xunit.v3.assert, xunit.v3.extensibility.core, Microsoft.Extensions.TimeProvider.Testing |

Most apps reference `Semdis`. Store providers (pgvector, Cosmos DB, MongoDB) will reference only
`Semdis.Abstractions`.

## Quick start

Register an embedding generator (any `IEmbeddingGenerator<string, Embedding<float>>` from
Microsoft.Extensions.AI), then add one or more named caches:

```csharp
using System;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

builder.Services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(myEmbeddingGenerator);

builder.Services.AddSemdis(builder.Configuration.GetSection("Semdis"))
    .ConfigureDefaults(o => o.TimeToLive = TimeSpan.FromHours(6))
    .AddCache("faq", c => c.Configure(o => o.SimilarityThreshold = 0.9f));
```

Use it through a scope handle. The handle embeds for you, only after an exact match misses:

```csharp
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

public sealed class FaqService([FromKeyedServices("faq")] ISemdisCache faq)
{
    public async Task<string> AnswerAsync(string tenant, string question, CancellationToken ct)
    {
        ISemdisScopedCache cache = faq.ForScope(new SemdisScope
        {
            TenantId = tenant,
            AuthorizationScope = "public",
            KnowledgeRevision = "kb-2026-12",
            RequestContext = "faq-assistant:v1",
        });

        CachedResponse answer = await cache.GetOrCreateAsync(
            question,
            async token => new CachedResponse(await CallModelAsync(question, token)),
            cancellationToken: ct);

        return answer.Text;
    }
}
```

Without dependency injection:

```csharp
using Semdis;
using Semdis.Abstractions.Interfaces;

ISemdisCache cache = SemdisCache.Create(myEmbeddingGenerator, threshold: 0.9f);
```

The scope handle also has `GetAsync`, `SetAsync`, `RemoveAsync`, `RemoveByTagAsync` and
`InvalidateScopeAsync`. There is no default tenant and no default threshold: both are always explicit.

## Namespaces

Each namespace matches its package and folder. The `AddSemdis`, `AddSemdisChat` and `UseSemdis`
extension methods stay in `Microsoft.Extensions.*`, so they are found with the usual usings.

```csharp
using Microsoft.Extensions.AI;                     // IEmbeddingGenerator, UseSemdis (chat middleware)
using Microsoft.Extensions.DependencyInjection;    // AddSemdis, AddSemdisChat
using Semdis;                                      // SemdisCache
using Semdis.Abstractions.Interfaces;              // ISemdisCache, ISemdisScopedCache, ISemdisStore, component interfaces
using Semdis.Abstractions.Results;                 // CachedResponse, CacheLookupResult, StoreResult
using Semdis.Abstractions.Scoping;                 // SemdisScope, CacheScope
```

Other namespaces you may need, by package:

| Package | Namespace | Types you touch |
|---|---|---|
| `Semdis.Abstractions` | `Semdis.Abstractions.Interfaces` | `ISemdisCache`, `ISemdisScopedCache`, `ISemdisStore`, `ISemdisCacheProvider` and the component interfaces (`IVectorIndex`, `IVectorIndexFactory`, `IQuestionNormalizer`, `IEvictionPolicy`, `ISizeEstimator`, `IMatchGuard`) |
| | `Semdis.Abstractions.Caching` | `ForScope` and the other scope-handle extensions (`SemdisScopedCacheExtensions`), `CacheEntryOptions` |
| | `Semdis.Abstractions.Results` / `.Scoping` | `CachedResponse`, `CacheLookupResult`, `StoreResult` / `SemdisScope`, `CacheScope` |
| | `Semdis.Abstractions.Matching` / `.Eviction` | `QuestionNormalizerBase`, `ExactMatchMode` / `EvictionPolicyBase` |
| `Semdis.InMemory` | `Semdis.InMemory` | `InMemoryStore`, `InMemoryStoreOptions` |
| | `Semdis.InMemory.Eviction` / `.Indexing` / `.Sizing` | `ClockEvictionPolicy` / `FlatVectorIndex`, `CosineUnitScorer` / `DefaultSizeEstimator` |
| `Semdis` | `Semdis` | `SemdisCache`, `SemdisCacheOptions` |
| | `Semdis.Interfaces` | `ISemdisBuilder`, `ISemdisCacheBuilder`, `ISemdisRegistrations` (replaceable: register an instance before `AddSemdis`) |
| `Semdis.Extensions.AI` | `Semdis.Extensions.AI` | `SemdisChatClient`, `SemdisChatBuilder`, `SemdisChatDependencies` |
| | `Semdis.Extensions.AI.Interfaces` | `ISemdisChatBuilder`, `ISemdisChatScopeResolver`, `IChatBypassRule`, `ISemdisChatObserver`, `ISemdisChatRegistry`, `IChatProbeRunner` |
| | `Semdis.Extensions.AI.Options` / `.Observation` | `SemdisChatOptions`, `SemdisChatMode` / `ChatCacheOutcome`, `ChatOutcomeKind` |
| | `Semdis.Extensions.AI.Eligibility` / `.Scoping` | `ChatRequestView` / `ChatScopeResolution`, `SingleTenantScopeResolver` |

Every interface lives in the `Interfaces` folder and namespace of its package. Chat callbacks such as
`AddSemdisChat(..., chat => ...)` and `UseSemdis("faq", chat => ...)` receive an `ISemdisChatBuilder`.

## Settings

Each named cache reads `Semdis:Defaults`, then `Semdis:Caches:{name}`, then code from
`ConfigureDefaults`, then the cache's own `Configure` (later wins):

```json
{
  "Semdis": {
    "Defaults": {
      "TimeToLive": "06:00:00",
      "Limits": { "MaxEntries": 50000, "MaxBytes": 268435456 }
    },
    "Caches": {
      "faq": {
        "SimilarityThreshold": 0.9,
        "ExactMatch": "Normalized",
        "Embedding": { "GeneratorKey": "small-model", "ModelId": "text-embedding-3-small", "Dimensions": 1536 }
      }
    }
  }
}
```

- **Embedding models.** A cache uses the unkeyed `IEmbeddingGenerator`, a keyed one
  (`Embedding:GeneratorKey` or `UseEmbeddingGeneratorKey`), an instance or factory
  (`UseEmbeddingGenerator`), or a custom `IEmbedder` (`UseEmbedder`). The model id and dimensions come
  from settings or the generator's metadata, and become part of every scope, so vectors from different
  models are never compared. Semdis never disposes a generator you give it.
- **Startup checks.** Invalid settings and caches that cannot be built (for example a missing
  embedding generator) fail when the host starts, with the cache name in the message.

## Chat middleware (Observe mode)

`Semdis.Extensions.AI` adds a `DelegatingChatClient` that measures what a semantic cache **would** do for your live chat traffic, without ever
changing an answer. In `Observe` mode (the default) the provider is called **exactly once per request**, its response is returned as the same
instance, its exceptions propagate unchanged, and nothing from the cache is ever substituted. `Serve` and cached-hit replay come in a later phase.

> **Unset temperature bypasses by default.** A request whose `ChatOptions.Temperature` is null is **bypassed** (no cache work), so a pipeline that never sets a
> temperature shows 100% bypass. Set one (for example `.ConfigureOptions(o => o.Temperature ??= 0.0f)`) or opt in with `UnsetTemperature = Allow`. Watch the
> `semdis.chat.requests` metric by the `semdis.bypass.reason` tag: `temperature_unset` dominating means this is the cause.

`UseSemdis()` without a name resolves the cache like an unkeyed `ISemdisCache`: the only registered cache, or else the one named `default`; with several caches
and none named `default` it throws when the pipeline is built, so pass `UseSemdis("name")`.

```csharp
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

services.AddSemdis(config.GetSection("Semdis")).AddCache("faq", c => c.UseEmbeddingGeneratorKey("embed"));
services.AddSemdisChat("faq", config.GetSection("Semdis"), chat => chat
    .UseScopeResolver<HttpScopeResolver>()          // tenant, authorization and knowledge revision, per request
    .AddObserver(new SavingsReporter()));           // optional: receives one outcome per request
services.AddChatClient(sp => openAiChatClient)
    .ConfigureOptions(o => o.Temperature ??= 0.0f)
    .UseSemdis("faq");

// without dependency injection
IChatClient client = new ChatClientBuilder(inner)
    .UseSemdis(cache, b => b.UseSingleTenantScope("public", "kb-1"))
    .Build();
```

**What it does for each request.** It decides eligibility first (no cache, embedding or resolver work for an ineligible request), computes a
request-context fingerprint, resolves the scope, runs an exact lookup, embeds only after an exact miss, runs a semantic lookup, calls the provider once,
and then stores the answer only if the response was complete, `Stop`-finished and text-only. A would-be hit never stores the fresh response.
By default the cache probe runs **concurrently** with the provider call, so Observe adds about zero latency. Streaming calls are supported: updates pass
through untouched, and the answer is admitted only after the stream ends cleanly.

**Bypass rules (zero cache work).** Tools or tool mode, non-text content, a conversation id, multi-turn history, a temperature above `MaxTemperature`
(default 0.2), an unset temperature (opt in with `UnsetTemperature = Allow`), a raw representation factory, unknown `AdditionalProperties`,
background responses and continuation tokens, an unknown provider or model, an unresolved scope, and any `ChatOptions` property this version does not know.
Custom `IChatBypassRule`s run after the built-in rules and can only add bypasses. Look at the `semdis.chat.requests` metric by `semdis.bypass.reason` to see
how much of your traffic is eligible; if everything is `temperature_unset` or `provider_unknown`, set a temperature or a model id (or `ProviderIdentityOverride`).

**Tenant isolation.** There is no default scope resolver: a missing one fails when the pipeline is built, naming the cache. A request whose scope cannot be
resolved (null, error, timeout, blank part) bypasses. Single-tenant apps opt in with `UseSingleTenantScope`. The fingerprint (`chatctx-v1:` plus SHA-256, stable
across restarts) covers provider and endpoint (no credentials), model, instructions, system and developer messages, response format and schema, sampling options,
stop sequences and trusted additional properties; the embedder identity is part of the scope.

**Failure behaviour.** The cache is never the reason a request fails. Every stage has a deadline (`Timeouts`: scope 50 ms, exact 25 ms, embedding 300 ms,
semantic 50 ms, admission 100 ms, post-provider wait 100 ms). Any cache or embedding failure or timeout proceeds to the provider with no cache work and is counted
(`semdis.chat.fallbacks`). The synchronous engine calls cannot be pre-empted, so their deadlines are detective: a slow call is flagged and its result is discarded.
The provider is never retried; caller cancellation reaches it unchanged.

**Options and live reload.** Bound from `Semdis:Defaults:Chat`, then `Semdis:Caches:{name}:Chat`, then code (`SemdisChatBuilder.Configure`):

```json
{ "Semdis": { "Caches": { "faq": { "SimilarityThreshold": 0.9,
    "Chat": { "Mode": "Observe", "MaxTemperature": 0.2, "UnsetTemperature": "Bypass", "CaptureText": false,
              "Timeouts": { "Embedding": "00:00:00.300" }, "Bypass": { "Tools": true } } } } } }
```

`Mode` (`Observe` or `Bypass`) switches live when the configuration reloads; a reload that fails validation keeps the last good options. Structural parts (resolver,
fingerprinter, rules, observers) are read once, so changing them needs a restart.

**Telemetry and privacy.** Meter and `ActivitySource` named `Semdis` (`AddMeter("Semdis")`, `AddSource("Semdis")`), `Semdis.Chat` log category (event ids 2001-2099).
No question text, vectors, credentials, tenant ids or fingerprint values appear in default logs, metrics or activity tags, and there is no network telemetry.
`CaptureText = true` adds the (truncated) question to the outcome, an activity tag and a debug log, and nowhere else. Estimate savings from the
`WouldHit*` outcomes plus `semdis.chat.tokens{outcome=would_hit}`.

**Pipeline order.** `UseOpenTelemetry`, then `UseSemdis`, then logging, then the provider. Put it after middleware that changes messages or options and before function
invocation (tool calls bypass). Do not stack it with `UseDistributedCache`. In durable or agent frameworks, keep it inside an activity or LLM-call step, never in
replayed orchestrator code; agent threads carry a conversation id or history today, so they bypass. Observe writes real entries, tagged `semdis:observe`; consider a dedicated cache name.

## Extending the engine

The store is built from replaceable components. Each has an allocation-free default, which you can derive from or replace:

| Component | Interface | Default |
|---|---|---|
| Vector search | `IVectorIndex`, `IVectorIndexFactory` | `FlatVectorIndex<CosineUnitScorer>` (SIMD scan) |
| Question normalization | `IQuestionNormalizer` | Unicode normalizer (trim, collapse white space, NFC) |
| Eviction | `IEvictionPolicy` | `ClockEvictionPolicy` (second-chance CLOCK) |
| Size accounting | `ISizeEstimator` | `DefaultSizeEstimator` |
| Match veto | `IMatchGuard` | none |

```csharp
using Microsoft.Extensions.DependencyInjection;
using Semdis.InMemory.Eviction;

services.AddSemdis()
    .AddCache("docs", c => c
        .Configure(o => o.SimilarityThreshold = 0.8f)
        .UseVectorIndex(_ => new MyVectorIndexFactory())
        .UseEvictionPolicy(_ => new ClockEvictionPolicy())
        .ConfigureComponent<MyIndexOptions>("MyIndex"));   // bound from Semdis:Caches:docs:Components:MyIndex
```

The component interfaces are marked `[Experimental("SEMDIS001")]` until 1.0: using the built-in
components needs nothing, but implementing your own reports `SEMDIS001`, so opt in with
`<NoWarn>$(NoWarn);SEMDIS001</NoWarn>`. Their documentation
states which callbacks run under the store's locks and what they must not do. The store checks what
a vector index returns, so a faulty index causes a miss, not a wrong or expired answer.

## The store directly

`InMemoryStore` (`ISemdisStore`) is the synchronous, span-based engine underneath, for callers that
manage embeddings themselves:

```csharp
using System;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Results;
using Semdis.InMemory;

var store = new InMemoryStore(new InMemoryStoreOptions
{
    SimilarityThreshold = 0.9f,
    TimeToLive = TimeSpan.FromHours(24),
    MaxEntries = 10_000,
});

store.Store(scope, "How do I return an item?", new CachedResponse("Use the Orders page."), vector,
    new CacheEntryOptions { Tags = ["doc:42"] });

CacheLookupResult result = store.FindExact(scope, question);   // no embedding needed
if (!result.IsHit)
{
    result = store.FindSimilar(scope, Embed(question));
}

// Protect against late answers: read a token before a slow model call.
long token = store.GetScopeVersion(scope);
StoreResult stored = store.TryStore(scope, question, answer, vector,
    new CacheEntryOptions { ExpectedScopeVersion = token });   // RejectedStaleScope if invalidated meanwhile
```

## How it behaves

- **Scopes are partitions.** All scope fields must match exactly. A lookup never compares text or
  vectors across scopes, so the same question or vector in another scope always misses.
  `CacheScope.Fingerprint` is a stable identifier for a scope across processes.
- **Exact first, then semantic.** Exact matching normalizes text by default (trimmed, repeated white
  space collapsed, Unicode NFC); letter case still matters. Semantic matching returns the most similar
  live entry if its cosine similarity reaches the threshold (inclusive; scores within 1e-5 of 1 count
  as 1).
- **Thread safety.** Every member is safe to call from many threads. Lookups don't wait for each other
  and allocate nothing for ordinary text, including curly quotes and accents.
- **Expiry and limits.** Entries can expire (default and per-entry lifetimes). When full, the store
  evicts the oldest entries first, giving recently used entries a second chance. Oversized entries are
  rejected. There is no background thread: expired entries are cleaned up by later writes, eviction,
  or `Compact()`.
- **Invalidation.** Remove by entry id, by tag within a scope, or a whole scope. A scope version token
  stops late answers from bringing back invalidated data.
- **Each process owns its cache.** Nothing is shared between processes, containers or replicas.

## Build and test

Requires the .NET 10 SDK.

```sh
dotnet build Semdis.slnx -c Release
dotnet test --solution Semdis.slnx -c Release
dotnet format Semdis.slnx --verify-no-changes
```

Warnings are errors. The build runs the .NET analyzers, Meziantou.Analyzer, public API tracking and a
banned-API list (no blocking waits or `DateTime.Now` in library code). Tests use fixed synthetic vectors
and make no network calls.

## Repository layout

```
Semdis.slnx
src/Semdis.Abstractions/       contracts and component interfaces
src/Semdis.InMemory/           in-memory store and default components
src/Semdis/                    cache facade, dependency injection, settings, embeddings
src/Semdis.Extensions.AI/      IChatClient middleware (UseSemdis), Observe mode, telemetry
tests/Semdis.InMemory.Tests/   store tests
tests/Semdis.Tests/            facade, DI and settings tests
tests/Semdis.Extensions.AI.Tests/  middleware tests (fakes only, no network)
samples/Semdis.Sample/         runnable example
```

## License

MIT. See [LICENSE](LICENSE).
