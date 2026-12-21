using System.Globalization;
using Semdis.Abstractions.Constants;
using Semdis.Abstractions.Interfaces;

namespace Semdis.Abstractions.Results;

/// <summary>
/// Thrown by <see cref="ISemdisStore.StoreAsync"/> when an entry is larger than the cache's per-entry or
/// total byte limit. <see cref="ISemdisStore.TryStoreAsync"/> reports the same condition as
/// <see cref="StoreStatus.RejectedTooLarge"/> instead.
/// </summary>
public sealed class CacheEntryTooLargeException : InvalidOperationException
{
    /// <summary>Initializes a new instance of the <see cref="CacheEntryTooLargeException"/> class.</summary>
    public CacheEntryTooLargeException()
    {
    }

    /// <summary>Initializes a new instance of the <see cref="CacheEntryTooLargeException"/> class.</summary>
    /// <param name="message">The error message.</param>
    public CacheEntryTooLargeException(string message)
        : base(message)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="CacheEntryTooLargeException"/> class.</summary>
    /// <param name="message">The error message.</param>
    /// <param name="innerException">The exception that caused this one.</param>
    public CacheEntryTooLargeException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="CacheEntryTooLargeException"/> class with the standard message.</summary>
    /// <param name="estimatedBytes">The estimated size of the rejected entry, in bytes.</param>
    /// <param name="limitBytes">The limit the entry exceeded, in bytes.</param>
    public CacheEntryTooLargeException(long estimatedBytes, long limitBytes)
        : base(string.Format(CultureInfo.CurrentCulture, AbstractionsConstants.Messages.EntryTooLarge, estimatedBytes, limitBytes))
    {
        EstimatedBytes = estimatedBytes;
        LimitBytes = limitBytes;
    }

    /// <summary>Gets the estimated size of the rejected entry, in bytes.</summary>
    public long EstimatedBytes { get; }

    /// <summary>Gets the limit the entry exceeded, in bytes.</summary>
    public long LimitBytes { get; }
}
