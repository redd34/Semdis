namespace Semdis;

/// <summary>The result of the probe: scope resolution, exact lookup, embedding and semantic lookup. Immutable once returned.</summary>
internal sealed class ChatProbe
{
    public ChatOutcomeKind Kind { get; set; } = ChatOutcomeKind.CacheUnavailable;

    public BypassReason? Bypass { get; set; }

    public string? FallbackStage { get; set; }

    public string? FallbackReason { get; set; }

    public CacheMatchKind? MatchKind { get; set; }

    public float? Similarity { get; set; }

    public Guid? EntryId { get; set; }

    public CacheScope? CacheScope { get; set; }

    public long Version { get; set; }

    public ReadOnlyMemory<float> Vector { get; set; }

    public bool HasVector { get; set; }

    public ISemdisScopedCache? Scoped { get; set; }

    public bool CallerCanceled { get; set; }

    public TimeSpan Duration { get; set; }

    /// <summary>Gets a value indicating whether a stage failed, timed out or was abandoned, so nothing may be admitted.</summary>
    public bool Failed => FallbackStage is not null;
}
