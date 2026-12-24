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

    /// <summary>
    /// Gets or sets whether concurrent <c>GetOrCreateAsync</c> calls that miss with the same question in the same scope share one embedding
    /// and one factory call. Off by default. Structural: read once.
    /// </summary>
    /// <remarks>
    /// The factory, state and entry options of the first caller are used for all of them. The factory gets a token that is cancelled only when
    /// every caller has cancelled, so it can outlive the first caller: it must not use anything that ends with that caller's request. It must
    /// not ask this cache the same question either, because it would wait for itself. After a caller has cancelled, new callers no longer join
    /// that call, so one that hangs does not hold them up. Calls are shared within one cache instance, not between processes. The chat
    /// middleware does not use this setting.
    /// </remarks>
    public bool ShareConcurrentMisses { get; set; }

    /// <summary>Gets the size limits.</summary>
    public SemdisLimitsOptions Limits { get; } = new();

    /// <summary>Gets what is saved of the documents that answers came from.</summary>
    public SemdisSourceOptions Sources { get; } = new();

    /// <summary>Gets the embedding model settings.</summary>
    public SemdisEmbeddingOptions Embedding { get; } = new();
}
