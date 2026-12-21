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

    public virtual int Count => Inner.Count;

    public virtual long EstimatedBytes => Inner.EstimatedBytes;

    public virtual CacheEntry Store(CacheScope scope, string question, CachedResponse response, ReadOnlySpan<float> embedding, CacheEntryOptions? options = null)
        => Inner.Store(scope, question, response, embedding, options);

    public virtual StoreResult TryStore(CacheScope scope, string question, CachedResponse response, ReadOnlySpan<float> embedding, CacheEntryOptions? options = null)
        => Inner.TryStore(scope, question, response, embedding, options);

    public virtual CacheLookupResult FindExact(CacheScope scope, string question) => Inner.FindExact(scope, question);

    public virtual CacheLookupResult FindSimilar(CacheScope scope, ReadOnlySpan<float> embedding) => Inner.FindSimilar(scope, embedding);

    public virtual CacheLookupResult FindSimilar(CacheScope scope, ReadOnlySpan<float> embedding, float threshold) => Inner.FindSimilar(scope, embedding, threshold);

    public virtual long GetScopeVersion(CacheScope scope) => Inner.GetScopeVersion(scope);

    public virtual bool Remove(Guid entryId) => Inner.Remove(entryId);

    public virtual bool Remove(CacheScope scope, Guid entryId) => Inner.Remove(scope, entryId);

    public virtual int RemoveScope(CacheScope scope) => Inner.RemoveScope(scope);

    public virtual int RemoveByTag(CacheScope scope, string tag) => Inner.RemoveByTag(scope, tag);

    public virtual int Compact() => Inner.Compact();
}
