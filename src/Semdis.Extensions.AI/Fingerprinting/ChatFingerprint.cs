namespace Semdis.Extensions.AI.Fingerprinting;

/// <summary>A stable fingerprint of everything in a chat request, besides the question, that can change the answer.</summary>
/// <param name="Version">The algorithm version.</param>
/// <param name="Value">The value: <c>chatctx-v2:</c> followed by 64 lowercase hex digits, and with a question selector a second hash of the text around the question. Opaque and never logged by default.</param>
public readonly record struct ChatFingerprint(int Version, string Value)
{
    /// <inheritdoc/>
    public override string ToString() => Value;
}
