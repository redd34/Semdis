using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

namespace Semdis.Testing.Tests;

/// <summary>A store that forwards every call to an inner store. The broken test stores override one behaviour at a time.</summary>
public class DelegatingStore(ISemdisStore inner) : ISemdisStore
{
    protected ISemdisStore Inner { get; } = inner;

    public virtual float SimilarityThreshold => Inner.SimilarityThreshold;

    public virtual ValueTask<StoreStats> GetStatsAsync(CancellationToken cancellationToken = default) => Inner.GetStatsAsync(cancellationToken);

    public virtual ValueTask<CacheEntry> StoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
        => Inner.StoreAsync(scope, question, response, embedding, options, cancellationToken);

    public virtual ValueTask<StoreResult> TryStoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
        => Inner.TryStoreAsync(scope, question, response, embedding, options, cancellationToken);

    public virtual ValueTask<CacheLookupResult> FindExactAsync(CacheScope scope, string question, CancellationToken cancellationToken = default) => Inner.FindExactAsync(scope, question, cancellationToken);

    public virtual ValueTask<CacheLookupResult> FindSimilarAsync(CacheScope scope, ReadOnlyMemory<float> embedding, float? threshold = null, CancellationToken cancellationToken = default)
        => Inner.FindSimilarAsync(scope, embedding, threshold, cancellationToken);

    public virtual ValueTask<long> GetScopeVersionAsync(CacheScope scope, CancellationToken cancellationToken = default) => Inner.GetScopeVersionAsync(scope, cancellationToken);

    public virtual ValueTask<bool> RemoveAsync(CacheScope scope, Guid entryId, CancellationToken cancellationToken = default) => Inner.RemoveAsync(scope, entryId, cancellationToken);

    public virtual ValueTask<int> RemoveScopeAsync(CacheScope scope, CancellationToken cancellationToken = default) => Inner.RemoveScopeAsync(scope, cancellationToken);

    public virtual ValueTask<int> RemoveTenantAsync(string tenantId, CancellationToken cancellationToken = default) => Inner.RemoveTenantAsync(tenantId, cancellationToken);

    public virtual ValueTask<int> RemoveByTagAsync(CacheScope scope, string tag, CancellationToken cancellationToken = default) => Inner.RemoveByTagAsync(scope, tag, cancellationToken);

    public virtual ValueTask<int> CompactAsync(CancellationToken cancellationToken = default) => Inner.CompactAsync(cancellationToken);
}
