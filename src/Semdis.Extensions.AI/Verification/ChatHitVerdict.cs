namespace Semdis.Extensions.AI.Verification;

/// <summary>The verdict of a hit verifier: accept the hit or reject it, with an optional short code that explains a rejection.</summary>
/// <param name="Accepted">Whether the hit may be served.</param>
/// <param name="Code">A short code for a rejection. It reaches observers and logs only, never a metric tag, and is cut to 64 characters.</param>
public readonly record struct ChatHitVerdict(bool Accepted, string? Code)
{
    /// <summary>Gets a verdict that accepts the hit.</summary>
    public static ChatHitVerdict Accept { get; } = new(true, null);

    /// <summary>Creates a verdict that rejects the hit.</summary>
    /// <param name="code">A short code that explains the rejection, or <see langword="null"/> for the default code.</param>
    /// <returns>The verdict.</returns>
    public static ChatHitVerdict Reject(string? code = null) => new(false, code);
}
