using System.Numerics.Tensors;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Embeddings;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Matching;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.Abstractions.Stores;

namespace KitGaps;

/// <summary>One-line mistakes a real provider author can make. None = the repo's reference store, unchanged.</summary>
public enum Bug { None, ForgetsToNormalize, UpsertKeepsOldTags, UpsertKeepsOldExpiry, ExpiryFilteredAfterTop1 }

/// <summary>
/// A store shaped like a database provider, built only on the public API of <c>Semdis.Abstractions</c>. Two "tables" keyed by
/// <see cref="CacheScope.Fingerprint"/> hold the rows and the per-scope version counters, and one lock stands in for a database
/// transaction. Every method yields first, as a network call would, so nothing completes synchronously.
/// </summary>
/// <param name="settings">The cache settings.</param>
/// <param name="time">The clock that decides expiry.</param>
public class SampleStore(StoreSettings settings, TimeProvider time, Bug bug = Bug.None) : ISemdisStore
{
    // Semantic scores this close to 1 are reported as exactly 1, as CacheLookupResult.Similarity promises.
    private const float RoundsToOne = 1f - 1e-5f;

    private readonly Lock _transaction = new();
    private readonly IQuestionNormalizer _normalizer = new QuestionNormalizerFactory().Create(settings.ExactMatch);

    // entries: scope fingerprint -> storage key -> row, as a unique index on (scope, key) compared with plain equality.
    private readonly Dictionary<string, Dictionary<string, Row>> _entries = new(StringComparer.Ordinal);

    // scope_versions: scope fingerprint -> counter. A counter is never deleted, so a scope's version never goes backwards.
    private readonly Dictionary<string, long> _versions = new(StringComparer.Ordinal);

    /// <inheritdoc/>
    public float SimilarityThreshold => settings.SimilarityThreshold;

    /// <inheritdoc/>
    public async ValueTask<StoreStats> GetStatsAsync(CancellationToken cancellationToken = default)
    {
        await RoundTripAsync(cancellationToken).ConfigureAwait(false);
        lock (_transaction)
        {
            return new StoreStats(_entries.Values.Sum(rows => rows.Count), EstimatedBytes: 0);
        }
    }

    /// <inheritdoc/>
    public async ValueTask<CacheEntry> StoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
    {
        if (options?.ExpectedScopeVersion is not null)
        {
            throw new ArgumentException("StoreAsync cannot report a stale scope; pass ExpectedScopeVersion to TryStoreAsync.", nameof(options));
        }

        // Without a version token and without size limits, nothing rejects the entry.
        return (await TryStoreAsync(scope, question, response, embedding, options, cancellationToken).ConfigureAwait(false)).Entry!;
    }

    /// <inheritdoc/>
    public async ValueTask<StoreResult> TryStoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
    {
        await RoundTripAsync(cancellationToken).ConfigureAwait(false);
        ArgumentNullException.ThrowIfNull(scope);
        string key = KeyOf(question);
        ArgumentNullException.ThrowIfNull(response);
        options?.Validate(nameof(options));
        float[] vector = EmbeddingValidator.CreateNormalizedCopy(embedding.Span, scope.EmbeddingDimensions, nameof(embedding));
        if (bug == Bug.ForgetsToNormalize)
        {
            vector = embedding.ToArray(); // the validated unit copy is thrown away: the raw vector goes into the column
        }

        DateTimeOffset now = time.GetUtcNow();
        DateTimeOffset? expiresAt = (options?.TimeToLive ?? settings.TimeToLive) is { } ttl && ttl != Timeout.InfiniteTimeSpan ? now + ttl : null;
        var entry = new CacheEntry(Guid.CreateVersion7(now), scope, question, response, options?.Tags, expiresAt); // the constructor drops duplicate tags

        lock (_transaction)
        {
            // The version check and the write are one atomic step, as they would be in one database transaction.
            if (options?.ExpectedScopeVersion is { } expected && expected != VersionOf(scope))
            {
                return StoreResult.RejectedStaleScope();
            }

            if (!_entries.TryGetValue(scope.Fingerprint, out Dictionary<string, Row>? rows))
            {
                rows = new Dictionary<string, Row>(StringComparer.Ordinal);
                _entries.Add(scope.Fingerprint, rows);
            }

            bool replaced = rows.TryGetValue(key, out Row? old);

            // SQL equivalent: a column left out of "ON CONFLICT (...) DO UPDATE SET ...".
            if (replaced && bug == Bug.UpsertKeepsOldTags)
            {
                entry = new CacheEntry(entry.Id, scope, question, response, old!.Entry.Tags.ToArray(), entry.ExpiresAt);
            }

            if (replaced && bug == Bug.UpsertKeepsOldExpiry)
            {
                entry = new CacheEntry(entry.Id, scope, question, response, entry.Tags.ToArray(), old!.Entry.ExpiresAt);
            }

            rows[key] = new Row(entry, vector);
            return replaced ? StoreResult.Replaced(entry) : StoreResult.Stored(entry);
        }
    }

    /// <inheritdoc/>
    public async ValueTask<CacheLookupResult> FindExactAsync(CacheScope scope, string question, CancellationToken cancellationToken = default)
    {
        await RoundTripAsync(cancellationToken).ConfigureAwait(false);
        ArgumentNullException.ThrowIfNull(scope);
        string key = KeyOf(question);
        lock (_transaction)
        {
            return _entries.TryGetValue(scope.Fingerprint, out Dictionary<string, Row>? rows) && rows.TryGetValue(key, out Row? row) && IsLive(row)
                ? CacheLookupResult.ExactHit(row.Entry)
                : CacheLookupResult.Miss;
        }
    }

    /// <inheritdoc/>
    public async ValueTask<CacheLookupResult> FindSimilarAsync(CacheScope scope, ReadOnlyMemory<float> embedding, float? threshold = null, CancellationToken cancellationToken = default)
    {
        await RoundTripAsync(cancellationToken).ConfigureAwait(false);
        ArgumentNullException.ThrowIfNull(scope);
        float minimum = threshold ?? SimilarityThreshold;
        if (!(minimum is > 0f and <= 1f))
        {
            throw new ArgumentOutOfRangeException(nameof(threshold), minimum, "The threshold must be greater than 0 and at most 1.");
        }

        float[] query = EmbeddingValidator.CreateNormalizedCopy(embedding.Span, scope.EmbeddingDimensions, nameof(embedding));
        lock (_transaction)
        {
            // A top-1 scan by cosine (both vectors are unit length, so the dot product is the cosine), filtered to live rows of the scope.
            Row? best = null;
            float bestScore = float.NegativeInfinity;
            foreach (Row row in _entries.GetValueOrDefault(scope.Fingerprint)?.Values ?? Enumerable.Empty<Row>())
            {
                float score = TensorPrimitives.Dot(query, row.Vector);
                score = score >= RoundsToOne ? 1f : score;
                if (score > bestScore && (bug == Bug.ExpiryFilteredAfterTop1 || IsLive(row)))
                {
                    (best, bestScore) = (row, score);
                }
            }

            // SQL equivalent: ORDER BY distance LIMIT 1 first, expiry checked on the one row afterwards.
            return best is not null && IsLive(best) && bestScore >= minimum ? CacheLookupResult.SemanticHit(best.Entry, bestScore) : CacheLookupResult.Miss;
        }
    }

    /// <inheritdoc/>
    public async ValueTask<long> GetScopeVersionAsync(CacheScope scope, CancellationToken cancellationToken = default)
    {
        await RoundTripAsync(cancellationToken).ConfigureAwait(false);
        ArgumentNullException.ThrowIfNull(scope);
        lock (_transaction)
        {
            return VersionOf(scope);
        }
    }

    /// <inheritdoc/>
    public async ValueTask<bool> RemoveAsync(CacheScope scope, Guid entryId, CancellationToken cancellationToken = default)
    {
        await RoundTripAsync(cancellationToken).ConfigureAwait(false);
        ArgumentNullException.ThrowIfNull(scope);
        lock (_transaction)
        {
            // DELETE ... WHERE scope = @scope AND id = @id: an id from another scope matches nothing and moves no version.
            string? key = _entries.GetValueOrDefault(scope.Fingerprint)?.FirstOrDefault(pair => pair.Value.Entry.Id == entryId).Key;
            if (key is null)
            {
                return false;
            }

            _entries[scope.Fingerprint].Remove(key);
            BumpVersion(scope);
            return true;
        }
    }

    /// <inheritdoc/>
    public async ValueTask<int> RemoveScopeAsync(CacheScope scope, CancellationToken cancellationToken = default)
    {
        await RoundTripAsync(cancellationToken).ConfigureAwait(false);
        ArgumentNullException.ThrowIfNull(scope);
        lock (_transaction)
        {
            int removed = _entries.Remove(scope.Fingerprint, out Dictionary<string, Row>? rows) ? rows.Count : 0;
            BumpVersion(scope);
            return removed;
        }
    }

    /// <inheritdoc/>
    public async ValueTask<int> RemoveByTagAsync(CacheScope scope, string tag, CancellationToken cancellationToken = default)
    {
        await RoundTripAsync(cancellationToken).ConfigureAwait(false);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentException.ThrowIfNullOrEmpty(tag);
        lock (_transaction)
        {
            int removed = RemoveWhere(_entries.GetValueOrDefault(scope.Fingerprint), row => row.Entry.Tags.Contains(tag, StringComparer.Ordinal));

            // Bump even when nothing matched: a late write may still carry the tag.
            BumpVersion(scope);
            return removed;
        }
    }

    /// <inheritdoc/>
    public async ValueTask<int> CompactAsync(CancellationToken cancellationToken = default)
    {
        await RoundTripAsync(cancellationToken).ConfigureAwait(false);
        lock (_transaction)
        {
            return _entries.Values.Sum(rows => RemoveWhere(rows, row => !IsLive(row)));
        }
    }

    // Stands in for the network: the call always completes asynchronously, and a cancelled token stops it before anything changes.
    private static async Task RoundTripAsync(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
    }

    private static int RemoveWhere(Dictionary<string, Row>? rows, Func<Row, bool> match)
    {
        if (rows is null)
        {
            return 0;
        }

        string[] keys = [.. rows.Where(pair => match(pair.Value)).Select(pair => pair.Key)];
        foreach (string key in keys)
        {
            rows.Remove(key);
        }

        return keys.Length;
    }

    private string KeyOf(string question)
    {
        ArgumentException.ThrowIfNullOrEmpty(question);
        string key = _normalizer.GetStorageKey(question);
        return key.Length > 0 ? key : throw new ArgumentException("The question is only white space.", nameof(question));
    }

    // Expiry is decided on read from the stored expires_at and the injected clock; CompactAsync deletes what has expired.
    private bool IsLive(Row row) => row.Entry.ExpiresAt is not { } expiresAt || time.GetUtcNow() < expiresAt;

    private long VersionOf(CacheScope scope) => _versions.GetValueOrDefault(scope.Fingerprint);

    private void BumpVersion(CacheScope scope) => _versions[scope.Fingerprint] = VersionOf(scope) + 1;

    // One row of the entries table: the entry as it is returned, and its unit-length vector (the vector column).
    private sealed record Row(CacheEntry Entry, float[] Vector);
}
