using System.Diagnostics.CodeAnalysis;
using Semdis.Abstractions.Constants;

namespace Semdis.Abstractions.Interfaces;

/// <summary>Turns question text into the canonical key used for exact matching.</summary>
/// <remarks>Implementations must be thread-safe and allocation-free for text that is already canonical.</remarks>
[Experimental(AbstractionsConstants.Diagnostics.ExperimentalId)]
public interface IQuestionNormalizer
{
    /// <summary>Gets the comparer for canonical keys. It must implement <c>IAlternateEqualityComparer&lt;ReadOnlySpan&lt;char&gt;, string&gt;</c>.</summary>
    StringComparer KeyComparer { get; }

    /// <summary>Returns whether <paramref name="text"/> is already its own canonical form.</summary>
    /// <param name="text">The question text.</param>
    /// <returns><see langword="true"/> when the text is canonical.</returns>
    bool IsCanonical(ReadOnlySpan<char> text);

    /// <summary>Returns the canonical form, reusing <paramref name="text"/> when it is already canonical.</summary>
    /// <param name="text">The question text.</param>
    /// <returns>The canonical key; empty when the text has no content.</returns>
    string Canonicalize(string text);

    /// <summary>Writes the canonical form of <paramref name="text"/> into <paramref name="destination"/>.</summary>
    /// <param name="text">The question text.</param>
    /// <param name="destination">A buffer at least as long as <paramref name="text"/>.</param>
    /// <returns>The number of characters written, or <c>-1</c> when the result does not fit and the caller must use <see cref="Canonicalize"/>.</returns>
    int CanonicalizeInto(ReadOnlySpan<char> text, Span<char> destination);

    /// <summary>
    /// Returns a key for a store that compares keys with plain ordinal equality, such as a database column compared with <c>=</c>.
    /// Two questions get equal keys exactly when <see cref="KeyComparer"/> says their canonical forms are equal, so such a store
    /// matches the same questions the in-memory store matches. For an ordinal comparer the key is the canonical form; for
    /// <see cref="StringComparer.OrdinalIgnoreCase"/> it is the canonical form with every character replaced by the uppercase
    /// form that ordinal ignore-case comparison treats as equal (not Unicode full case folding, so <c>ß</c> stays <c>ß</c> and
    /// <c>ſ</c> stays <c>ſ</c>).
    /// </summary>
    /// <param name="question">The question text.</param>
    /// <returns>The storage key; empty when the question has no content.</returns>
    /// <exception cref="NotSupportedException">The comparer is neither ordinal nor ordinal ignore-case and the normalizer does not supply its own key.</exception>
    string GetStorageKey(string question);
}
