using Semdis.Abstractions.Matching;

namespace Semdis.InMemory.Matching;

/// <summary>Trims, collapses white space and applies Unicode NFC; optionally compares ignoring case.</summary>
/// <param name="ignoreCase">Whether keys compare ignoring case.</param>
public class UnicodeQuestionNormalizer(bool ignoreCase) : QuestionNormalizerBase
{
    /// <inheritdoc/>
    public override StringComparer KeyComparer { get; } = ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <inheritdoc/>
    public override bool IsCanonical(ReadOnlySpan<char> text) => QuestionKey.IsCanonical(text);

    /// <inheritdoc/>
    public override string Canonicalize(string text) => QuestionKey.Canonicalize(text);

    /// <inheritdoc/>
    public override int CanonicalizeInto(ReadOnlySpan<char> text, Span<char> destination) => QuestionKey.CanonicalizeInto(text, destination);
}
