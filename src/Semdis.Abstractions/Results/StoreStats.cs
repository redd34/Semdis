using Semdis.Abstractions.Interfaces;

namespace Semdis.Abstractions.Results;

/// <summary>What a store holds, as returned by <see cref="ISemdisStore.GetStatsAsync"/>.</summary>
/// <remarks>
/// The in-memory store reports exact counters (exact when no writes are in progress). A remote store may return approximations,
/// such as a planner estimate of the row count, and <c>0</c> bytes when it does not estimate sizes.
/// </remarks>
/// <param name="EntryCount">The number of entries held across all scopes, including expired entries not yet removed.</param>
/// <param name="EstimatedBytes">The estimated bytes held across all scopes.</param>
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
public readonly record struct StoreStats(long EntryCount, long EstimatedBytes);
