using Semdis.Extensions.AI.Interfaces;

namespace Semdis.Extensions.AI.Verification;

/// <summary>
/// A template for hit verifiers. <see cref="VerifyAsync"/> checks the arguments and then calls <see cref="VerifyCoreAsync"/>, which is the only member a derived verifier has to write.
/// </summary>
public abstract class ChatHitVerifierBase : IChatHitVerifier
{
    /// <inheritdoc/>
    public ValueTask<ChatHitVerdict> VerifyAsync(ChatHitCandidate candidate, CancellationToken cancellationToken)
    {
        if (candidate.Request is null)
        {
            throw new ArgumentException("The candidate has no request.", nameof(candidate));
        }

        return VerifyCoreAsync(candidate, cancellationToken);
    }

    /// <summary>Decides whether a hit may be served.</summary>
    /// <param name="candidate">The request and the cached answer.</param>
    /// <param name="cancellationToken">Cancelled when the verifier deadline passes or the caller cancels.</param>
    /// <returns>The verdict.</returns>
    protected abstract ValueTask<ChatHitVerdict> VerifyCoreAsync(ChatHitCandidate candidate, CancellationToken cancellationToken);

    /// <summary>Creates a verdict that accepts the hit.</summary>
    /// <returns>The verdict.</returns>
    protected static ChatHitVerdict Accept() => ChatHitVerdict.Accept;

    /// <summary>Creates a verdict that rejects the hit.</summary>
    /// <param name="code">A short code that explains the rejection, or <see langword="null"/> for the default code.</param>
    /// <returns>The verdict.</returns>
    protected static ChatHitVerdict Reject(string? code = null) => ChatHitVerdict.Reject(code);
}
