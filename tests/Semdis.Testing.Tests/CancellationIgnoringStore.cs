using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

namespace Semdis.Testing.Tests;

/// <summary>
/// Deliberately broken: never passes the caller's token on, as a provider that forgets to hand it to its database client. With
/// <paramref name="throwAfterWork"/> it checks the token only after the work is done, so a cancelled call still changes the store.
/// </summary>
public class CancellationIgnoringStore(ISemdisStore inner, bool throwAfterWork = false) : DelegatingStore(inner)
{
    public override ValueTask<StoreStats> GetStatsAsync(CancellationToken cancellationToken = default) => After(Inner.GetStatsAsync(CancellationToken.None), cancellationToken);

    public override ValueTask<CacheEntry> StoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
        => After(Inner.StoreAsync(scope, question, response, embedding, options, CancellationToken.None), cancellationToken);

    public override ValueTask<StoreResult> TryStoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
        => After(Inner.TryStoreAsync(scope, question, response, embedding, options, CancellationToken.None), cancellationToken);

    public override ValueTask<CacheLookupResult> FindExactAsync(CacheScope scope, string question, CancellationToken cancellationToken = default)
        => After(Inner.FindExactAsync(scope, question, CancellationToken.None), cancellationToken);

    public override ValueTask<CacheLookupResult> FindSimilarAsync(CacheScope scope, ReadOnlyMemory<float> embedding, float? threshold = null, CancellationToken cancellationToken = default)
        => After(Inner.FindSimilarAsync(scope, embedding, threshold, CancellationToken.None), cancellationToken);

    public override ValueTask<long> GetScopeVersionAsync(CacheScope scope, CancellationToken cancellationToken = default) => After(Inner.GetScopeVersionAsync(scope, CancellationToken.None), cancellationToken);

    public override ValueTask<bool> RemoveAsync(CacheScope scope, Guid entryId, CancellationToken cancellationToken = default) => After(Inner.RemoveAsync(scope, entryId, CancellationToken.None), cancellationToken);

    public override ValueTask<int> RemoveScopeAsync(CacheScope scope, CancellationToken cancellationToken = default) => After(Inner.RemoveScopeAsync(scope, CancellationToken.None), cancellationToken);

    public override ValueTask<int> RemoveTenantAsync(string tenantId, CancellationToken cancellationToken = default) => After(Inner.RemoveTenantAsync(tenantId, CancellationToken.None), cancellationToken);

    public override ValueTask<int> RemoveByTagAsync(CacheScope scope, string tag, CancellationToken cancellationToken = default) => After(Inner.RemoveByTagAsync(scope, tag, CancellationToken.None), cancellationToken);

    public override ValueTask<int> CompactAsync(CancellationToken cancellationToken = default) => After(Inner.CompactAsync(CancellationToken.None), cancellationToken);

    private async ValueTask<T> After<T>(ValueTask<T> work, CancellationToken cancellationToken)
    {
        T result = await work;
        if (throwAfterWork)
        {
            cancellationToken.ThrowIfCancellationRequested();
        }

        return result;
    }
}
