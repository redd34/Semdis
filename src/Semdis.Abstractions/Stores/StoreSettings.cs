using System.Diagnostics.CodeAnalysis;
using Semdis.Abstractions.Constants;
using Semdis.Abstractions.Matching;

namespace Semdis.Abstractions.Stores;

/// <summary>The settings of one cache that a store needs. It lives in Abstractions so a database provider references no other Semdis package.</summary>
/// <param name="SimilarityThreshold">The default minimum cosine similarity, above 0 and at most 1.</param>
/// <param name="ExactMatch">How exact lookups compare question text.</param>
/// <param name="TimeToLive">The default time to live of new entries, or <see langword="null"/> for no expiry.</param>
/// <param name="MaxEntries">The most entries held, or <see langword="null"/> for no limit.</param>
/// <param name="MaxBytes">The most estimated bytes held, or <see langword="null"/> for no limit.</param>
/// <param name="MaxEntryBytes">The largest single entry, or <see langword="null"/> for no limit.</param>
[Experimental(AbstractionsConstants.Diagnostics.ExperimentalId)]
public sealed record StoreSettings(
    float SimilarityThreshold,
    ExactMatchMode ExactMatch,
    TimeSpan? TimeToLive,
    int? MaxEntries,
    long? MaxBytes,
    long? MaxEntryBytes)
{
    /// <summary>
    /// Gets a value indicating whether entries of the cache may have sources (<see cref="Results.CachedResponse.Sources"/>). When it is
    /// <see langword="false"/> no entry has any, so a store need not have a place for them.
    /// </summary>
    public bool KeepSources { get; init; }

    /// <summary>
    /// Gets the largest share of <see cref="MaxEntries"/> and <see cref="MaxBytes"/> that the entries of one tenant may hold, above 0 and
    /// at most 1, or <see langword="null"/> for no limit for each tenant. A tenant over it evicts its own entries.
    /// </summary>
    public double? MaxTenantShare { get; init; }
}
