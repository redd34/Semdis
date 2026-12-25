using System.Globalization;
using Semdis.Abstractions.Constants;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

namespace Semdis.Abstractions.Caching;

/// <summary>
/// Per-entry settings for <see cref="ISemdisStore.StoreAsync"/> and <see cref="ISemdisStore.TryStoreAsync"/>.
/// </summary>
public class CacheEntryOptions
{
    /// <summary>The most tags one entry may carry.</summary>
    public const int MaxTags = AbstractionsConstants.Limits.MaxTags;

    /// <summary>The most sources an answer in the cache may have. A cache's own limit can be lower, not higher.</summary>
    public const int MaxSources = AbstractionsConstants.Limits.MaxSources;

    /// <summary>The longest tag allowed, in characters.</summary>
    public const int MaxTagLength = AbstractionsConstants.Limits.MaxTagLength;

    /// <summary>
    /// Gets how long the entry lives. <see langword="null"/> uses the cache's
    /// the cache's default time to live; <see cref="Timeout.InfiniteTimeSpan"/> means the
    /// entry never expires, even when the cache has a default. Any other value must be positive.
    /// </summary>
    public TimeSpan? TimeToLive { get; init; }

    /// <summary>
    /// Gets labels for removing groups of entries with <see cref="ISemdisStore.RemoveByTagAsync"/>. Tags are
    /// scoped to the entry's <see cref="CacheScope"/>, compared ordinally, and de-duplicated. At most
    /// <see cref="MaxTags"/> tags of 1 to <see cref="MaxTagLength"/> characters, with no leading or
    /// trailing white space. The tags the cache adds for the sources of an answer (<see cref="CachedSource.RemovalTag"/>) do not count.
    /// </summary>
    public IReadOnlyCollection<string>? Tags { get; init; }

    /// <summary>
    /// Gets the value <see cref="ISemdisStore.GetScopeVersionAsync"/> returned before the answer was
    /// computed. If the scope was invalidated since, <see cref="ISemdisStore.TryStoreAsync"/> stores nothing
    /// and returns <see cref="StoreStatus.RejectedStaleScope"/>. Only <see cref="ISemdisStore.TryStoreAsync"/>
    /// honours it; <see cref="ISemdisStore.StoreAsync"/> throws if it is set.
    /// </summary>
    public long? ExpectedScopeVersion { get; init; }

    /// <summary>
    /// Checks the tags and time to live against the rules every store applies, and throws the exception the in-memory
    /// store throws from <see cref="ISemdisStore.StoreAsync"/> and <see cref="ISemdisStore.TryStoreAsync"/>. Call it before paid work
    /// (embedding, a model call) so invalid options fail before that work instead of losing its result.
    /// </summary>
    /// <param name="paramName">The parameter name to report, usually the name of the options argument.</param>
    /// <exception cref="ArgumentException">
    /// A tag is <see langword="null"/>, empty, longer than <see cref="MaxTagLength"/>, or starts or ends with white space;
    /// or there are more than <see cref="MaxTags"/> distinct tags.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException"><see cref="TimeToLive"/> is zero or negative and not <see cref="Timeout.InfiniteTimeSpan"/>.</exception>
    public void Validate(string? paramName = null)
    {
        if (Tags is { Count: > 0 } tags)
        {
            foreach (string tag in tags)
            {
                if (string.IsNullOrEmpty(tag) || tag.Length > MaxTagLength || char.IsWhiteSpace(tag[0]) || char.IsWhiteSpace(tag[^1]))
                {
                    throw new ArgumentException(string.Format(CultureInfo.InvariantCulture, AbstractionsConstants.Messages.TagInvalid, MaxTagLength), paramName);
                }
            }

            // Duplicates collapse, so only a list longer than the limit needs counting.
            if (tags.Count > MaxTags && HasTooMany(new HashSet<string>(tags, StringComparer.Ordinal)))
            {
                throw new ArgumentException(string.Format(CultureInfo.InvariantCulture, AbstractionsConstants.Messages.TooManyTags, MaxTags), paramName);
            }
        }

        if (TimeToLive is { } ttl && ttl != Timeout.InfiniteTimeSpan && ttl <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(paramName, ttl, AbstractionsConstants.Messages.TimeToLiveInvalid);
        }
    }

    // The tags of sources have a limit of their own, so an answer with many sources can still carry every tag of the caller.
    internal static bool HasTooMany(IReadOnlyCollection<string> distinctTags)
    {
        int ofSources = distinctTags.Count(tag => tag.StartsWith(AbstractionsConstants.Sources.TagPrefix, StringComparison.Ordinal));
        return distinctTags.Count - ofSources > MaxTags || ofSources > AbstractionsConstants.Limits.MaxSources;
    }
}
