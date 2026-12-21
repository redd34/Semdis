using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;

namespace Semdis.Abstractions.Results;

/// <summary>
/// The outcome of <see cref="ISemdisStore.TryStoreAsync"/>.
/// </summary>
public enum StoreStatus
{
    /// <summary>No outcome: the status of a <see langword="default"/> <see cref="StoreResult"/>. Nothing was stored.</summary>
    None = -1,

    /// <summary>A new entry was added.</summary>
    Stored = 0,

    /// <summary>An entry with the same question in the same scope was replaced.</summary>
    Replaced = 1,

    /// <summary>
    /// The entry's estimated size exceeds the cache's per-entry or total byte limit. Nothing changed.
    /// </summary>
    RejectedTooLarge = 2,

    /// <summary>
    /// The scope was invalidated after <see cref="CacheEntryOptions.ExpectedScopeVersion"/> was read,
    /// so the answer may be stale. Nothing changed.
    /// </summary>
    RejectedStaleScope = 3,
}
