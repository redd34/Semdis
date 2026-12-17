using Semdis.Abstractions.Embeddings;
using Semdis.Extensions.AI.Eligibility;
using Semdis.Extensions.AI.Fingerprinting;

namespace Semdis.Extensions.AI.Interfaces;

/// <summary>Computes the request-context fingerprint that becomes part of the cache scope.</summary>
public interface IChatRequestFingerprinter
{
    /// <summary>Gets the algorithm version.</summary>
    int Version { get; }

    /// <summary>Computes a fingerprint.</summary>
    /// <param name="request">The request.</param>
    /// <param name="embedder">The identity of the cache's embedder (already part of the scope; available for custom fingerprinters).</param>
    /// <param name="fingerprint">The fingerprint when this method returns <see langword="true"/>.</param>
    /// <returns><see langword="false"/> when the request cannot be fingerprinted safely (it then bypasses).</returns>
    bool TryCompute(ChatRequestView request, EmbedderIdentity embedder, out ChatFingerprint fingerprint);
}
