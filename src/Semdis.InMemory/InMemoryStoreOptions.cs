using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Matching;
using Semdis.Abstractions.Results;
using Semdis.InMemory.Constants;

namespace Semdis.InMemory;

/// <summary>
/// Configures a <see cref="InMemoryStore"/>. Values are copied when the cache is constructed.
/// </summary>
public class InMemoryStoreOptions
{
    /// <summary>
    /// Gets the minimum cosine similarity, greater than <c>0</c> and at most <c>1</c>, that the
    /// nearest entry must reach for a semantic lookup to hit. The comparison is inclusive.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Scores within <c>1e-5</c> of <c>1</c> are treated as exactly <c>1</c> to absorb
    /// floating-point rounding, so a threshold of <c>1</c> matches vectors with the same direction.
    /// </para>
    /// <para>
    /// There is no default: an appropriate threshold depends on the embedding model and on the
    /// workload, and must be chosen deliberately.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The value is not a finite number greater than <c>0</c> and at most <c>1</c>.
    /// </exception>
    public required float SimilarityThreshold
    {
        get;
        init
        {
            if (!(value > 0f && value <= 1f))
            {
                throw new ArgumentOutOfRangeException(nameof(SimilarityThreshold), value, InMemoryConstants.Messages.SimilarityThreshold);
            }

            field = value;
        }
    }

    /// <summary>Gets how exact lookups compare question text. The default is <see cref="ExactMatchMode.Normalized"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a defined <see cref="ExactMatchMode"/>.</exception>
    public ExactMatchMode ExactMatch
    {
        get;
        init
        {
            if (!Enum.IsDefined(value))
            {
                throw new ArgumentOutOfRangeException(nameof(ExactMatch), value, InMemoryConstants.Messages.UnknownExactMatchMode);
            }

            field = value;
        }
    } = InMemoryConstants.Defaults.ExactMatch;

    /// <summary>
    /// Gets how long entries live unless <see cref="CacheEntryOptions.TimeToLive"/> overrides it.
    /// <see langword="null"/> or <see cref="Timeout.InfiniteTimeSpan"/> means entries never expire.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is zero or negative (other than infinite).</exception>
    public TimeSpan? TimeToLive
    {
        get;
        init
        {
            if (value is { } ttl && ttl != Timeout.InfiniteTimeSpan && ttl <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(TimeToLive), value, InMemoryConstants.Messages.TimeToLiveInvalid);
            }

            field = value;
        }
    }

    /// <summary>Gets the most entries the cache holds across all scopes. <see langword="null"/> means no limit.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is zero or negative.</exception>
    public int? MaxEntries
    {
        get;
        init
        {
            if (value is <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(MaxEntries), value, InMemoryConstants.Messages.MaxEntriesPositive);
            }

            field = value;
        }
    }

    /// <summary>
    /// Gets the most estimated bytes the cache holds across all scopes. <see langword="null"/> means no
    /// limit. See <see cref="CacheEntry.EstimatedBytes"/> for what is counted.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is zero or negative.</exception>
    public long? MaxBytes
    {
        get;
        init
        {
            if (value is <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(MaxBytes), value, InMemoryConstants.Messages.MaxBytesPositive);
            }

            field = value;
        }
    }

    /// <summary>
    /// Gets the largest estimated size of a single entry. Larger entries are rejected. When
    /// <see langword="null"/>, the limit is <see cref="MaxBytes"/> if that is set. Must not exceed
    /// <see cref="MaxBytes"/>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is zero or negative.</exception>
    public long? MaxEntryBytes
    {
        get;
        init
        {
            if (value is <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(MaxEntryBytes), value, InMemoryConstants.Messages.MaxEntryBytesPositive);
            }

            field = value;
        }
    }

    /// <summary>
    /// Gets the largest share of <see cref="MaxEntries"/> and of <see cref="MaxBytes"/>, whichever are set, that the entries
    /// of one tenant (<see cref="Semdis.Abstractions.Scoping.CacheScope.TenantId"/>, over all its scopes) may hold. A tenant
    /// that goes over it evicts its own entries. <see langword="null"/>, the default, means no limit for each tenant.
    /// </summary>
    /// <remarks>
    /// It is a cap, not a reservation: when the shares of the active tenants add up to more than <c>1</c> they can still fill the
    /// cache, and then entries of every tenant can be evicted. An entry larger than a tenant's share of <see cref="MaxBytes"/> is
    /// rejected as too large. The share needs <see cref="MaxEntries"/> or <see cref="MaxBytes"/>, and must come to at least one
    /// entry of <see cref="MaxEntries"/>; both are checked when the store is constructed.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a number greater than <c>0</c> and at most <c>1</c>.</exception>
    public double? MaxTenantShare
    {
        get;
        init
        {
            if (value is { } share && !(share > 0 && share <= 1))
            {
                throw new ArgumentOutOfRangeException(nameof(MaxTenantShare), value, InMemoryConstants.Messages.MaxTenantShareRange);
            }

            field = value;
        }
    }

    /// <summary>Gets a value indicating whether the sources of an answer are kept with it. When <see langword="false"/> they are dropped, and a list of sources without an answer is refused.</summary>
    public bool KeepSources { get; init; } = true;

    /// <summary>Gets the clock used for expiry. The default is <see cref="TimeProvider.System"/>.</summary>
    /// <exception cref="ArgumentNullException">The value is <see langword="null"/>.</exception>
    public TimeProvider TimeProvider
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value, nameof(TimeProvider));
            field = value;
        }
    } = TimeProvider.System;
}
