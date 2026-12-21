using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using Semdis.Abstractions.Constants;
using Semdis.Abstractions.Interfaces;

namespace Semdis.Abstractions.Matching;

/// <summary>A template for <see cref="IQuestionNormalizer"/> implementations. Derive and supply the comparer and the canonicalization primitives.</summary>
/// <remarks>The default <see cref="Canonicalize"/> is built on <see cref="IsCanonical"/> and <see cref="CanonicalizeInto"/>; override it when a cheaper path exists.</remarks>
[Experimental(AbstractionsConstants.Diagnostics.ExperimentalId)]
public abstract class QuestionNormalizerBase : IQuestionNormalizer
{
    /// <inheritdoc />
    public abstract StringComparer KeyComparer { get; }

    /// <inheritdoc />
    public abstract bool IsCanonical(ReadOnlySpan<char> text);

    /// <inheritdoc />
    public abstract int CanonicalizeInto(ReadOnlySpan<char> text, Span<char> destination);

    /// <inheritdoc />
    /// <remarks>Built from <see cref="Canonicalize"/> and <see cref="KeyComparer"/>. Override it when the comparer is neither ordinal nor ordinal ignore-case.</remarks>
    public virtual string GetStorageKey(string question)
    {
        ArgumentNullException.ThrowIfNull(question);
        string key = Canonicalize(question);
        if (StringComparer.Ordinal.Equals(KeyComparer))
        {
            return key;
        }

        return StringComparer.OrdinalIgnoreCase.Equals(KeyComparer)
            ? FoldForOrdinalIgnoreCase(key)
            : throw new NotSupportedException(AbstractionsConstants.Messages.StorageKeyNotSupported);
    }

    /// <inheritdoc />
    public virtual string Canonicalize(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (IsCanonical(text))
        {
            return text;
        }

        int length = Math.Max(text.Length, AbstractionsConstants.Buffers.MinimumLength);
        for (int attempt = 0; attempt <= AbstractionsConstants.Buffers.MaxGrowthAttempts; attempt++)
        {
            char[] buffer = new char[length];
            int written = CanonicalizeInto(text, buffer);
            if (written >= 0)
            {
                return new string(buffer, 0, written);
            }

            length *= AbstractionsConstants.Buffers.GrowthFactor;
        }

        throw new InvalidOperationException(AbstractionsConstants.Messages.CanonicalFormTooLong);
    }

    // Replaces each character (each surrogate pair as one) by its invariant uppercase form when ordinal ignore-case comparison
    // treats the two as equal, and keeps it otherwise. Ordinal ignore-case compares position by position with a simple
    // uppercase mapping, so two texts fold to the same string exactly when it calls them equal. Asking the comparison itself,
    // rather than trusting ToUpperInvariant, keeps characters such as U+017F and U+0131, which it does not map to ASCII, apart.
    private static string FoldForOrdinalIgnoreCase(string text)
    {
        char[]? folded = null;
        Span<char> original = stackalloc char[AbstractionsConstants.Buffers.MaxUtf16PerRune];
        Span<char> upper = stackalloc char[AbstractionsConstants.Buffers.MaxUtf16PerRune];
        int index = 0;
        while (index < text.Length)
        {
            if (Rune.DecodeFromUtf16(text.AsSpan(index), out Rune rune, out int consumed) != OperationStatus.Done)
            {
                index += consumed; // an unpaired surrogate: ordinal ignore-case compares it as it is
                continue;
            }

            Rune upperRune = Rune.ToUpperInvariant(rune);
            if (upperRune != rune && upperRune.Utf16SequenceLength == consumed)
            {
                int length = rune.EncodeToUtf16(original);
                upperRune.EncodeToUtf16(upper);
                if (original[..length].Equals(upper[..length], StringComparison.OrdinalIgnoreCase))
                {
                    folded ??= text.ToCharArray();
                    upper[..length].CopyTo(folded.AsSpan(index));
                }
            }

            index += consumed;
        }

        return folded is null ? text : new string(folded);
    }
}
