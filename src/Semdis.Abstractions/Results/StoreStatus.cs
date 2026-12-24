using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;

namespace Semdis.Abstractions.Results;

/// <summary>
/// The outcome of <see cref="ISemdisStore.TryStoreAsync"/>.
/// </summary>
/// <remarks>
/// A database store may report approximately on writes of one question that run at the same time: two may both report
/// <see cref="Stored"/>, a write that another one replaced at once may never have been readable, and one that was readable for a moment
/// before a newer one replaced it may report <see cref="RejectedStaleScope"/>.
/// </remarks>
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

    /// <summary>The cache's source policy refused the sources of the answer. Nothing changed.</summary>
    RejectedByPolicy = 4,
}
