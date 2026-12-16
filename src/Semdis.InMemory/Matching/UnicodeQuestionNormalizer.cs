namespace Semdis.InMemory;

/// <summary>Trims, collapses white space and applies Unicode NFC; optionally compares ignoring case.</summary>
/// <param name="ignoreCase">Whether keys compare ignoring case.</param>
public sealed class UnicodeQuestionNormalizer(bool ignoreCase) : IQuestionNormalizer
{
    /// <inheritdoc/>
    public StringComparer KeyComparer { get; } = ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <inheritdoc/>
    public bool IsCanonical(ReadOnlySpan<char> text) => QuestionKey.IsCanonical(text);

    /// <inheritdoc/>
    public string Canonicalize(string text) => QuestionKey.Canonicalize(text);

    /// <inheritdoc/>
    public int CanonicalizeInto(ReadOnlySpan<char> text, Span<char> destination) => QuestionKey.CanonicalizeInto(text, destination);
}
