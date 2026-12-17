using System.Diagnostics.CodeAnalysis;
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
}
