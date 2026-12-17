using Semdis.Abstractions.Embeddings;

namespace Semdis.Abstractions.Scoping;

/// <summary>A scope without model fields. The facade adds the embedder identity to make a <see cref="CacheScope"/>.</summary>
public sealed record SemdisScope
{
    /// <summary>Gets the tenant that owns the cached data.</summary>
    public required string TenantId { get; init; }

    /// <summary>Gets the authorization boundary.</summary>
    public required string AuthorizationScope { get; init; }

    /// <summary>Gets the knowledge revision.</summary>
    public required string KnowledgeRevision { get; init; }

    /// <summary>Gets the request context, such as the prompt or assistant version.</summary>
    public required string RequestContext { get; init; }

    /// <summary>Binds this scope to an embedder, producing the engine scope.</summary>
    /// <param name="identity">The embedder identity.</param>
    /// <returns>The engine scope.</returns>
    public CacheScope Bind(EmbedderIdentity identity) => new()
    {
        TenantId = TenantId,
        AuthorizationScope = AuthorizationScope,
        KnowledgeRevision = KnowledgeRevision,
        RequestContext = RequestContext,
        EmbeddingModel = identity.ModelId,
        EmbeddingDimensions = identity.Dimensions,
    };
}
