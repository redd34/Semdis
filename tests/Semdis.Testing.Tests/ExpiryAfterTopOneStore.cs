using System.Collections.Concurrent;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

namespace Semdis.Testing.Tests;

/// <summary>
/// Deliberately broken: takes the closest entry first and checks its expiry afterwards, so an expired entry hides a live one.
/// </summary>
public class ExpiryAfterTopOneStore(ISemdisStore inner, TimeProvider time) : DelegatingStore(inner)
{
    private readonly ConcurrentBag<(CacheScope Scope, float[] Vector, DateTimeOffset ExpiresAt)> _expiring = [];

    public override async ValueTask<CacheEntry> StoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
    {
        CacheEntry entry = await base.StoreAsync(scope, question, response, embedding, options, cancellationToken);
        if (entry.ExpiresAt is { } expiresAt)
        {
            _expiring.Add((scope, embedding.ToArray(), expiresAt));
        }

        return entry;
    }

    public override async ValueTask<CacheLookupResult> FindSimilarAsync(CacheScope scope, ReadOnlyMemory<float> embedding, float? threshold = null, CancellationToken cancellationToken = default)
    {
        CacheLookupResult found = await base.FindSimilarAsync(scope, embedding, threshold, cancellationToken);
        float[] query = embedding.ToArray();
        bool hidden = found.IsHit && _expiring.Any(e => e.Scope == scope && e.ExpiresAt <= time.GetUtcNow() && e.Vector.Zip(query, (a, b) => a * b).Sum() > found.Similarity);
        return hidden ? CacheLookupResult.Miss : found;
    }
}
