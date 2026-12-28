# Embedders

**What this is:** the guide to choosing or writing the part that turns text into a vector. Read it when you want a different embedding model or vendor, a local model, or a fake embedder for tests. The embedder is the most common thing to change, and it has the simplest seam.

## Two ways to plug in

| Route | Use it when | How |
|---|---|---|
| **A Microsoft.Extensions.AI generator** (preferred) | You already have an `IEmbeddingGenerator<string, Embedding<float>>` from a vendor library | `UseEmbeddingGenerator(instance)` or `UseEmbeddingGenerator(sp => ...)`. Semdis wraps it in `MeaiEmbedder` (`src/Semdis/Embeddings/MeaiEmbedder.cs`) |
| **Your own `IEmbedder`** | There is no generator, you need full control, or you are writing a test fake | `UseEmbedder(ctx => new MyEmbedder(...))` |

The builder methods are on `ISemdisCacheBuilder` (`src/Semdis/Interfaces/ISemdisCacheBuilder.cs`). Semdis never disposes a generator you pass in. You own its life.

## The contract

`IEmbedder` (`src/Semdis.Abstractions/Interfaces/IEmbedder.cs`):

```csharp
public interface IEmbedder
{
    EmbedderIdentity Identity { get; }
    ValueTask<ReadOnlyMemory<float>> EmbedAsync(string text, CancellationToken cancellationToken = default);

    // Has a default body that calls EmbedAsync for each text.
    ValueTask<IReadOnlyList<ReadOnlyMemory<float>>> EmbedManyAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default);
}
```

`EmbedManyAsync` is used by `SetManyAsync`, which [loads many answers](../components/hosting-and-di/README.md#loading-known-answers). Override it if your model takes many texts in one call, and return one vector for each text, in the same order. **An embedder that wraps another one should pass it on**, or the inner embedder gets one call for each text. `MeaiEmbedder` and `CircuitBreakerEmbedder` do.

`EmbedderIdentity` is `readonly record struct EmbedderIdentity(string ModelId, int Dimensions)` (`src/Semdis.Abstractions/Embeddings/EmbedderIdentity.cs`).

| Rule | Why |
|---|---|
| Return exactly `Identity.Dimensions` floats | The store rejects a vector of the wrong length. `MeaiEmbedder` throws `InvalidOperationException` when the generator disagrees with the configured size |
| Return finite numbers and not all zeros | The store throws `ArgumentException` for NaN, infinity, zero or subnormal norms |
| No need to normalize | The store keeps its own unit-length copy and divides the query by its norm |
| Make `ModelId` honest and stable | The model id and dimensions become part of every `CacheScope` (`EmbeddingModel`, `EmbeddingDimensions`). A new id means a new scope, so vectors from two models are never compared |
| Be thread-safe | One cache is shared by many threads |
| Respect the cancellation token | The chat middleware times the embedding stage (default 300 ms, and 5 s in Observe mode) |

`GetAsync` and `GetOrCreateAsync` try the exact-key lookup first and call the embedder only after it misses, so an exact hit never embeds. A miss in `GetOrCreateAsync` embeds exactly once and reuses the vector for the store. `SetAsync` and `SetManyAsync` always embed (`src/Semdis/SemdisScopedCache.cs`).

## How Semdis picks an embedder

`EmbedderResolver` (`src/Semdis/Embeddings/EmbedderResolver.cs`) applies this order, highest first:

1. `UseEmbedder(...)` on the cache builder.
2. `UseEmbeddingGenerator(instance)` or `UseEmbeddingGenerator(factory)`.
3. A generator key: `UseEmbeddingGeneratorKey(key)` on the builder, then `Embedding:GeneratorKey` in options.
4. A keyed generator in DI whose key is the cache name.
5. The unkeyed `IEmbeddingGenerator<string, Embedding<float>>` in DI.

Model id and dimensions come from `Embedding:ModelId` and `Embedding:Dimensions` in the cache options, else from the generator's metadata (`DefaultModelId`, `DefaultModelDimensions`). If both exist and disagree, startup throws. If neither exists, startup throws; the id is never guessed, because it is part of the scope. `SemdisStartupValidator` resolves every cache at host start so these mistakes fail early.

> **Note:** if your generator reports no metadata, set `Embedding:ModelId` and `Embedding:Dimensions` in configuration or with `Configure(o => ...)`.
>
> The common OpenAI (`AsIEmbeddingGenerator()`) and Ollama (`OllamaApiClient`) generators report a model id but no vector size, so `SemdisCache.Create(generator, threshold)` throws for them. Give the model's size to the adapter if both take one (`AsIEmbeddingGenerator(1536)`; the OpenAI adapter then also sends the size with each request), or set `Embedding:Dimensions`. Without dependency injection, use `SemdisCache.Create(name, b => b.Configure(o => ...).UseEmbeddingGenerator(generator))`.

## Sketch: a deterministic embedder for tests

This one hashes words into buckets. It is not semantic, but it is stable and free, which makes it good for unit tests. It compiles against the repo.

```csharp
using Semdis.Abstractions.Embeddings;
using Semdis.Abstractions.Interfaces;

public class HashingEmbedder(string modelId, int dimensions) : IEmbedder
{
    public EmbedderIdentity Identity { get; } = new(modelId, dimensions);

    public ValueTask<ReadOnlyMemory<float>> EmbedAsync(string text, CancellationToken cancellationToken = default)
    {
        var vector = new float[Identity.Dimensions];
        foreach (string word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            vector[(int)((uint)word.ToLowerInvariant().GetHashCode() % (uint)vector.Length)] += 1f;
        }

        if (vector.All(v => v == 0f))
        {
            vector[0] = 1f; // stores reject all-zero vectors
        }

        return ValueTask.FromResult<ReadOnlyMemory<float>>(vector);
    }
}

var cache = SemdisCache.Create("faq", b => b
    .Configure(o => o.SimilarityThreshold = 0.9f)
    .UseEmbedder(_ => new HashingEmbedder("hash-v1", 256)));
```

`string.GetHashCode()` changes between processes in .NET. That is fine for a one-process test. For anything persisted, use a stable hash.

With dependency injection the same call goes through `AddSemdis` and `AddCache` (`src/Semdis/DependencyInjection/SemdisServiceCollectionExtensions.cs`, `ISemdisBuilder.AddCache(name, Action<ISemdisCacheBuilder>?)`):

```csharp
services.AddSemdis(configuration)
        .AddCache("faq", c => c.UseEmbedder(_ => new HashingEmbedder("hash-v1", 256)));
```

## Changing models in a running system

Because the model id is part of the scope, switching from `model-a` to `model-b` is safe by design: new questions use new scopes, and old entries are simply never matched. They stay in memory until expiry or eviction. If you want them gone at once, invalidate the old scopes. There is no automatic re-embedding of existing entries.

## Gaps and limits today

- **Batches only for `SetManyAsync`.** Lookups and `SetAsync` embed one question at a time. A vendor that is cheaper in batches gains nothing there.
- **No embedding cache.** Repeated identical text after an exact miss is embedded again.
- **No retry or timeout policy** inside Semdis, apart from caller cancellation and the chat middleware's embedding deadline (default 300 ms, and 5 s in Observe mode, `src/Semdis.Extensions.AI/Constants/ChatConstants.cs`).
- **Dense text only.** No image or sparse embeddings. See [indexes and algorithms](indexes-and-algorithms.md) for the sparse plan.

## Related

- [Extending Semdis](README.md)
- [Indexes and algorithms](indexes-and-algorithms.md)
- [Chat policies](chat-policies.md)
- [Components: hosting and DI](../components/hosting-and-di/README.md)
- [Components: configuration](../components/configuration/README.md)
- [Code flow](../code-flow/README.md)
