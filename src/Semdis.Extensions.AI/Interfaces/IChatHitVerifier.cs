using Semdis.Extensions.AI.Verification;

namespace Semdis.Extensions.AI.Interfaces;

/// <summary>
/// An optional last check on a cache hit before it is served in <see cref="Options.SemdisChatMode.Serve"/>. It fails closed: a rejection, an exception or a timeout all mean the hit is not served. The provider is then called, unless <see cref="Options.SemdisChatOptions.MaxCandidates"/> allows another match and that one passes.
/// </summary>
public interface IChatHitVerifier
{
    /// <summary>Decides whether a hit may be served.</summary>
    /// <param name="candidate">The request and the cached answer.</param>
    /// <param name="cancellationToken">Cancelled when the verifier deadline passes or the caller cancels.</param>
    /// <returns>The verdict.</returns>
    ValueTask<ChatHitVerdict> VerifyAsync(ChatHitCandidate candidate, CancellationToken cancellationToken);
}
