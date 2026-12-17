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
}
