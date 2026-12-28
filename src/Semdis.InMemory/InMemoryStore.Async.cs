using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

namespace Semdis.InMemory;

// The ISemdisStore members are thin adapters over the synchronous methods of the same name: each one checks its cancellation token,
// calls the synchronous method and returns an already completed ValueTask, so it allocates nothing more than the synchronous call.
// Argument errors and cancellation are thrown before anything changes. No engine logic lives in this file.
public partial class InMemoryStore
{
    /// <inheritdoc/>
    /// <remarks>Completes synchronously with <see cref="Count"/> and <see cref="EstimatedBytes"/>.</remarks>
    public ValueTask<StoreStats> GetStatsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new(new StoreStats(Count, EstimatedBytes));
    }

    /// <inheritdoc/>
    /// <remarks>Completes synchronously; see <see cref="Store"/>.</remarks>
    public ValueTask<CacheEntry> StoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new(Store(scope, question, response, embedding.Span, options));
    }

    /// <inheritdoc/>
    /// <remarks>Completes synchronously; see <see cref="TryStore"/>.</remarks>
    public ValueTask<StoreResult> TryStoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new(TryStore(scope, question, response, embedding.Span, options));
    }

    /// <inheritdoc/>
    /// <remarks>Completes synchronously; see <see cref="FindExact"/>.</remarks>
    public ValueTask<CacheLookupResult> FindExactAsync(CacheScope scope, string question, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new(FindExact(scope, question));
    }

    /// <inheritdoc/>
    /// <remarks>Completes synchronously; see <see cref="FindSimilar(CacheScope, ReadOnlySpan{float}, float)"/>.</remarks>
    public ValueTask<CacheLookupResult> FindSimilarAsync(CacheScope scope, ReadOnlyMemory<float> embedding, float? threshold = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new(threshold is { } value ? FindSimilar(scope, embedding.Span, value) : FindSimilar(scope, embedding.Span));
    }

    /// <inheritdoc/>
    /// <remarks>Completes synchronously; see <see cref="FindCandidates"/>.</remarks>
    public ValueTask<IReadOnlyList<CacheLookupResult>> FindCandidatesAsync(CacheScope scope, ReadOnlyMemory<float> embedding, int count, float? threshold = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new(FindCandidates(scope, embedding.Span, count, threshold ?? SimilarityThreshold));
    }

    /// <inheritdoc/>
    /// <remarks>Completes synchronously; see <see cref="GetScopeVersion"/>.</remarks>
    public ValueTask<long> GetScopeVersionAsync(CacheScope scope, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new(GetScopeVersion(scope));
    }

    /// <inheritdoc/>
    /// <remarks>Completes synchronously; see <see cref="Remove(CacheScope, Guid)"/>.</remarks>
    public ValueTask<bool> RemoveAsync(CacheScope scope, Guid entryId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new(Remove(scope, entryId));
    }

    /// <inheritdoc/>
    /// <remarks>Completes synchronously; see <see cref="RemoveScope"/>.</remarks>
    public ValueTask<int> RemoveScopeAsync(CacheScope scope, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new(RemoveScope(scope));
    }

    /// <inheritdoc/>
    /// <remarks>Completes synchronously; see <see cref="RemoveTenant"/>.</remarks>
    public ValueTask<int> RemoveTenantAsync(string tenantId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new(RemoveTenant(tenantId));
    }

    /// <inheritdoc/>
    /// <remarks>Completes synchronously; see <see cref="RemoveByTag"/>.</remarks>
    public ValueTask<int> RemoveByTagAsync(CacheScope scope, string tag, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new(RemoveByTag(scope, tag));
    }

    /// <inheritdoc/>
    /// <remarks>Completes synchronously; see <see cref="Compact"/>.</remarks>
    public ValueTask<int> CompactAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new(Compact());
    }
}
