using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

namespace Semdis.Testing.Tests;

/// <summary>Deliberately broken: puts every scope into one shared partition, so entries leak between tenants.</summary>
public class ScopeIgnoringStore(ISemdisStore inner) : DelegatingStore(inner)
{
    // A null scope still throws ArgumentNullException, so this store breaks only scope isolation and not the null checks.
    private static CacheScope Shared(CacheScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return new()
        {
            TenantId = "shared",
            AuthorizationScope = "shared",
            KnowledgeRevision = "shared",
            RequestContext = "shared",
            EmbeddingModel = "shared",
            EmbeddingDimensions = scope.EmbeddingDimensions,
        };
    }

    public override CacheEntry Store(CacheScope scope, string question, CachedResponse response, ReadOnlySpan<float> embedding, CacheEntryOptions? options = null)
        => base.Store(Shared(scope), question, response, embedding, options);

    public override StoreResult TryStore(CacheScope scope, string question, CachedResponse response, ReadOnlySpan<float> embedding, CacheEntryOptions? options = null)
        => base.TryStore(Shared(scope), question, response, embedding, options);

    public override CacheLookupResult FindExact(CacheScope scope, string question) => base.FindExact(Shared(scope), question);

    public override CacheLookupResult FindSimilar(CacheScope scope, ReadOnlySpan<float> embedding) => base.FindSimilar(Shared(scope), embedding);

    public override CacheLookupResult FindSimilar(CacheScope scope, ReadOnlySpan<float> embedding, float threshold) => base.FindSimilar(Shared(scope), embedding, threshold);

    public override long GetScopeVersion(CacheScope scope) => base.GetScopeVersion(Shared(scope));

    public override bool Remove(CacheScope scope, Guid entryId) => base.Remove(Shared(scope), entryId);

    public override int RemoveScope(CacheScope scope) => base.RemoveScope(Shared(scope));

    public override int RemoveByTag(CacheScope scope, string tag) => base.RemoveByTag(Shared(scope), tag);
}
