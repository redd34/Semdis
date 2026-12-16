# InMemorySemanticCache

An in-memory semantic cache for .NET. It stores answers to questions and finds them again by
exact question text or by the cosine similarity of question embeddings, strictly inside an
explicit cache scope.

> **Status:** early development (cache core only). Not yet published to NuGet. The cache is not
> thread-safe yet; synchronize access if you share an instance across threads.

## Quick look

```csharp
using InMemorySemanticCache;

var cache = new SemanticCache(new SemanticCacheOptions { SimilarityThreshold = 0.9f });

var scope = new CacheScope
{
    TenantId = "contoso",
    AuthorizationScope = "role:customer",
    KnowledgeRevision = "kb-2026-12-01",
    RequestContext = "faq-assistant:v1",
    EmbeddingModel = "text-embedding-3-small",
    EmbeddingDimensions = 1536,
};

cache.Store(scope, "How do I return an item?", new CachedResponse("Use the Orders page."), questionVector);

CacheLookupResult result = cache.FindExact(scope, question);      // no embedding needed
if (!result.IsHit)
{
    result = cache.FindSimilar(scope, Embed(question));           // embed only after an exact miss
}

if (result.IsHit)
{
    Console.WriteLine($"{result.MatchKind} {result.Similarity:F3}: {result.Entry.Response.Text}");
}
```

You supply the embeddings from any model. The library does not call an embedding service.

## How matching works

- **Scopes are partitions.** A `CacheScope` is made of the tenant, authorization boundary,
  knowledge revision, request context, embedding model and embedding dimensions. All six must
  match exactly (ordinal, case-sensitive). A lookup never compares text or vectors across
  scopes, so the same question or vector in another scope is always a miss.
- **Exact first.** `FindExact` is a dictionary lookup on the question text inside the scope.
- **Then semantic.** `FindSimilar` compares the query with every entry in the scope. Stored
  vectors are unit length, so each comparison is one SIMD dot product
  (`System.Numerics.Tensors.TensorPrimitives`). The highest score wins if it is at least
  `SimilarityThreshold` (inclusive). Scores within 1e-5 of 1 count as exactly 1, so identical
  vectors always match.
- **Strict input checks.** Vectors with the wrong number of dimensions, NaN, infinity, a zero
  magnitude, or a magnitude too small or too large for single precision are rejected with an
  `ArgumentException`.
- **Immutable storage.** The cache keeps its own normalized copy of each vector and exposes
  stored data read-only. Storing the same question again in the same scope replaces the entry
  and assigns a new ID.
- **No allocations on lookup.** Both lookups are allocation-free, and a test enforces it.

## Build and test

Requires the .NET 10 SDK.

```sh
dotnet restore
dotnet build -c Release
dotnet test -c Release
```

Tests use fixed synthetic vectors and make no network calls.

## Repository layout

```
InMemorySemanticCache.slnx
src/InMemorySemanticCache/          library
tests/InMemorySemanticCache.Tests/  xUnit v3 tests
```

## License

MIT. See [LICENSE](LICENSE).
