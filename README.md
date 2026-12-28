# Semdis

**Sem**antic **Di**ctionary **S**erver: a semantic cache for .NET. It answers repeated questions from
cache, first by matching the question text, then by the similarity of question embeddings, strictly
inside an explicit scope (tenant, permissions, knowledge revision, request context, embedding model).
Try it in your browser on the [project page](https://redd34.github.io/Semdis/).

> **Status:** preview. The first preview on nuget.org was `0.1.0-preview.1`. Every version after it, and `main`, has an asynchronous store contract, which breaks anyone who implements `ISemdisStore` (see [STABILITY.md](https://github.com/redd34/Semdis/blob/main/STABILITY.md) and [ADR 0014](https://github.com/redd34/Semdis/blob/main/docs/decisions/0014-async-store-contract.md)).
>
> What exists today: the in-memory store is complete, there are database stores for PostgreSQL, Azure Cosmos DB, DynamoDB, Qdrant, Redis, MongoDB and SQLite (see [storage providers](https://github.com/redd34/Semdis/blob/main/docs/extending/storage-providers.md)), and the `IChatClient` middleware is in `Semdis.Extensions.AI`, with passive Observe mode (the default) and opt-in
> Serve mode; what comes next is in the [roadmap](https://github.com/redd34/Semdis/blob/main/docs/roadmap.md). Any public API may change before 1.0: read [STABILITY.md](https://github.com/redd34/Semdis/blob/main/STABILITY.md).

```sh
dotnet add package Semdis --prerelease
dotnet add package Semdis.Extensions.AI --prerelease   # only for the IChatClient middleware
dotnet add package Semdis.Dashboard --prerelease       # only for the local dashboard (ASP.NET Core)
```

## Quickstart (no API key)

This runs offline with a tiny fake embedder. Create a console app with `dotnet new console`, add the `Semdis` package as above, replace `Program.cs` with this and run `dotnet run`:

```csharp
using Microsoft.Extensions.AI;
using Semdis;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

ISemdisCache cache = SemdisCache.Create(new ToyEmbedder(), threshold: 0.9f);
ISemdisScopedCache faq = cache.ForScope(new SemdisScope { TenantId = "contoso", AuthorizationScope = "public", KnowledgeRevision = "kb-1", RequestContext = "quickstart:v1" });
await faq.GetOrCreateAsync("How do I reset my password?", _ => new ValueTask<CachedResponse>(new CachedResponse("Use the Forgot password link on the sign-in page.")));
CacheLookupResult hit = await faq.GetAsync("I forgot my password, how do I change it?");   // a reworded question
Console.WriteLine($"{hit.MatchKind} (similarity {hit.Similarity:F2}): {hit.Entry?.Response.Text}");

// A toy embedder, so this runs with no API key. It only counts a few words: use a real one in your app.
class ToyEmbedder : IEmbeddingGenerator<string, Embedding<float>>
{
    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default) =>
        Task.FromResult(new GeneratedEmbeddings<Embedding<float>>(values.Select(text => new Embedding<float>(
            new[] { Count(text, "reset", "forgot", "change"), Count(text, "password"), Count(text, "refund", "return"), 0.01f }))));

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceType == typeof(EmbeddingGeneratorMetadata) ? new EmbeddingGeneratorMetadata("toy", null, "toy-words", 4) : null;

    public void Dispose()
    {
    }

    private static float Count(string text, params string[] words) => words.Count(word => text.Contains(word, StringComparison.OrdinalIgnoreCase));
}
```

Expected output: `Semantic (similarity 0.95): Use the Forgot password link on the sign-in page.` In a real app, pass any
`IEmbeddingGenerator<string, Embedding<float>>` from Microsoft.Extensions.AI instead of `ToyEmbedder`. The same code is in
`samples/Semdis.Quickstart`, and a test keeps the two identical.

## Documentation

Full documentation lives in [`docs/`](https://github.com/redd34/Semdis/blob/main/docs/README.md):

- [Overview](https://github.com/redd34/Semdis/blob/main/docs/overview/README.md): what Semdis is, the packages, folder map and glossary.
- [Code flow](https://github.com/redd34/Semdis/blob/main/docs/code-flow/index.html): step-by-step diagrams of every main path (a [Markdown version](https://github.com/redd34/Semdis/blob/main/docs/code-flow/README.md) renders on GitHub).
- [Components](https://github.com/redd34/Semdis/blob/main/docs/components/README.md): engine, abstractions, hosting and DI, chat middleware, telemetry, dashboard, configuration.
- [Extending](https://github.com/redd34/Semdis/blob/main/docs/extending/README.md): storage providers, index algorithms, embedders, chat policies and the planned server.
- [Engineering](https://github.com/redd34/Semdis/blob/main/docs/engineering/README.md) and [Decisions](https://github.com/redd34/Semdis/blob/main/docs/decisions/README.md): conventions, quality tools, and why things are the way they are.
- [Privacy and data isolation](https://github.com/redd34/Semdis/blob/main/docs/guides/privacy-and-isolation.md), [Roadmap](https://github.com/redd34/Semdis/blob/main/docs/roadmap.md), [Benchmarks](https://github.com/redd34/Semdis/blob/main/docs/engineering/benchmarks.md).
- Project files: [STABILITY.md](https://github.com/redd34/Semdis/blob/main/STABILITY.md), [CHANGELOG.md](https://github.com/redd34/Semdis/blob/main/CHANGELOG.md), [CONTRIBUTING.md](https://github.com/redd34/Semdis/blob/main/CONTRIBUTING.md), [SECURITY.md](https://github.com/redd34/Semdis/blob/main/SECURITY.md).

## Choosing the match threshold

The threshold is the cosine similarity (from 0 to 1) a stored question must reach for the cache to treat a new
question as the same. There is no default: you always pick one.

Higher values give fewer wrong answers and fewer hits; no value gives none. Measured with **one model, all-MiniLM-L6-v2**,
on 4,000 Quora question pairs ([threshold guide](https://github.com/redd34/Semdis/blob/main/docs/guides/choosing-a-threshold.md)):

| Threshold | Reworded questions that hit | Related but different questions that hit |
|---|---|---|
| 0.80 | 78% | 21% |
| 0.86 | 60% | 12% |
| 0.90 | 43% | 7% |
| 0.95 | 22% | 2% |

Questions that differ in one number or name ("2 day" or "3 day" tour) score as high as true rewordings, so use a hit
verifier where details matter. Another model needs other values: bge-small-en-v1.5 scores everything higher. So measure
with your own traffic:

1. Run the chat middleware in **Observe** mode (the default). It never changes an answer, and records what the cache *would* have done.
2. Collect the would-hit outcomes (`WouldHit*`, and the `semdis.chat.requests` metric) and read a sample of the matched pairs by hand.
3. Count how many pairs are really the same question. If wrong matches appear, raise the threshold; if too few hits, lower it a little.
4. Repeat with a new value until wrong matches are rare enough for your use, then keep that threshold. With enough checked pairs (often several hundred
   or more), `ThresholdCalibrator` can find the lowest safe value for you ([how](https://github.com/redd34/Semdis/blob/main/docs/guides/choosing-a-threshold.md#calibrate-with-your-own-traffic)).

## Known limits

- **The in-memory store is per process and lost on restart.** A database store keeps entries and scope versions in the database; none has size limits (use time to live and `AddSweeper()`). Except for PostgreSQL they are experimental, not in a released version yet, and tested against containers and emulators only. Each has its own needs and limits: see [storage providers](https://github.com/redd34/Semdis/blob/main/docs/extending/storage-providers.md).
- **Expired entries stay until something removes them.** That is a later write, eviction, `Compact()`, or the background sweeper if you turn it on with `AddSweeper()`.
- **The circuit breaker is off by default.** Without `AddCircuitBreaker()`, a failing store or embedder is tried again on every request. In the chat middleware each of those tries is bounded by a timeout.
- **Concurrent identical misses each call the model by default.** `ShareConcurrentMisses` lets the `GetOrCreateAsync` calls of one process share a call. It does not work across processes, and the chat middleware does not use it.
- **Scope hashes are not keyed.** The scope fingerprint is a plain SHA-256, so low-entropy ids can be guessed by anyone who can read the database. If that matters, pass an HMAC of the id as the tenant id: see the [privacy guide](https://github.com/redd34/Semdis/blob/main/docs/guides/privacy-and-isolation.md).
- **Entries stay after a model change.** They are in a separate partition and never match, but they still use memory until evicted or removed.
- **Served answers are text, with citations if you save sources** (`Sources:Save`, [guide](https://github.com/redd34/Semdis/blob/main/docs/guides/source-caching.md)). By default an answer with citations is not cached. A served answer has no token usage, model id or response id. What it saved is on the outcome (`MatchedUsage`) and in `semdis.chat.saved.tokens`, for now only with the in-memory store.

## Packages

| Package | What it contains | Depends on |
|---|---|---|
| `Semdis.Abstractions` | Interfaces and contracts: `ISemdisCache`, the asynchronous `ISemdisStore`, scopes, entries, results, the component interfaces for extending the engine, and the helpers every store shares (the question normalizer and `EmbeddingValidator`) | System.Numerics.Tensors |
| `Semdis.InMemory` | The in-memory store (`InMemoryStore`) and its default components. Comes with `Semdis`; an app with only database stores can [leave it out](https://github.com/redd34/Semdis/blob/main/docs/components/hosting-and-di/README.md#leave-out-the-in-memory-engine) | Abstractions, System.Numerics.Tensors |
| `Semdis` | The easy-to-use cache (`SemdisCache`), dependency injection (`AddSemdis`), settings, embedding support, opt-in cache metrics (`AddMetrics`), an opt-in sweeper for expired entries (`AddSweeper`) and opt-in circuit breakers (`AddCircuitBreaker`) | Abstractions, InMemory, Microsoft.Extensions.AI.Abstractions, Microsoft.Extensions.Options |
| `Semdis.Extensions.AI` | The `IChatClient` middleware (`UseSemdis`): passive Observe mode, opt-in Serve mode, scope resolution, request fingerprint, bypass rules, telemetry | Semdis, Microsoft.Extensions.AI |
| `Semdis.Storage.PostgreSql` | A durable store on PostgreSQL with pgvector (`PgVectorStoreFactory`): exact and cosine lookup, tags, time to live and scope versions shared by every process. See [PostgreSQL with pgvector](https://github.com/redd34/Semdis/blob/main/docs/extending/storage-providers.md#postgresql-with-pgvector) | Abstractions, Npgsql |
| `Semdis.Storage.CosmosDb` | A store on Azure Cosmos DB for NoSQL. Needs strong consistency by default. See [Azure Cosmos DB](https://github.com/redd34/Semdis/blob/main/docs/extending/storage-providers.md#azure-cosmos-db) | Abstractions, Microsoft.Azure.Cosmos, Newtonsoft.Json |
| `Semdis.Storage.DynamoDb` | A store on Amazon DynamoDB, for small scopes. See [DynamoDB](https://github.com/redd34/Semdis/blob/main/docs/extending/storage-providers.md#dynamodb) | Abstractions, AWSSDK.DynamoDBv2 |
| `Semdis.Storage.Qdrant` | A store on Qdrant 1.16 or later. See [Qdrant](https://github.com/redd34/Semdis/blob/main/docs/extending/storage-providers.md#qdrant) | Abstractions, Qdrant.Client, Google.Protobuf |
| `Semdis.Storage.Redis` | A store on Redis 8 with vector sets. By default it refuses a server that does not write every change to disk, may evict keys, or has replicas. See [Redis 8](https://github.com/redd34/Semdis/blob/main/docs/extending/storage-providers.md#redis-8) | Abstractions, StackExchange.Redis |
| `Semdis.Storage.MongoDb` | A store on MongoDB, for small scopes. See [MongoDB](https://github.com/redd34/Semdis/blob/main/docs/extending/storage-providers.md#mongodb) | Abstractions, MongoDB.Driver |
| `Semdis.Storage.Sqlite` | A store in a SQLite file, for one host. See [SQLite](https://github.com/redd34/Semdis/blob/main/docs/extending/storage-providers.md#sqlite) | Abstractions, Microsoft.Data.Sqlite |
| `Semdis.Dashboard` | A local, read-only page that shows what the caches of an ASP.NET Core app are doing (`AddSemdisDashboard`, `MapSemdisDashboard`). See [dashboard](https://github.com/redd34/Semdis/blob/main/docs/components/dashboard/README.md) | Semdis, the ASP.NET Core shared framework |
| `Semdis.Testing` | The store conformance kit (`SemdisStoreConformanceTests`): an abstract xUnit v3 test class a store provider derives from to check its store against the `ISemdisStore` contract | Abstractions, xunit.v3.assert, xunit.v3.extensibility.core, Microsoft.Extensions.TimeProvider.Testing |

Most apps reference `Semdis`. Store providers reference only `Semdis.Abstractions` and their database
driver. To write one, see [write a provider on `SemdisStoreBase`](https://github.com/redd34/Semdis/blob/main/docs/extending/storage-providers.md#write-a-provider-on-semdisstorebase).

## Using dependency injection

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

This one-liner needs a generator that reports its model id and vector size. The common OpenAI and Ollama adapters report
no size unless you give them one, and Semdis never guesses it. Pass your model's size to the adapter if
both take one (for example `AsIEmbeddingGenerator(1536)`), or set it on the cache with the `Create` that takes a configure
callback:

```csharp
ISemdisCache cache = SemdisCache.Create("faq", b => b
    .Configure(o => { o.SimilarityThreshold = 0.9f; o.Embedding.Dimensions = 1536; })
    .UseEmbeddingGenerator(myEmbeddingGenerator));
```

The scope handle also has `GetAsync`, `SetAsync`, `SetManyAsync` (loads many known answers at once),
`RemoveAsync`, `RemoveByTagAsync` and `InvalidateScopeAsync`. `RemoveTenantAsync` on the cache removes
every answer of a tenant, over all its scopes. There is no default tenant and no default threshold: both
are always explicit.

Once the factory of `GetOrCreateAsync` returns, its answer is always returned. Storing it ignores the
caller's cancellation, and a failed cache write only means the answer is not cached. If the store or the
embedder fails before that, the factory runs anyway and its answer is not stored: set `OnCacheFailure` to
hear about it, or `ThrowOnCacheFailure` to get the exception. `SetAsync` still throws when the store
fails. Both read the scope version before other store work, unless you supply
`CacheEntryOptions.ExpectedScopeVersion`: a supplied version is used as it is and not read again.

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
| `Semdis.Abstractions` | `Semdis.Abstractions.Interfaces` | `ISemdisCache`, `ISemdisScopedCache`, `ISemdisStore`, `ISemdisCacheProvider` and the component interfaces (`IVectorIndex`, `IVectorIndexFactory`, `IQuestionNormalizer`, `IQuestionNormalizerFactory`, `IEvictionPolicy`, `ISizeEstimator`, `IMatchGuard`) |
| | `Semdis.Abstractions.Caching` | `ForScope` and the other scope-handle extensions (`SemdisScopedCacheExtensions`), `CacheEntryOptions` |
| | `Semdis.Abstractions.Results` / `.Scoping` | `CachedResponse`, `CacheLookupResult`, `StoreResult` / `SemdisScope`, `CacheScope` |
| | `Semdis.Abstractions.Matching` / `.Eviction` | `QuestionNormalizerBase`, `UnicodeQuestionNormalizer`, `OrdinalQuestionNormalizer`, `QuestionNormalizerFactory`, `ExactMatchMode` / `EvictionPolicyBase` |
| | `Semdis.Abstractions.Embeddings` | `EmbeddingValidator`, `EmbedderIdentity` |
| `Semdis.InMemory` | `Semdis.InMemory` | `InMemoryStore`, `InMemoryStoreOptions` |
| | `Semdis.InMemory.Eviction` / `.Indexing` / `.Sizing` | `ClockEvictionPolicy` / `FlatVectorIndex`, `TwoStepVectorIndex`, `TwoStepIndexOptions`, `HnswVectorIndex`, `HnswIndexOptions`, `CosineUnitScorer` / `DefaultSizeEstimator`, `IndexAwareSizeEstimator` |
| `Semdis` | `Semdis` | `SemdisCache`, `SemdisCacheOptions` |
| | `Semdis.Interfaces` | `ISemdisBuilder`, `ISemdisCacheBuilder`, `ISemdisRegistrations` (replaceable: register an instance before `AddSemdis`) |
| `Semdis.Extensions.AI` | `Semdis.Extensions.AI` | `SemdisChatClient`, `SemdisChatBuilder`, `SemdisChatDependencies` |
| | `Semdis.Extensions.AI.Interfaces` | `ISemdisChatBuilder`, `ISemdisChatScopeResolver`, `IChatBypassRule`, `ISemdisChatObserver`, `ISemdisChatRegistry`, `IChatProbeRunner`, `IChatHitVerifier`, `IChatSourceProvider`, `IChatReplayFactory` |
| | `Semdis.Extensions.AI.Options` / `.Observation` | `SemdisChatOptions`, `SemdisChatMode` / `ChatCacheOutcome`, `ChatOutcomeKind` |
| | `Semdis.Extensions.AI.Eligibility` / `.Scoping` | `ChatRequestView` / `ChatScopeResolution`, `SingleTenantScopeResolver` |
| | `Semdis.Extensions.AI.Verification` | `ChatHitVerifierBase`, `NumberAndNegationVerifier`, `ChatHitCandidate`, `ChatHitVerdict` |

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

## See what the cache is doing

Add the package and two lines to an ASP.NET Core app that uses Semdis:

```sh
dotnet add package Semdis.Dashboard --prerelease
```

```csharp
builder.Services.AddSemdisDashboard();   // also turns cache metrics on
app.MapSemdisDashboard();                // the page at /semdis
```

![The Semdis dashboard: a hit rate split into exact hits, semantic hits and not found, with charts of hit rate, lookup time, lookups and writes over the last minute](https://raw.githubusercontent.com/redd34/Semdis/main/site/dashboard.png)

No app yet? [Try it from an empty folder](https://github.com/redd34/Semdis/blob/main/docs/components/dashboard/README.md#try-it-from-an-empty-folder): one file to paste, about two minutes.

The page shows hit rate, lookup time, size, errors and chat outcomes for each cache, live. It never shows questions, answers or
tenants. By default it exists only in Development and answers only your own machine; before you loosen that, read
[who may see it](https://github.com/redd34/Semdis/blob/main/docs/components/dashboard/README.md#who-may-see-it).

To try it with made-up traffic (no API key), run the sample and open http://localhost:5210/semdis:

```sh
dotnet run --project samples/Semdis.DashboardSample
```

For production, leave the page out and send the same numbers to your own monitoring: call `AddMetrics()` on the `AddSemdis` builder and
subscribe with `AddMeter("Semdis")`. Every instrument is listed in [telemetry](https://github.com/redd34/Semdis/blob/main/docs/components/telemetry/README.md#cache-metrics).

## Chat middleware (Observe and Serve modes)

`Semdis.Extensions.AI` adds a `DelegatingChatClient` that first measures what a semantic cache **would** do for your live chat traffic, without ever
changing an answer, and, once you opt in, answers repeated questions from the cache. In `Observe` mode (the default) the provider is called **exactly once per request**, its response is returned as the same
instance, its exceptions propagate unchanged, and nothing from the cache is ever substituted. When the Observe numbers convince you, switch a cache to
`Serve` (see *Serve mode* below).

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
and then stores the answer only if the response was complete, `Stop`-finished and text-only (with citations, if the cache saves sources). A would-be hit never stores the fresh response.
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

**Failure behaviour.** The cache is never the reason a request fails. Every stage has a deadline (`Timeouts`: scope 50 ms, exact 25 ms, embedding 300 ms or, in Observe while the provider runs, 5 s,
semantic 50 ms, admission 100 ms, post-provider wait 100 ms). Any cache or embedding failure or timeout proceeds to the provider with no cache work and is counted
(`semdis.chat.fallbacks`). Each store call gets a token that is cancelled at its stage deadline, and the middleware stops waiting at the deadline even if the
store ignores the token. The exact stage reads the scope version and then looks up the question, so with a database store `ExactLookup` covers two round
trips and usually needs raising. A store that blocks its thread synchronously is bounded by the probe-level wait, not per stage.
The provider is never retried; caller cancellation reaches it unchanged.

**Options and live reload.** Bound from `Semdis:Defaults:Chat`, then `Semdis:Caches:{name}:Chat`, then code (`SemdisChatBuilder.Configure`):

```json
{ "Semdis": { "Caches": { "faq": { "SimilarityThreshold": 0.9,
    "Chat": { "Mode": "Observe", "MaxTemperature": 0.2, "UnsetTemperature": "Bypass", "CaptureText": false,
              "Timeouts": { "Embedding": "00:00:00.300" }, "Bypass": { "Tools": true } } } } } }
```

`Mode` (`Observe`, `Serve` or `Bypass`) switches live when the configuration reloads; a reload that fails validation keeps the last good options. Structural parts (resolver,
fingerprinter, rules, observers) are read once, so changing them needs a restart.

**Telemetry and privacy.** Meter and `ActivitySource` named `Semdis` (`AddMeter("Semdis")`, `AddSource("Semdis")`), `Semdis.Chat` log category (event ids 2001-2099).
No question text, vectors, credentials, tenant ids or fingerprint values appear in default logs, metrics or activity tags, and there is no network telemetry.
`CaptureText = true` adds the (truncated) question to the outcome, an activity tag and a debug log, and nowhere else. After a hit the outcome also carries the matched cached question. Estimate savings from the
`WouldHit*` outcomes plus `semdis.chat.tokens{outcome=would_hit}`; once you serve, `semdis.chat.saved.tokens` counts them.

**Pipeline order.** `UseOpenTelemetry`, then `UseSemdis`, then logging, then the provider. Put it after middleware that changes messages or options and before function
invocation (tool calls bypass). Do not stack it with `UseDistributedCache`. In durable or agent frameworks, keep it inside an activity or LLM-call step, never in
replayed orchestrator code; agent threads carry a conversation id or history today, so they bypass. Observe writes real entries, tagged `semdis:observe`; consider a dedicated cache name.

### Serve mode

> **Before you enable Serve.** A served answer goes to a user without the provider. Check these first:
>
> - The authorization scope must separate every audience that may get a different answer. Per-user data needs a per-user
>   authorization scope, or those requests must bypass.
> - Answers are cached per question text. Do not serve personal or stateful questions ("what is my balance?").
> - Register a hit verifier, and set `ServeSimilarityThreshold` above the cache's own threshold, which was tuned for Observe.
> - Retrieved context inside the user message makes different questions match. Put it in a system message, or mark the question with
>   `UseQuestionSelector` ([how](https://github.com/redd34/Semdis/blob/main/docs/components/chat-middleware/README.md#context-in-the-user-message-select-the-question)).
> - A refusal that finishes with `Stop` is cached like any other answer.
> - Questions longer than the embedding model's input window can collide: the model cuts them, so their vectors can match.

Set `Mode = Serve` on one cache (opt in; Observe stays the default) to return the cached answer on a hit **without calling the provider**. A miss, an
ineligible request, a timeout or any cache failure calls the provider exactly once and admits the answer like Observe (tag `semdis:serve`). Entries written
in Observe are served after you switch.

- **One budget.** The probe runs before the provider (`ConcurrentProbe` is ignored), on the thread pool, and is awaited for at most `TotalPreProviderBudget`
  (400 ms) counted from the start of the request. That is the most a cache problem can delay the provider call, even when a store, embedder or scope
  resolver blocks its thread. A probe that finishes after the budget is not used. Storing a fresh answer after the provider adds at most `Timeouts.Admission` (100 ms).
  A custom `IChatReplayFactory` runs on your thread, and if it fails, its time before the provider fallback is not covered by the budget.
- **Stricter bar for semantic hits.** `ServeSimilarityThreshold` (off by default) serves a semantic hit only at or above that similarity.
  Below it the provider is called once and the outcome is `HitRejected` (`below_serve_threshold`). Exact hits are not affected. It cannot be set below
  the cache's own threshold when the middleware can read that threshold (a cache with engine access).
- **Limit on the age.** `MaxServedAge` (off by default) refuses a hit stored longer ago than that. The provider is called once, its answer is stored, and the
  outcome is `HitRejected` (`too_old`).
- **Optional hit verifier.** `UseHitVerifier(...)` registers an `IChatHitVerifier` (or derive from `ChatHitVerifierBase`) that checks every hit before it
  is served, within `Timeouts.Verifier` (100 ms) and the same budget. Reject, exception and timeout all fail closed: the provider is called and the outcome
  is `HitRejected`. `NumberAndNegationVerifier` is built in: it refuses "5 users" for "50 users" and "can I" for "can I not", without a model call.
- **More than one match.** `MaxCandidates` (1 by default) lets a request try the next closest cached question when the closest is refused, within the
  same time.
- **What is served.** One assistant message with the cached text and finish reason `Stop`, marked in `AdditionalProperties` with `semdis.served = true` and
  `semdis.served.match` (`exact` or `semantic`). It has no token usage, model id or response id. Streaming replays the text in chunks of
  `ReplayChunkChars` (32 by default). `IChatReplayFactory` builds served responses and can be replaced.
- **Outcomes.** `ServedExact`, `ServedSemantic` and `HitRejected` (metric tag `semdis.outcome=served` or `hit_rejected`, and `semdis.mode=serve`).
  `SemdisChatObserverBase` routes them to `OnServed` and `OnHitRejected`.

## Faster lookups in large scopes

A semantic lookup compares the question with every entry of its scope. For scopes of more than a few hundred entries, turn on the two-step index:

```csharp
services.AddSemdis(builder.Configuration.GetSection("Semdis"))
    .AddCache("faq", c => c.UseTwoStepIndex());
```

It returns the same entries with the same scores, and was about 6 to 12 times faster on real embeddings on an Apple M4 Max, and
3 to 22 times on x64 servers. It needs about a quarter more memory for the vectors, which counts against `MaxBytes`. The settings `Enabled`, `MinEntries` and
`SliceDimensions` bind from `Semdis:Caches:faq:Components:TwoStepIndex`, so you can switch it off on one server without a code change. See
[the settings](docs/components/configuration/README.md#twostepindexoptions) and [how it works](docs/extending/indexes-and-algorithms.md#the-two-step-index).

For scopes of more than about 100,000 entries there is also `UseHnswIndex()`. Its lookups hardly slow down as the scope grows, but it is approximate: it can
miss a stored match, which costs a model call, and writes are slower. See [which index to choose](docs/extending/indexes-and-algorithms.md#which-index-to-choose).

## Extending the engine

The store is built from replaceable components. Each has an allocation-free default, which you can derive from or replace:

| Component | Interface | Default |
|---|---|---|
| Vector search | `IVectorIndex`, `IVectorIndexFactory` | `FlatVectorIndex<CosineUnitScorer>` (SIMD scan); opt-in: `UseTwoStepIndex()`, `UseHnswIndex()` |
| Question normalization | `IQuestionNormalizer` | Unicode normalizer (NFC; trims and collapses white space on one line, keeps line breaks and indentation) |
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

The component interfaces are marked `[Experimental("SEMDIS001")]`: using the built-in
components needs nothing, but implementing your own reports `SEMDIS001`, so opt in with
`<NoWarn>$(NoWarn);SEMDIS001</NoWarn>`. Their documentation
states which callbacks run under the store's locks and what they must not do. The store checks what
a vector index returns, so a faulty index causes a miss, not a wrong or expired answer.

## The store directly

`InMemoryStore` is the engine underneath, for callers that manage embeddings themselves. It has two APIs
over the same engine:

- **Its own synchronous, span-based methods** (`Store`, `TryStore`, `FindExact`, `FindSimilar`, `FindCandidates`,
  `GetScopeVersion`, `Remove`, `RemoveScope`, `RemoveTenant`, `RemoveByTag`, `Compact`, plus the `Count` and
  `EstimatedBytes` properties). They allocate nothing on the hot paths; `FindCandidates` allocates the list it returns.
- **The asynchronous `ISemdisStore` contract** (`StoreAsync`, `TryStoreAsync`, `FindExactAsync`,
  `FindSimilarAsync`, `FindCandidatesAsync`, `GetScopeVersionAsync`, `RemoveAsync`, `RemoveScopeAsync`, `RemoveTenantAsync`,
  `RemoveByTagAsync`, `CompactAsync`, `GetStatsAsync`). It takes a `ReadOnlyMemory<float>` and a `CancellationToken`, and for
  this store each call completes synchronously. Use it when your code works against `ISemdisStore`, for
  example to swap in a database store later.

The synchronous version:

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

The same calls through the asynchronous contract (`ISemdisStore store = new InMemoryStore(...)`):

```csharp
await store.StoreAsync(scope, "How do I return an item?", new CachedResponse("Use the Orders page."), vector,
    new CacheEntryOptions { Tags = ["doc:42"] }, ct);

CacheLookupResult result = await store.FindExactAsync(scope, question, ct);
if (!result.IsHit)
{
    result = await store.FindSimilarAsync(scope, Embed(question), cancellationToken: ct);   // threshold: null uses the store's
}

long token = await store.GetScopeVersionAsync(scope, ct);
StoreResult stored = await store.TryStoreAsync(scope, question, answer, vector,
    new CacheEntryOptions { ExpectedScopeVersion = token }, ct);
bool removed = await store.RemoveAsync(scope, entryId, ct);   // only if the entry belongs to `scope`
StoreStats stats = await store.GetStatsAsync(ct);             // EntryCount and EstimatedBytes
```

Here `scope` is a `CacheScope`, `vector` is a `float[]` (or any `ReadOnlyMemory<float>`) and `Embed` is your
own function. The only remove on `ISemdisStore` is the scope-checked one; `InMemoryStore` also keeps a
store-wide `Remove(Guid)` as its own admin method.

## How it behaves

- **Scopes are partitions.** All scope fields must match exactly. A lookup never compares text or
  vectors across scopes, so the same question or vector in another scope always misses.
  `CacheScope.Fingerprint` is a stable identifier for a scope across processes.
- **Exact first, then semantic.** Exact matching normalizes text by default (trimmed, repeated white
  space in one-line text collapsed, line breaks and indentation of longer text kept, Unicode NFC); letter case still matters. Semantic matching returns the most similar
  live entry if its cosine similarity reaches the threshold (inclusive; scores within 1e-5 of 1 count
  as 1).
- **Thread safety.** Every member is safe to call from many threads. Lookups of one scope run side by side, but
  while a write to that scope waits for a long lookup to finish, new lookups there (exact ones too) wait behind it.
  Lookups allocate nothing for ordinary text, including curly quotes and accents.
- **Expiry and limits.** Entries can expire (default and per-entry lifetimes). When full, the store
  evicts the oldest entries first, giving recently used entries a second chance. Oversized entries are
  rejected. Expired entries are cleaned up by later writes, eviction or `Compact()` (`CompactAsync` on the
  contract). There is no background thread unless you call `AddSweeper()`, which compacts on a timer.
- **Invalidation.** Remove by entry id, by tag within a scope, or a whole scope. A scope version token
  stops late answers from bringing back invalidated data.
- **Each process owns its cache.** Nothing is shared between processes, containers or replicas.

## Build and test

Requires the .NET 10 SDK. The full quality gate (format, analyzers, tests, packages) is one command, see [CONTRIBUTING.md](https://github.com/redd34/Semdis/blob/main/CONTRIBUTING.md):

```sh
bash eng/lint.sh
```

Or step by step:

```sh
dotnet build Semdis.slnx -c Release
dotnet test --solution Semdis.slnx -c Release
dotnet format Semdis.slnx --verify-no-changes
```

Warnings are errors. The build runs the .NET analyzers, Meziantou.Analyzer, public API tracking and a
banned-API list (no blocking waits or `DateTime.Now` in library code). Tests use fixed synthetic vectors
and make no network calls. The PostgreSQL store tests start PostgreSQL with pgvector in Docker (Testcontainers), or use the
database in `SEMDIS_POSTGRES_CONNECTION`; without either they are skipped.

## Repository layout

```
Semdis.slnx
src/Semdis.Abstractions/       contracts and component interfaces
src/Semdis.InMemory/           in-memory store and default components
src/Semdis/                    cache facade, dependency injection, settings, embeddings, cache metrics
src/Semdis.Extensions.AI/      IChatClient middleware (UseSemdis), Observe and Serve modes, telemetry
src/Semdis.Storage.PostgreSql/ PostgreSQL store with pgvector
src/Semdis.Dashboard/          local dashboard for ASP.NET Core apps
src/Semdis.Testing/            conformance kit for checking a store implementation
tests/Semdis.InMemory.Tests/   store tests
tests/Semdis.Tests/            facade, DI and settings tests
tests/Semdis.Extensions.AI.Tests/  middleware tests (fakes only, no network)
tests/Semdis.Storage.PostgreSql.Tests/  PostgreSQL store tests (the kit and more; need Docker or a database)
tests/Semdis.Dashboard.Tests/  dashboard tests (in-memory test server)
tests/Semdis.Testing.Tests/    tests for the conformance kit
tests/Semdis.NoInMemory.Tests/  an app without the in-memory engine
tests/Semdis.Architecture.Tests/  rule checks for the repo (layout, docs links, public API)
samples/Semdis.Quickstart/     offline quickstart (no API key)
samples/Semdis.Sample/         runnable example with dependency injection and a chat client that answers from the cache (no API key)
samples/Semdis.DashboardSample/  web app with made-up traffic that shows the dashboard
benchmarks/Semdis.Benchmarks/  BenchmarkDotNet lookups (not run in CI)
docs/                          documentation (start at docs/README.md)
site/                          the project page, https://redd34.github.io/Semdis/
eng/                           lint and package check scripts (eng/lint.sh)
```

## License

MIT. See [LICENSE](https://github.com/redd34/Semdis/blob/main/LICENSE).
