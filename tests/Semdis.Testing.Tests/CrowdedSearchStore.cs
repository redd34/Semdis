using System.Collections.Concurrent;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

namespace Semdis.Testing.Tests;

/// <summary>
/// Deliberately broken: searches the closest entries of every scope first and filters by scope afterwards, so other scopes can
/// take every candidate place.
/// </summary>
public class CrowdedSearchStore(ISemdisStore inner) : DelegatingStore(inner)
{
    private const int Candidates = 100;

    private readonly ConcurrentBag<(CacheScope Scope, float[] Vector)> _stored = [];

    public override async ValueTask<CacheEntry> StoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
    {
        CacheEntry entry = await base.StoreAsync(scope, question, response, embedding, options, cancellationToken);
        _stored.Add((scope, embedding.ToArray()));
        return entry;
    }

    public override async ValueTask<CacheLookupResult> FindSimilarAsync(CacheScope scope, ReadOnlyMemory<float> embedding, float? threshold = null, CancellationToken cancellationToken = default)
    {
        CacheLookupResult found = await base.FindSimilarAsync(scope, embedding, threshold, cancellationToken);
        float[] query = embedding.ToArray();
        bool crowded = found.IsHit && _stored.Count(e => e.Scope != scope && e.Vector.Zip(query, (a, b) => a * b).Sum() >= found.Similarity) >= Candidates;
        return crowded ? CacheLookupResult.Miss : found;
    }
}
