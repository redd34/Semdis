using Semdis.Abstractions.Constants;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

namespace Semdis.Abstractions.Caching;

/// <summary>
/// Per-entry settings for <see cref="ISemdisStore.Store"/> and <see cref="ISemdisStore.TryStore"/>.
/// </summary>
public class CacheEntryOptions
{
    /// <summary>The most tags one entry may carry.</summary>
    public const int MaxTags = AbstractionsConstants.Limits.MaxTags;

    /// <summary>The longest tag allowed, in characters.</summary>
    public const int MaxTagLength = AbstractionsConstants.Limits.MaxTagLength;

    /// <summary>
    /// Gets how long the entry lives. <see langword="null"/> uses the cache's
    /// the cache's default time to live; <see cref="Timeout.InfiniteTimeSpan"/> means the
    /// entry never expires, even when the cache has a default. Any other value must be positive.
    /// </summary>
    public TimeSpan? TimeToLive { get; init; }

    /// <summary>
    /// Gets labels for removing groups of entries with <see cref="ISemdisStore.RemoveByTag"/>. Tags are
    /// scoped to the entry's <see cref="CacheScope"/>, compared ordinally, and de-duplicated. At most
    /// <see cref="MaxTags"/> tags of 1 to <see cref="MaxTagLength"/> characters, with no leading or
    /// trailing white space.
    /// </summary>
    public IReadOnlyCollection<string>? Tags { get; init; }

    /// <summary>
    /// Gets the value <see cref="ISemdisStore.GetScopeVersion"/> returned before the answer was
    /// computed. If the scope was invalidated since, <see cref="ISemdisStore.TryStore"/> stores nothing
    /// and returns <see cref="StoreStatus.RejectedStaleScope"/>. Only <see cref="ISemdisStore.TryStore"/>
    /// honours it; <see cref="ISemdisStore.Store"/> throws if it is set.
    /// </summary>
    public long? ExpectedScopeVersion { get; init; }
}
