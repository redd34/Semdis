namespace Semdis;

/// <summary>A resolver that returns one fixed scope. For single-tenant apps that opt in explicitly.</summary>
public sealed class SingleTenantScopeResolver : ISemdisChatScopeResolver
{
    private readonly ChatScopeResolution _resolution;

    /// <summary>Initializes a new instance of the <see cref="SingleTenantScopeResolver"/> class.</summary>
    /// <param name="authorizationScope">The authorization boundary.</param>
    /// <param name="knowledgeRevision">The knowledge revision.</param>
    /// <param name="tenantId">The tenant.</param>
    public SingleTenantScopeResolver(string authorizationScope, string knowledgeRevision, string tenantId = "default")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(authorizationScope);
        ArgumentException.ThrowIfNullOrWhiteSpace(knowledgeRevision);
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        _resolution = ChatScopeResolution.Resolved(tenantId, authorizationScope, knowledgeRevision);
    }

    /// <inheritdoc/>
    public ValueTask<ChatScopeResolution> ResolveAsync(ChatRequestView request, CancellationToken cancellationToken) => new(_resolution);
}
