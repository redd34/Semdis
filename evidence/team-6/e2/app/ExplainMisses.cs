using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Globalization;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.Abstractions.Stores;

// Says why a semantic lookup missed, using only the public store contract. No question, answer or scope value is recorded.
public sealed class ExplainMissesStore(ISemdisStore inner, string cacheName) : ISemdisStore
{
    public const string Instrument = "semdis.cache.misses";
    private const int MaxTrackedScopes = 10_000;
    private const float AnySimilarity = 0.000001f; // the smallest threshold a store accepts
    private static readonly Meter s_meter = new("Semdis");
    private static readonly Counter<long> s_misses = s_meter.CreateCounter<long>(Instrument, "{lookup}", "Semantic misses, by reason.");
    private readonly ConcurrentDictionary<string, byte> _written = new(StringComparer.Ordinal);

    public float SimilarityThreshold => inner.SimilarityThreshold;

    public async ValueTask<CacheLookupResult> FindSimilarAsync(CacheScope scope, ReadOnlyMemory<float> embedding, float? threshold = null, CancellationToken cancellationToken = default)
    {
        CacheLookupResult result = await inner.FindSimilarAsync(scope, embedding, threshold, cancellationToken);
        if (result.IsHit)
        {
            return result;
        }

        if (!_written.ContainsKey(scope.Fingerprint))
        {
            Count("empty_scope", null);
            return result;
        }

        // The second search: only on a miss, and only to find out how close the best entry was.
        CacheLookupResult best = await inner.FindSimilarAsync(scope, embedding, AnySimilarity, cancellationToken);
        if (best.IsHit)
        {
            Count("below_threshold", Band(best.Similarity));
        }
        else
        {
            Count("not_found", null); // expired, evicted, removed, vetoed by a match guard, or nothing alike at all
        }

        return result;
    }

    // Bands are 0.02 wide, named by their lower edge, so "how many would hit at 0.84" is the sum of the bands from 0.84 up.
    public static string Band(float similarity)
    {
        if (similarity < 0.70f)
        {
            return "under 0.70";
        }

        double low = Math.Floor(((double)similarity * 50) + 1e-4) / 50;
        return low.ToString("0.00", CultureInfo.InvariantCulture) + " and up";
    }

    private void Count(string reason, string? band)
    {
        var tags = new System.Diagnostics.TagList { { "semdis.cache.name", cacheName }, { "semdis.reason", reason } };
        if (band is not null)
        {
            tags.Add("semdis.similarity.band", band);
        }

        s_misses.Add(1, tags);
    }

    private void Remember(CacheScope scope)
    {
        if (_written.Count < MaxTrackedScopes)
        {
            _written.TryAdd(scope.Fingerprint, 0);
        }
    }

    public async ValueTask<StoreResult> TryStoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
    {
        StoreResult result = await inner.TryStoreAsync(scope, question, response, embedding, options, cancellationToken);
        if (result.Entry is not null)
        {
            Remember(scope);
        }

        return result;
    }

    public async ValueTask<CacheEntry> StoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
    {
        CacheEntry entry = await inner.StoreAsync(scope, question, response, embedding, options, cancellationToken);
        Remember(scope);
        return entry;
    }

    public ValueTask<StoreStats> GetStatsAsync(CancellationToken ct = default) => inner.GetStatsAsync(ct);
    public ValueTask<CacheLookupResult> FindExactAsync(CacheScope scope, string question, CancellationToken ct = default) => inner.FindExactAsync(scope, question, ct);
    public ValueTask<long> GetScopeVersionAsync(CacheScope scope, CancellationToken ct = default) => inner.GetScopeVersionAsync(scope, ct);
    public ValueTask<bool> RemoveAsync(CacheScope scope, Guid entryId, CancellationToken ct = default) => inner.RemoveAsync(scope, entryId, ct);
    public ValueTask<int> RemoveScopeAsync(CacheScope scope, CancellationToken ct = default) => inner.RemoveScopeAsync(scope, ct);
    public ValueTask<int> RemoveByTagAsync(CacheScope scope, string tag, CancellationToken ct = default) => inner.RemoveByTagAsync(scope, tag, ct);
    public ValueTask<int> CompactAsync(CancellationToken ct = default) => inner.CompactAsync(ct);
}

public sealed class ExplainMissesDecorator : ISemdisStoreDecorator
{
    public ISemdisStore Decorate(StoreCreationContext context, StoreCapabilities capabilities, ISemdisStore store) => new ExplainMissesStore(store, context.CacheName);
}
