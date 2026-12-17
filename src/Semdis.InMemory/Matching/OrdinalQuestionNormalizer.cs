using Semdis.Abstractions.Matching;

namespace Semdis.InMemory.Matching;

/// <summary>Exact matching on the text as given (case-sensitive, no normalization).</summary>
public class OrdinalQuestionNormalizer : QuestionNormalizerBase
{
    /// <inheritdoc/>
    public override StringComparer KeyComparer => StringComparer.Ordinal;

    /// <inheritdoc/>
    public override bool IsCanonical(ReadOnlySpan<char> text) => true;

    /// <inheritdoc/>
    public override string Canonicalize(string text) => text;

    /// <inheritdoc/>
    public override int CanonicalizeInto(ReadOnlySpan<char> text, Span<char> destination)
    {
        text.CopyTo(destination);
        return text.Length;
    }
}
