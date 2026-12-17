using System.Diagnostics.CodeAnalysis;
using Semdis.Abstractions.Interfaces;

namespace Semdis.Abstractions.Results;

/// <summary>
/// The result of <see cref="ISemdisStore.TryStore"/>.
/// </summary>
public readonly struct StoreResult
{
    internal StoreResult(StoreStatus status, CacheEntry? entry, long estimatedBytes)
    {
        Status = status;
        Entry = entry;
        EstimatedBytes = estimatedBytes;
    }

    /// <summary>Gets what happened.</summary>
    public StoreStatus Status { get; }

    /// <summary>Gets the stored entry when <see cref="IsStored"/> is <see langword="true"/>; otherwise <see langword="null"/>.</summary>
    public CacheEntry? Entry { get; }

    /// <summary>Gets the estimated size, in bytes, of the entry this call tried to store.</summary>
    public long EstimatedBytes { get; }

    /// <summary>Gets a value indicating whether the entry was stored or replaced an existing one.</summary>
    [MemberNotNullWhen(true, nameof(Entry))]
    public bool IsStored => Entry is not null;
}
