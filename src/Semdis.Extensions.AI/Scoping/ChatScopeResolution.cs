namespace Semdis.Extensions.AI.Scoping;

/// <summary>The per-request result of resolving who is asking: the isolation scope of a cache entry.</summary>
public readonly record struct ChatScopeResolution
{
    private ChatScopeResolution(bool isResolved, string? tenantId, string? authorizationScope, string? knowledgeRevision, string? unresolvedReason)
    {
        IsResolved = isResolved;
        TenantId = tenantId;
        AuthorizationScope = authorizationScope;
        KnowledgeRevision = knowledgeRevision;
        UnresolvedReason = unresolvedReason;
    }

    /// <summary>Gets a value indicating whether a scope was resolved. The default value is unresolved.</summary>
    public bool IsResolved { get; }

    /// <summary>Gets the tenant.</summary>
    public string? TenantId { get; }

    /// <summary>Gets the authorization boundary.</summary>
    public string? AuthorizationScope { get; }

    /// <summary>Gets the knowledge revision.</summary>
    public string? KnowledgeRevision { get; }

    /// <summary>Gets a short code that explains why no scope was resolved. Never user data.</summary>
    public string? UnresolvedReason { get; }

    /// <summary>Creates a resolved scope.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="authorizationScope">The authorization boundary.</param>
    /// <param name="knowledgeRevision">The knowledge revision.</param>
    /// <returns>The resolution.</returns>
    public static ChatScopeResolution Resolved(string tenantId, string authorizationScope, string knowledgeRevision) =>
        new(true, tenantId, authorizationScope, knowledgeRevision, null);

    /// <summary>Creates an unresolved result: the request bypasses the cache.</summary>
    /// <param name="reason">A short code.</param>
    /// <returns>The resolution.</returns>
    public static ChatScopeResolution Unresolved(string reason) => new(false, null, null, null, reason);
}
