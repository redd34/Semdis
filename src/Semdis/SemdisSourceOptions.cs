using Semdis.Constants;

namespace Semdis;

/// <summary>What one cache saves of the documents its answers came from, and how much. An answer whose sources are over a limit is not cached; nothing is cut short.</summary>
public class SemdisSourceOptions
{
    /// <summary>Gets or sets what is saved of each source. By default nothing.</summary>
    public SemdisSourceContent Save { get; set; } = SemdisConstants.Defaults.SaveSources;

    /// <summary>
    /// Gets the names of the metadata fields that are saved. Any other field is dropped. The names of the defaults, of the cache's own section
    /// and of code are added together; call <c>Clear</c> in code to start again.
    /// </summary>
    public ISet<string> MetadataFields { get; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Gets or sets the most sources of one answer, from 1 to 64.</summary>
    public int MaxSources { get; set; } = SemdisConstants.Defaults.MaxSources;

    /// <summary>Gets or sets the longest passage, in characters.</summary>
    public int MaxPassageChars { get; set; } = SemdisConstants.Defaults.MaxPassageChars;

    /// <summary>Gets or sets the most bytes the sources of one answer take together, as they are stored (JSON in UTF-8).</summary>
    public int MaxTotalBytes { get; set; } = SemdisConstants.Defaults.MaxSourceBytes;

    /// <summary>
    /// Gets or sets a value indicating whether each entry gets one more tag for each document, so that
    /// <see cref="Semdis.Abstractions.Interfaces.ISemdisScopedCache.RemoveBySourceAsync"/> can find it.
    /// </summary>
    public bool AllowRemovalBySource { get; set; } = SemdisConstants.Defaults.AllowRemovalBySource;
}
