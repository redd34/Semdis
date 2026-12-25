using Semdis.Abstractions.Interfaces;

namespace Semdis.Abstractions.Results;

/// <summary>
/// Thrown by <see cref="ISemdisStore.StoreAsync"/> when a rule of the cache, such as its source policy, refuses the entry.
/// <see cref="ISemdisStore.TryStoreAsync"/> reports the same condition as <see cref="StoreStatus.RejectedByPolicy"/> instead.
/// </summary>
public sealed class CacheEntryRefusedException : InvalidOperationException
{
    /// <summary>Initializes a new instance of the <see cref="CacheEntryRefusedException"/> class.</summary>
    public CacheEntryRefusedException()
    {
    }

    /// <summary>Initializes a new instance of the <see cref="CacheEntryRefusedException"/> class.</summary>
    /// <param name="message">The error message.</param>
    public CacheEntryRefusedException(string message)
        : base(message)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="CacheEntryRefusedException"/> class.</summary>
    /// <param name="message">The error message.</param>
    /// <param name="innerException">The exception that caused this one.</param>
    public CacheEntryRefusedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
