using System.Buffers;
using System.Globalization;
using System.Text;
using Semdis.Abstractions.Constants;

namespace Semdis.Abstractions.Matching;

/// <summary>
/// Builds the canonical form of question text used as the exact-match key: trimmed, runs of white
/// space collapsed to one space, Unicode NFC.
/// </summary>
internal static class QuestionKey
{
    private static readonly SearchValues<char> s_whiteSpaceExceptSpace = SearchValues.Create(BuildWhiteSpaceExceptSpace());

    // Characters whose presence means the text might not be NFC: characters NFC changes on their own
    // (decompositions, composition exclusions), characters that can combine with the one before them
    // (combining marks, Hangul vowel and trailing jamo, second characters of canonical decompositions),
    // and surrogates (supplementary characters are checked properly). Text with none of them is always
    // NFC, so the allocating IsNormalized check is skipped for it, including typical text with curly
    // quotes, dashes and Latin accents. A SearchValues set is used instead of IndexOfAnyInRange, which
    // allocates on every call until the JIT optimizes it.
    private static readonly SearchValues<char> s_mayNeedComposition = SearchValues.Create(BuildMayNeedComposition());

    internal static string BuildMayNeedComposition()
    {
        var include = new bool[char.MaxValue + 1];
        for (int i = 0; i <= char.MaxValue; i++)
        {
            char c = (char)i;
            if (char.IsSurrogate(c))
            {
                include[i] = true;
                continue;
            }

            UnicodeCategory category = char.GetUnicodeCategory(c);
            if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark
                || i is >= AbstractionsConstants.Unicode.HangulJamoStart and <= AbstractionsConstants.Unicode.HangulJamoEnd)
            {
                include[i] = true;
            }

            string single = c.ToString();
            try
            {
                if (!single.IsNormalized(NormalizationForm.FormC))
                {
                    include[i] = true;
                }

                string decomposed = single.Normalize(NormalizationForm.FormD);
                for (int k = 1; k < decomposed.Length; k++)
                {
                    include[decomposed[k]] = true;
                }
            }
            catch (ArgumentException)
            {
                include[i] = true; // U+FFFE: normalization rejects it; the safe path below takes over
            }
        }

        var builder = new StringBuilder();
        for (int i = 0; i <= char.MaxValue; i++)
        {
            if (include[i])
            {
                builder.Append((char)i);
            }
        }

        return builder.ToString();
    }

    private static string BuildWhiteSpaceExceptSpace()
    {
        var builder = new StringBuilder();
        for (int c = 0; c <= char.MaxValue; c++)
        {
            if (c != AbstractionsConstants.Text.Space && char.IsWhiteSpace((char)c))
            {
                builder.Append((char)c);
            }
        }

        return builder.ToString();
    }

    /// <summary>Returns whether text containing <paramref name="c"/> needs the full NFC check. For tests.</summary>
    internal static bool MayNeedComposition(char c) => s_mayNeedComposition.Contains(c);

    /// <summary>
    /// Returns whether <paramref name="text"/> is already canonical. Allocation-free unless the text
    /// contains a character that may change under NFC (see <see cref="BuildMayNeedComposition"/>).
    /// </summary>
    public static bool IsCanonical(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty)
        {
            return true;
        }

        if (text[0] == AbstractionsConstants.Text.Space || text[^1] == AbstractionsConstants.Text.Space)
        {
            return false;
        }

        if (text.IndexOfAny(s_whiteSpaceExceptSpace) >= 0)
        {
            return false;
        }

        if (text.Length > 1 && text.IndexOf(AbstractionsConstants.Text.DoubleSpace.AsSpan()) >= 0)
        {
            return false;
        }

        return !text.ContainsAny(s_mayNeedComposition) || IsNfcOrUnnormalizable(text);
    }

    /// <summary>Returns the canonical form, reusing <paramref name="text"/> when it is already canonical.</summary>
    public static string Canonicalize(string text)
    {
        if (IsCanonical(text))
        {
            return text;
        }

        string nfc = ToNfc(text);
        char[] buffer = ArrayPool<char>.Shared.Rent(nfc.Length);
        try
        {
            int length = CollapseWhiteSpace(nfc, buffer);
            return new string(buffer, 0, length);
        }
        finally
        {
            ArrayPool<char>.Shared.Return(buffer);
        }
    }

    /// <summary>
    /// Writes the canonical form of non-canonical <paramref name="text"/> into <paramref name="destination"/>,
    /// which must be at least as long as the text. Allocates only when the text needs NFC composition.
    /// </summary>
    /// <returns>
    /// The number of characters written, or <c>-1</c> if NFC would not fit (NFC can lengthen a few
    /// characters, such as U+0958); the caller then falls back to <see cref="Canonicalize"/>.
    /// </returns>
    public static int CanonicalizeInto(ReadOnlySpan<char> text, Span<char> destination)
    {
        if (text.ContainsAny(s_mayNeedComposition) && !IsNfcOrUnnormalizable(text))
        {
            if (!text.TryNormalize(destination, out int written, NormalizationForm.FormC))
            {
                return -1;
            }

            Span<char> composed = destination[..written];
            return CollapseWhiteSpace(composed, composed);
        }

        return CollapseWhiteSpace(text, destination);
    }

    private static string ToNfc(string text) =>
        text.AsSpan().ContainsAny(s_mayNeedComposition) && !IsNfcOrUnnormalizable(text)
            ? text.Normalize(NormalizationForm.FormC)
            : text;

    /// <summary>
    /// Returns whether NFC leaves <paramref name="text"/> unchanged, treating text that normalization
    /// rejects (unpaired surrogates, U+FFFE) as unchanged, so such text is matched as given.
    /// </summary>
    private static bool IsNfcOrUnnormalizable(ReadOnlySpan<char> text)
    {
        try
        {
            return text.IsNormalized(NormalizationForm.FormC);
        }
        catch (ArgumentException)
        {
            return true;
        }
    }

    /// <summary>Trims and collapses white space; <paramref name="source"/> and <paramref name="destination"/> may overlap.</summary>
    private static int CollapseWhiteSpace(ReadOnlySpan<char> source, Span<char> destination)
    {
        int written = 0;
        bool pendingSpace = false;
        for (int i = 0; i < source.Length; i++)
        {
            char c = source[i];
            if (char.IsWhiteSpace(c))
            {
                pendingSpace = written > 0;
                continue;
            }

            if (pendingSpace)
            {
                destination[written++] = AbstractionsConstants.Text.Space;
                pendingSpace = false;
            }

            destination[written++] = c;
        }

        return written;
    }
}
