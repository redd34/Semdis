using System.Diagnostics.CodeAnalysis;
using Semdis.Abstractions.Interfaces;

namespace Semdis.Abstractions.Results;

/// <summary>
/// The result of <see cref="ISemdisStore.TryStoreAsync"/>. A store builds it with <see cref="Stored"/>, <see cref="Replaced"/>,
/// <see cref="RejectedTooLarge"/>, <see cref="RejectedStaleScope"/> or <see cref="RejectedByPolicy"/>.
/// </summary>
/// <remarks>
/// The <see langword="default"/> value is not a success: its <see cref="Status"/> is <see cref="StoreStatus.None"/> and
/// <see cref="IsStored"/> is <see langword="false"/>.
/// </remarks>
public readonly struct StoreResult
{
    // Status + 1, so that default(StoreResult) reads as StoreStatus.None (-1) instead of StoreStatus.Stored (0).
    private readonly int _statusPlusOne;

    internal StoreResult(StoreStatus status, CacheEntry? entry, long estimatedBytes)
    {
        _statusPlusOne = (int)status + 1;
        Entry = entry;
        EstimatedBytes = estimatedBytes;
    }

    /// <summary>Gets what happened.</summary>
    public StoreStatus Status => (StoreStatus)(_statusPlusOne - 1);

    /// <summary>Gets the stored entry when <see cref="IsStored"/> is <see langword="true"/>; otherwise <see langword="null"/>.</summary>
    public CacheEntry? Entry { get; }

    /// <summary>Gets the estimated size, in bytes, of the entry this call tried to store; <c>0</c> when the store does not estimate sizes.</summary>
    public long EstimatedBytes { get; }

    /// <summary>Gets a short code that says more about a rejection, such as which limit an entry is over; <see langword="null"/> when there is no more to say.</summary>
    public string? Reason { get; init; }

    /// <summary>Gets a value indicating whether the entry was stored or replaced an existing one.</summary>
    [MemberNotNullWhen(true, nameof(Entry))]
    public bool IsStored => Entry is not null;

    /// <summary>Creates the result of a store that added a new entry.</summary>
    /// <param name="entry">The new entry.</param>
    /// <param name="estimatedBytes">The entry's estimated size in bytes, or <c>0</c> when the store does not estimate sizes.</param>
    /// <returns>A result with <see cref="StoreStatus.Stored"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="entry"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="estimatedBytes"/> is negative.</exception>
    public static StoreResult Stored(CacheEntry entry, long estimatedBytes = 0) => Success(StoreStatus.Stored, entry, estimatedBytes);

    /// <summary>Creates the result of a store that replaced the entry with the same question in the same scope.</summary>
    /// <param name="entry">The new entry.</param>
    /// <param name="estimatedBytes">The entry's estimated size in bytes, or <c>0</c> when the store does not estimate sizes.</param>
    /// <returns>A result with <see cref="StoreStatus.Replaced"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="entry"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="estimatedBytes"/> is negative.</exception>
    public static StoreResult Replaced(CacheEntry entry, long estimatedBytes = 0) => Success(StoreStatus.Replaced, entry, estimatedBytes);

    /// <summary>Creates the result of a store that refused an entry larger than its limit. Nothing changed.</summary>
    /// <param name="estimatedBytes">The rejected entry's estimated size in bytes.</param>
    /// <returns>A result with <see cref="StoreStatus.RejectedTooLarge"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="estimatedBytes"/> is negative.</exception>
    public static StoreResult RejectedTooLarge(long estimatedBytes) => Rejection(StoreStatus.RejectedTooLarge, estimatedBytes);

    /// <summary>
    /// Creates the result of a store that refused an entry because the scope was invalidated after the expected version was read.
    /// Nothing changed.
    /// </summary>
    /// <param name="estimatedBytes">The rejected entry's estimated size in bytes, or <c>0</c> when the store does not estimate sizes.</param>
    /// <returns>A result with <see cref="StoreStatus.RejectedStaleScope"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="estimatedBytes"/> is negative.</exception>
    public static StoreResult RejectedStaleScope(long estimatedBytes = 0) => Rejection(StoreStatus.RejectedStaleScope, estimatedBytes);

    /// <summary>Creates the result of an entry that the cache's source policy refused. Nothing changed.</summary>
    /// <param name="reason">A short code that explains the refusal, or <see langword="null"/>.</param>
    /// <returns>A result with <see cref="StoreStatus.RejectedByPolicy"/>.</returns>
    public static StoreResult RejectedByPolicy(string? reason = null) => Rejection(StoreStatus.RejectedByPolicy, 0) with { Reason = reason };

    private static StoreResult Success(StoreStatus status, CacheEntry entry, long estimatedBytes)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentOutOfRangeException.ThrowIfNegative(estimatedBytes);
        return new StoreResult(status, entry, estimatedBytes);
    }

    private static StoreResult Rejection(StoreStatus status, long estimatedBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(estimatedBytes);
        return new StoreResult(status, null, estimatedBytes);
    }
}
