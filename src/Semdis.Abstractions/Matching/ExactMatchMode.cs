using Semdis.Abstractions.Interfaces;

namespace Semdis.Abstractions.Matching;

/// <summary>
/// How <see cref="ISemdisStore.FindExactAsync"/> compares question text.
/// </summary>
public enum ExactMatchMode
{
    /// <summary>
    /// Trim, collapse runs of white space to one space and apply Unicode NFC before comparing
    /// ordinally. Letter case still matters. This is the default.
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
