using System.Collections.Concurrent;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

namespace Semdis.Testing.Tests;

/// <summary>Deliberately broken: scores by the dot product of the raw vectors, as a store that never makes unit-length copies.</summary>
public class UnnormalizedVectorStore(ISemdisStore inner) : DelegatingStore(inner)
{
    private readonly ConcurrentDictionary<Guid, float> _lengths = new();

    public override async ValueTask<CacheEntry> StoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
    {
        CacheEntry entry = await base.StoreAsync(scope, question, response, embedding, options, cancellationToken);
        _lengths[entry.Id] = Length(embedding);
        return entry;
    }

    public override async ValueTask<CacheLookupResult> FindSimilarAsync(CacheScope scope, ReadOnlyMemory<float> embedding, float? threshold = null, CancellationToken cancellationToken = default)
    {
        // The honest call first, so bad arguments are still rejected.
        CacheLookupResult honest = await base.FindSimilarAsync(scope, embedding, threshold, cancellationToken);
        CacheLookupResult best = await base.FindSimilarAsync(scope, embedding, float.Epsilon, cancellationToken);
        if (!best.IsHit || !_lengths.TryGetValue(best.Entry.Id, out float length))
        {
            return honest;
        }

        float raw = best.Similarity * length * Length(embedding);
        return raw >= (threshold ?? SimilarityThreshold) ? CacheLookupResult.SemanticHit(best.Entry, MathF.Min(raw, 1f)) : CacheLookupResult.Miss;
    }

    private static float Length(ReadOnlyMemory<float> vector) => MathF.Sqrt(vector.ToArray().Sum(x => x * x));
}
