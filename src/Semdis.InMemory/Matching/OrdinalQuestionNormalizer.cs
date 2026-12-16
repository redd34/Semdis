namespace Semdis.InMemory;

/// <summary>Exact matching on the text as given (case-sensitive, no normalization).</summary>
public sealed class OrdinalQuestionNormalizer : IQuestionNormalizer
{
    /// <inheritdoc/>
    public StringComparer KeyComparer => StringComparer.Ordinal;

    /// <inheritdoc/>
    public bool IsCanonical(ReadOnlySpan<char> text) => true;

    /// <inheritdoc/>
    public string Canonicalize(string text) => text;

    /// <inheritdoc/>
    public int CanonicalizeInto(ReadOnlySpan<char> text, Span<char> destination)
    {
        text.CopyTo(destination);
        return text.Length;
    }
}
