using Semdis.Abstractions.Interfaces;

namespace Semdis.Abstractions.Sources;

/// <summary>What an <see cref="ISourcePolicy"/> decided.</summary>
/// <param name="Accepted">Whether the answer may be saved with its sources.</param>
/// <param name="Code">A short code that explains a refusal. Do not put ids or text of a document in it.</param>
public readonly record struct SourceDecision(bool Accepted, string? Code)
{
    /// <summary>Gets the decision to save.</summary>
    public static SourceDecision Accept { get; } = new(true, null);

    /// <summary>Creates a refusal.</summary>
    /// <param name="code">A short code that explains it, or <see langword="null"/>.</param>
    /// <returns>The decision.</returns>
    public static SourceDecision Reject(string? code = null) => new(false, code);
}
