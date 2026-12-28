using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.Extensions.AI.Constants;
using Semdis.Extensions.AI.Eligibility;
using Semdis.Extensions.AI.Observation;

namespace Semdis.Extensions.AI.Runtime;

/// <summary>The result of the probe: scope resolution, exact lookup, embedding and semantic lookup. Populated by the probe runner and treated as read-only afterwards.</summary>
public class ChatProbe
{
    /// <summary>Gets or sets what the cache would have done.</summary>
    public ChatOutcomeKind Kind { get; set; } = ChatOutcomeKind.CacheUnavailable;

    /// <summary>Gets or sets why the probe bypassed, when it did.</summary>
    public BypassReason? Bypass { get; set; }

    /// <summary>Gets or sets the stage that fell back.</summary>
    public string? FallbackStage { get; set; }

    /// <summary>Gets or sets why the stage fell back.</summary>
    public string? FallbackReason { get; set; }

    /// <summary>Gets or sets how a would-hit matched.</summary>
    public CacheMatchKind? MatchKind { get; set; }

    /// <summary>Gets or sets the similarity of a would-hit.</summary>
    public float? Similarity { get; set; }

    /// <summary>Gets or sets the id of the entry a would-hit matched.</summary>
    public Guid? EntryId { get; set; }

    /// <summary>Gets or sets the entry a hit matched. Serve mode reads the cached answer from it.</summary>
    public CacheEntry? Entry { get; set; }

    /// <summary>Gets or sets how old <see cref="Entry"/> was when it was found, or <see langword="null"/> when that is not known.</summary>
    public TimeSpan? EntryAge { get; set; }

    /// <summary>Gets or sets the bound cache scope.</summary>
    public CacheScope? CacheScope { get; set; }

    /// <summary>Gets or sets the scope version read before any await, so a later invalidation rejects admission.</summary>
    public long Version { get; set; }

    /// <summary>Gets or sets the question vector of a would-miss.</summary>
    public ReadOnlyMemory<float> Vector { get; set; }

    /// <summary>Gets or sets a value indicating whether <see cref="Vector"/> is set.</summary>
    public bool HasVector { get; set; }

    /// <summary>Gets or sets the scoped cache of the degraded path.</summary>
    public ISemdisScopedCache? Scoped { get; set; }

    /// <summary>Determines whether the cache saved sources when it stored this answer and returns none now, as after <c>Sources:Save</c> was turned off.</summary>
    /// <param name="entry">The entry of a hit.</param>
    /// <returns><see langword="true"/> when the answer lost its sources.</returns>
    internal static bool LostSources(CacheEntry? entry) =>
        entry is { Response.Sources.Count: 0 } && entry.Tags.Contains(ChatConstants.Cache.SourcesTag, StringComparer.Ordinal);

    /// <summary>Gets or sets a value indicating whether the caller cancelled the request.</summary>
    public bool CallerCanceled { get; set; }

    /// <summary>Gets or sets how long the probe ran.</summary>
    public TimeSpan Duration { get; set; }

    /// <summary>Gets a value indicating whether a stage failed, timed out or was abandoned, so nothing may be admitted.</summary>
    public bool Failed => FallbackStage is not null;
}
