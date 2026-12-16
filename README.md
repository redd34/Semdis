# InMemorySemanticCache

An in-memory semantic cache for .NET. It stores answers to questions and finds them again by
exact question text or by the cosine similarity of question embeddings, strictly inside an
explicit cache scope.

> **Status:** early development (in-memory engine). Not yet published to NuGet.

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

## Expiry, limits and invalidation

```csharp
var cache = new SemanticCache(new SemanticCacheOptions
{
    SimilarityThreshold = 0.9f,
    TimeToLive = TimeSpan.FromHours(24),   // default lifetime; per-entry override available
    MaxEntries = 10_000,                   // across all scopes
    MaxBytes = 64 * 1024 * 1024,           // estimated bytes, including indexes
});

// Store with a tag and its own lifetime.
cache.Store(scope, question, answer, vector,
    new CacheEntryOptions { Tags = ["doc:42"], TimeToLive = TimeSpan.FromMinutes(30) });

// Invalidate.
cache.Remove(entry.Id);                 // one entry
cache.RemoveByTag(scope, "doc:42");     // entries derived from one document, in one scope
cache.RemoveScope(scope);               // everything in one scope

// Protect against late answers: read a token before a slow model call.
long token = cache.GetScopeVersion(scope);
string fresh = await CallModelAsync(question);
StoreResult result = cache.TryStore(scope, question, new CachedResponse(fresh), vector,
    new CacheEntryOptions { ExpectedScopeVersion = token });
// result.Status == StoreStatus.RejectedStaleScope if the scope was invalidated meanwhile.
```

- **Thread safety.** Every member is safe to call from many threads. Lookups don't wait for each
  other and allocate nothing (except for rare decomposed Unicode input, which needs a small buffer).
- **Expiry.** Expired entries are never returned. They are removed physically by later writes,
  when the cache needs room, or by `Compact()`. There is no background thread.
- **Limits.** When full, the cache evicts the oldest entries first, giving entries that were hit
  recently a second chance. Entries larger than `MaxEntryBytes` (or `MaxBytes`) are rejected.
  Under concurrent writes the limits can be exceeded briefly by the entries in flight.
- **Each process owns its cache.** Nothing is shared between processes, containers or replicas.
  `CacheScope.Fingerprint` is a stable identifier for a scope across processes.

## How matching works

- **Scopes are partitions.** A `CacheScope` is made of the tenant, authorization boundary,
  knowledge revision, request context, embedding model and embedding dimensions. All six must
  match exactly (ordinal, case-sensitive). A lookup never compares text or vectors across
  scopes, so the same question or vector in another scope is always a miss.
- **Exact first.** `FindExact` is a dictionary lookup on the question text inside the scope. By
  default the text is normalized first (trimmed, repeated white space collapsed, Unicode NFC), so
  `"How do I return an item? "` matches `"How do I return an item?"`; letter case still matters.
  Set `ExactMatch` to `NormalizedIgnoreCase` or `Ordinal` to change this.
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
- **No allocations on lookup.** Both lookups are allocation-free for ordinary text, including
  curly quotes and accents, and tests enforce it.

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
