using Semdis.Extensions.AI.Eligibility;
using Semdis.Extensions.AI.Scoping;

namespace Semdis.Extensions.AI.Interfaces;

/// <summary>Resolves the tenant, authorization scope and knowledge revision of one request.</summary>
public interface ISemdisChatScopeResolver
{
    /// <summary>Resolves the scope. Called per request, never at registration, and may read ambient state such as an HTTP context or an agent run context.</summary>
    /// <param name="request">The request.</param>
    /// <param name="cancellationToken">Cancelled when the scope-resolution deadline passes or the caller cancels.</param>
    /// <returns>The scope, or an unresolved result (the request then bypasses).</returns>
    ValueTask<ChatScopeResolution> ResolveAsync(ChatRequestView request, CancellationToken cancellationToken);
}
