using System.Diagnostics.CodeAnalysis;
using Semdis.InMemory;

namespace Semdis.Tests;

/// <summary>A user-supplied eviction policy that delegates to CLOCK and counts additions.</summary>
internal sealed class CountingEvictionPolicy : IEvictionPolicy
{
    private readonly ClockEvictionPolicy _inner = new();

    public int Added { get; private set; }

    public bool ObservesAccess => false;

    public int Length => _inner.Length;

    public void OnAdded(CacheEntry entry, int liveCount)
    {
        Added++;
        _inner.OnAdded(entry, liveCount);
    }

    public void OnAccessed(CacheEntry entry) => _inner.OnAccessed(entry);

    public bool TryTakeVictim(ref CacheEntry? justAdded, ref int reprieveBudget, [NotNullWhen(true)] out CacheEntry? victim) =>
        _inner.TryTakeVictim(ref justAdded, ref reprieveBudget, out victim);

    public void Compact() => _inner.Compact();
}
