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
    /// middleware does not use this setting. While the store is down nothing is shared, because the scope version is unknown, so every caller
    /// runs its own factory.
    /// </remarks>
    public bool ShareConcurrentMisses { get; set; }

    /// <summary>
    /// Gets or sets whether <c>GetOrCreateAsync</c> throws when the scope version, a lookup or the embedding fails. Off by default: the factory
    /// answers instead, and its answer is not stored. Structural: read once.
    /// </summary>
    /// <remarks>
    /// A failure to store an answer that the factory has returned is never thrown. Neither setting affects the other calls of the cache, which
    /// always throw, or the chat middleware, which never does.
    /// </remarks>
    public bool ThrowOnCacheFailure { get; set; }

    /// <summary>
    /// Gets or sets what to call when <c>GetOrCreateAsync</c> goes on although the store or the embedder failed, with the cache name and the
    /// exception, for example to log it. Structural: read once.
    /// </summary>
    /// <remarks>
    /// It runs inside the request, for many requests at once, so it must return quickly. What it throws is ignored. Without it, only the metric
    /// <c>semdis.cache.fallbacks</c> shows that every answer is paid for.
    /// </remarks>
    public Action<string, Exception>? OnCacheFailure { get; set; }

    /// <summary>Gets the size limits.</summary>
    public SemdisLimitsOptions Limits { get; } = new();

    /// <summary>Gets what is saved of the documents that answers came from.</summary>
    public SemdisSourceOptions Sources { get; } = new();

    /// <summary>Gets the embedding model settings.</summary>
    public SemdisEmbeddingOptions Embedding { get; } = new();
}
