using System.Diagnostics.CodeAnalysis;
using Semdis.Abstractions.Constants;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;

namespace Semdis.Abstractions.Eviction;

/// <summary>A template for <see cref="IEvictionPolicy"/> implementations that do not observe hits. Override <see cref="ObservesAccess"/> and <see cref="OnAccessed"/> to track access.</summary>
/// <remarks>The locking contract of <see cref="IEvictionPolicy"/> applies to every derived policy.</remarks>
[Experimental(AbstractionsConstants.Diagnostics.ExperimentalId)]
public abstract class EvictionPolicyBase : IEvictionPolicy
{
    /// <inheritdoc />
    public virtual bool ObservesAccess => false;

    /// <inheritdoc />
    public abstract int Length { get; }

    /// <inheritdoc />
    public abstract void OnAdded(CacheEntry entry, int liveCount);

    /// <inheritdoc />
    public virtual void OnAccessed(CacheEntry entry)
    {
    }

    /// <inheritdoc />
    public abstract bool TryTakeVictim(ref CacheEntry? justAdded, ref int reprieveBudget, [NotNullWhen(true)] out CacheEntry? victim);

    /// <inheritdoc />
    public abstract void Compact();
}
