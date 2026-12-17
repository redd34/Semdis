using System.ComponentModel.DataAnnotations;
using Semdis.Abstractions.Matching;
using Semdis.Constants;

namespace Semdis;

/// <summary>
/// The bound, per-cache settings. <see cref="SimilarityThreshold"/> is nullable only so the Options
/// pattern can create the type; validation rejects a missing value, so there is still no silent default.
/// </summary>
public class SemdisCacheOptions
{
    /// <summary>Gets or sets the minimum cosine similarity, above 0 and at most 1. Required.</summary>
    [Range(SemdisConstants.Limits.MinSimilarityThreshold, SemdisConstants.Limits.MaxSimilarityThresholdRange)]
    public float? SimilarityThreshold { get; set; }

    /// <summary>Gets or sets how exact lookups compare question text. Structural: read once.</summary>
    public ExactMatchMode ExactMatch { get; set; } = SemdisConstants.Defaults.ExactMatch;

    /// <summary>Gets or sets the default time to live of new entries. <see langword="null"/> means no expiry.</summary>
    public TimeSpan? TimeToLive { get; set; }

    /// <summary>Gets the size limits.</summary>
    public SemdisLimitsOptions Limits { get; } = new();

    /// <summary>Gets the embedding model settings.</summary>
    public SemdisEmbeddingOptions Embedding { get; } = new();
}
