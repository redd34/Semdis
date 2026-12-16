# Semdis

**Sem**antic **Di**ctionary **S**erver: a semantic cache for .NET. It answers repeated questions from
cache, first by matching the question text, then by the similarity of question embeddings, strictly
inside an explicit scope (tenant, permissions, knowledge revision, request context, embedding model).

> **Status:** early development. Not yet published to NuGet. The in-memory store is complete; the
> `IChatClient` middleware and database providers are next.

## Packages

| Package | What it contains | Depends on |
|---|---|---|
| `Semdis.Abstractions` | Interfaces and contracts: `ISemdisCache`, `ISemdisStore`, scopes, entries, results, and the component interfaces for extending the engine | nothing |
| `Semdis.InMemory` | The in-memory store (`InMemoryStore`) and its default components | Abstractions, System.Numerics.Tensors |
| `Semdis` | The easy-to-use cache (`SemdisCache`), dependency injection (`AddSemdis`), settings and embedding support | Abstractions, InMemory, Microsoft.Extensions.AI.Abstractions, Microsoft.Extensions.Options |

Most apps reference `Semdis`. Store providers (pgvector, Cosmos DB, MongoDB) will reference only
`Semdis.Abstractions`.

## Quick start

Register an embedding generator (any `IEmbeddingGenerator<string, Embedding<float>>` from
Microsoft.Extensions.AI), then add one or more named caches:

```csharp
builder.Services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(myEmbeddingGenerator);

builder.Services.AddSemdis(builder.Configuration.GetSection("Semdis"))
    .ConfigureDefaults(o => o.TimeToLive = TimeSpan.FromHours(6))
    .AddCache("faq", c => c.Configure(o => o.SimilarityThreshold = 0.9f));
```

Use it through a scope handle. The handle embeds for you, only after an exact match misses:

```csharp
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
ISemdisCache cache = SemdisCache.Create(myEmbeddingGenerator, threshold: 0.9f);
```

The scope handle also has `GetAsync`, `SetAsync`, `RemoveAsync`, `RemoveByTagAsync` and
`InvalidateScopeAsync`. There is no default tenant and no default threshold: both are always explicit.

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

## Extending the engine

The store is built from replaceable components. Each has a sealed, allocation-free default:

| Component | Interface | Default |
|---|---|---|
| Vector search | `IVectorIndex`, `IVectorIndexFactory` | `FlatVectorIndex<CosineUnitScorer>` (SIMD scan) |
| Question normalization | `IQuestionNormalizer` | Unicode normalizer (trim, collapse white space, NFC) |
| Eviction | `IEvictionPolicy` | `ClockEvictionPolicy` (second-chance CLOCK) |
| Size accounting | `ISizeEstimator` | `DefaultSizeEstimator` |
| Match veto | `IMatchGuard` | none |

```csharp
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
tests/Semdis.InMemory.Tests/   store tests
tests/Semdis.Tests/            facade, DI and settings tests
samples/Semdis.Sample/         runnable example
```

## License

MIT. See [LICENSE](LICENSE).
