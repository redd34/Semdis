using Semdis.Abstractions.Interfaces;

namespace Semdis.Abstractions.Matching;

/// <summary>
/// How <see cref="ISemdisStore.FindExactAsync"/> compares question text.
/// </summary>
public enum ExactMatchMode
{
    /// <summary>
    /// Apply Unicode NFC and clean up white space before comparing ordinally. Text on one line is
    /// trimmed and its runs of white space become one space. Text on several lines keeps its line
    /// breaks (CRLF, CR and the Unicode line and paragraph separators count as LF), its indentation
    /// and the spaces inside each line; white space at the end of each line and blank lines before
    /// and after the text are removed. Letter case still matters. This is the default.
    /// </summary>
    Normalized = 0,

    /// <summary>
    /// The same normalization as <see cref="Normalized"/>, compared ignoring letter case
    /// (ordinal, culture-insensitive).
    /// </summary>
    NormalizedIgnoreCase = 1,

    /// <summary>Compare the text exactly as supplied, character for character.</summary>
    Ordinal = 2,
}
