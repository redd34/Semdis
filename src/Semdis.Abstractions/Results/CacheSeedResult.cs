using Semdis.Abstractions.Interfaces;

namespace Semdis.Abstractions.Results;

/// <summary>The outcome of <see cref="ISemdisScopedCache.SetManyAsync"/>.</summary>
/// <param name="Stored">The entries the store accepted, also those that replaced one. Some may be gone again, if there were more than the cache can hold.</param>
/// <param name="Rejected">The questions whose entry the store refused.</param>
public sealed record CacheSeedResult(int Stored, IReadOnlyList<CacheSeedRejection> Rejected);
