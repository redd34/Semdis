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

    public override ValueTask<CacheEntry> StoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
        => base.StoreAsync(Shared(scope), question, response, embedding, options, cancellationToken);

    public override ValueTask<StoreResult> TryStoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
        => base.TryStoreAsync(Shared(scope), question, response, embedding, options, cancellationToken);

    public override ValueTask<CacheLookupResult> FindExactAsync(CacheScope scope, string question, CancellationToken cancellationToken = default) => base.FindExactAsync(Shared(scope), question, cancellationToken);

    public override ValueTask<CacheLookupResult> FindSimilarAsync(CacheScope scope, ReadOnlyMemory<float> embedding, float? threshold = null, CancellationToken cancellationToken = default)
        => base.FindSimilarAsync(Shared(scope), embedding, threshold, cancellationToken);

    public override ValueTask<long> GetScopeVersionAsync(CacheScope scope, CancellationToken cancellationToken = default) => base.GetScopeVersionAsync(Shared(scope), cancellationToken);

    public override ValueTask<bool> RemoveAsync(CacheScope scope, Guid entryId, CancellationToken cancellationToken = default) => base.RemoveAsync(Shared(scope), entryId, cancellationToken);

    public override ValueTask<int> RemoveScopeAsync(CacheScope scope, CancellationToken cancellationToken = default) => base.RemoveScopeAsync(Shared(scope), cancellationToken);

    public override ValueTask<int> RemoveByTagAsync(CacheScope scope, string tag, CancellationToken cancellationToken = default) => base.RemoveByTagAsync(Shared(scope), tag, cancellationToken);
}
