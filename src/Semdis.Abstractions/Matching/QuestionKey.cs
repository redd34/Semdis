using System.Buffers;
using System.Globalization;
using System.Text;
using Semdis.Abstractions.Constants;

namespace Semdis.Abstractions.Matching;

/// <summary>
/// Builds the canonical form of question text used as the exact-match key, in Unicode NFC.
/// Text on one line (after trimming) is trimmed and its runs of white space become one space.
/// Text on several lines keeps what can carry meaning, such as the indentation of code: each line
/// break becomes a line feed, white space at the end of each line and blank lines before and after
/// the text are removed, and everything else is kept, including the first line's indentation.
/// </summary>
internal static class QuestionKey
{
    private static readonly SearchValues<char> s_whiteSpaceExceptSpace = SearchValues.Create(BuildWhiteSpaceExceptSpace());

    private static readonly SearchValues<char> s_lineBreaks = SearchValues.Create(AbstractionsConstants.Text.LineBreaks);

    private static readonly SearchValues<char> s_otherLineBreaks = SearchValues.Create(AbstractionsConstants.Text.OtherLineBreaks);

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

        // Only text with white space other than a space can be on several lines.
        if (text.IndexOfAny(s_whiteSpaceExceptSpace) >= 0 ? !IsCanonicalLines(text) : !IsCanonicalLine(text))
        {
            return false;
        }

        return !text.ContainsAny(s_mayNeedComposition) || IsNfcOrUnnormalizable(text);
    }

    // One line with no white space other than spaces: no space at either end and no run of them.
    private static bool IsCanonicalLine(ReadOnlySpan<char> text) =>
        text[0] != AbstractionsConstants.Text.Space
        && text[^1] != AbstractionsConstants.Text.Space
        && text.IndexOf(AbstractionsConstants.Text.DoubleSpace.AsSpan()) < 0;

    // Canonical text with other white space has several lines: line feeds are its only line breaks, no line ends in
    // white space, and neither the first nor the last line is blank.
    private static bool IsCanonicalLines(ReadOnlySpan<char> text)
    {
        if (char.IsWhiteSpace(text[^1]) || text.ContainsAny(s_otherLineBreaks))
        {
            return false;
        }

        int content = 0;
        while (char.IsWhiteSpace(text[content]))
        {
            content++;
        }

        int lineFeed = text.IndexOf(AbstractionsConstants.Text.LineFeed);
        if (lineFeed < content)
        {
            return false; // one line (no line feed at all), or a blank first line
        }

        while (lineFeed >= 0)
        {
            char before = text[lineFeed - 1];
            if (before != AbstractionsConstants.Text.LineFeed && char.IsWhiteSpace(before))
            {
                return false;
            }

            int next = text[(lineFeed + 1)..].IndexOf(AbstractionsConstants.Text.LineFeed);
            lineFeed = next < 0 ? next : lineFeed + 1 + next;
        }

        return true;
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
            int length = CleanWhiteSpace(nfc, buffer);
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
            // NFC cannot write over its own input, so overlapping text is copied first.
            ReadOnlySpan<char> source = text.Overlaps(destination) ? text.ToString() : text;
            if (!source.TryNormalize(destination, out int written, NormalizationForm.FormC))
            {
                return -1;
            }

            Span<char> composed = destination[..written];
            return CleanWhiteSpace(composed, composed);
        }

        return CleanWhiteSpace(text, destination);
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

    // Picks the rule by whether a line break is left once the text is trimmed. The helpers never write ahead of what
    // they have read, so <paramref name="source"/> and <paramref name="destination"/> may start at the same place.
    private static int CleanWhiteSpace(ReadOnlySpan<char> source, Span<char> destination)
    {
        int start = 0;
        while (start < source.Length && char.IsWhiteSpace(source[start]))
        {
            start++;
        }

        int end = source.Length;
        while (end > start && char.IsWhiteSpace(source[end - 1]))
        {
            end--;
        }

        if (!source[start..end].ContainsAny(s_lineBreaks))
        {
            return CollapseWhiteSpace(source, destination);
        }

        // From the start of the first line with content, so that its indentation is kept.
        int firstLine = source[..start].LastIndexOfAny(s_lineBreaks) + 1;
        return CleanLines(source[firstLine..end], destination);
    }

    // Writes each line break as a line feed and drops the white space at the end of each line.
    private static int CleanLines(ReadOnlySpan<char> source, Span<char> destination)
    {
        int written = 0;
        int lineEnd = 0; // just after the last character of the current line that is not white space
        for (int i = 0; i < source.Length; i++)
        {
            char c = source[i];
            if (s_lineBreaks.Contains(c))
            {
                if (c == AbstractionsConstants.Text.CarriageReturn && i + 1 < source.Length && source[i + 1] == AbstractionsConstants.Text.LineFeed)
                {
                    continue; // the line feed of this CRLF writes the break
                }

                written = lineEnd;
                destination[written++] = AbstractionsConstants.Text.LineFeed;
                lineEnd = written;
                continue;
            }

            destination[written++] = c;
            if (!char.IsWhiteSpace(c))
            {
                lineEnd = written;
            }
        }

        return written; // the source ends with a character that is not white space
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
