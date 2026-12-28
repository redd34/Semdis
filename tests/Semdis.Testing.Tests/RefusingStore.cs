using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

namespace Semdis.Testing.Tests;

/// <summary>An honest limited store: it supports neither tags nor a per-entry time to live nor the removal of a tenant, and says so by throwing instead of ignoring them.</summary>
public class RefusingStore(ISemdisStore inner) : DelegatingStore(inner)
{
    private static void Refuse(CacheEntryOptions? options)
    {
        if (options?.Tags is { Count: > 0 } || options?.TimeToLive is not null)
        {
            throw new NotSupportedException("This store supports neither tags nor a per-entry time to live.");
        }
    }

    public override ValueTask<CacheEntry> StoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
    {
        Refuse(options);
        return base.StoreAsync(scope, question, response, embedding, options, cancellationToken);
    }

    public override ValueTask<StoreResult> TryStoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
    {
        Refuse(options);
        return base.TryStoreAsync(scope, question, response, embedding, options, cancellationToken);
    }

    public override ValueTask<int> RemoveTenantAsync(string tenantId, CancellationToken cancellationToken = default) => throw new NotSupportedException("This store cannot remove a tenant.");

    public override ValueTask<int> RemoveByTagAsync(CacheScope scope, string tag, CancellationToken cancellationToken = default) => throw new NotSupportedException("This store does not support tags.");
}
