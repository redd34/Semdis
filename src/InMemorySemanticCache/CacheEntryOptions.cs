namespace InMemorySemanticCache;

/// <summary>
/// Per-entry settings for <see cref="SemanticCache.Store"/> and <see cref="SemanticCache.TryStore"/>.
/// </summary>
public sealed class CacheEntryOptions
{
    /// <summary>The most tags one entry may carry.</summary>
    public const int MaxTags = 16;

    /// <summary>The longest tag allowed, in characters.</summary>
    public const int MaxTagLength = 128;

    /// <summary>
    /// Gets how long the entry lives. <see langword="null"/> uses the cache's
    /// <see cref="SemanticCacheOptions.TimeToLive"/>; <see cref="Timeout.InfiniteTimeSpan"/> means the
    /// entry never expires, even when the cache has a default. Any other value must be positive.
    /// </summary>
    public TimeSpan? TimeToLive { get; init; }

    /// <summary>
    /// Gets labels for removing groups of entries with <see cref="SemanticCache.RemoveByTag"/>. Tags are
    /// scoped to the entry's <see cref="CacheScope"/>, compared ordinally, and de-duplicated. At most
    /// <see cref="MaxTags"/> tags of 1 to <see cref="MaxTagLength"/> characters, with no leading or
    /// trailing white space.
    /// </summary>
    public IReadOnlyCollection<string>? Tags { get; init; }

    /// <summary>
    /// Gets the value <see cref="SemanticCache.GetScopeVersion"/> returned before the answer was
    /// computed. If the scope was invalidated since, <see cref="SemanticCache.TryStore"/> stores nothing
    /// and returns <see cref="StoreStatus.RejectedStaleScope"/>. Only <see cref="SemanticCache.TryStore"/>
    /// honours it; <see cref="SemanticCache.Store"/> throws if it is set.
    /// </summary>
    public long? ExpectedScopeVersion { get; init; }
}
