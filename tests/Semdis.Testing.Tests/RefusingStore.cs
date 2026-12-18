using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

namespace Semdis.Testing.Tests;

/// <summary>An honest limited store: it supports neither tags nor a per-entry time to live, and says so by throwing instead of ignoring them.</summary>
public class RefusingStore(ISemdisStore inner) : DelegatingStore(inner)
{
    private static void Refuse(CacheEntryOptions? options)
    {
        if (options?.Tags is { Count: > 0 } || options?.TimeToLive is not null)
        {
            throw new NotSupportedException("This store supports neither tags nor a per-entry time to live.");
        }
    }

    public override CacheEntry Store(CacheScope scope, string question, CachedResponse response, ReadOnlySpan<float> embedding, CacheEntryOptions? options = null)
    {
        Refuse(options);
        return base.Store(scope, question, response, embedding, options);
    }

    public override StoreResult TryStore(CacheScope scope, string question, CachedResponse response, ReadOnlySpan<float> embedding, CacheEntryOptions? options = null)
    {
        Refuse(options);
        return base.TryStore(scope, question, response, embedding, options);
    }

    public override int RemoveByTag(CacheScope scope, string tag) => throw new NotSupportedException("This store does not support tags.");
}
