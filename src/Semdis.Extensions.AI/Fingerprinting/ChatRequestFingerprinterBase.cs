using Semdis.Abstractions.Embeddings;
using Semdis.Extensions.AI.Eligibility;
using Semdis.Extensions.AI.Interfaces;

namespace Semdis.Extensions.AI.Fingerprinting;

/// <summary>
/// A template for request fingerprinters. <see cref="TryCompute"/> creates a writer, lets the derived class write the request and then the contributors,
/// and returns the version and the prefixed hash, or <see langword="false"/> when something written made the fingerprint unavailable.
/// </summary>
public abstract class ChatRequestFingerprinterBase : IChatRequestFingerprinter
{
    /// <inheritdoc/>
    public abstract int Version { get; }

    /// <summary>Gets the text that precedes the hash in the fingerprint value.</summary>
    protected abstract string HashPrefix { get; }

    /// <inheritdoc/>
    public bool TryCompute(ChatRequestView request, EmbedderIdentity embedder, out ChatFingerprint fingerprint)
    {
        ArgumentNullException.ThrowIfNull(request);
        fingerprint = default;
        ICanonicalWriter writer = CreateWriter();
        WriteRequest(writer, request, embedder);
        WriteContributors(writer, request);
        if (writer.Unavailable)
        {
            return false;
        }

        fingerprint = new ChatFingerprint(Version, HashPrefix + writer.Hash());
        return true;
    }

    /// <summary>Creates the canonical writer that receives the request.</summary>
    /// <returns>A new writer.</returns>
    protected virtual ICanonicalWriter CreateWriter() => new CanonicalWriter();

    /// <summary>Writes everything about the request itself: identity, options, messages and trusted properties.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="request">The request.</param>
    /// <param name="embedder">The identity of the cache's embedder.</param>
    protected abstract void WriteRequest(ICanonicalWriter writer, ChatRequestView request, EmbedderIdentity embedder);

    /// <summary>Writes the contributors, after the request.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="request">The request.</param>
    protected abstract void WriteContributors(ICanonicalWriter writer, ChatRequestView request);
}
