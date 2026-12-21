using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

namespace Semdis.Testing.Tests;

/// <summary>Deliberately broken: keeps counting removed entries in its stats until <c>Compact</c>, as a store that soft-deletes rows and counts them all.</summary>
public class TombstoneCountingStore(ISemdisStore inner) : DelegatingStore(inner)
{
    private long _tombstones;

    public override async ValueTask<StoreStats> GetStatsAsync(CancellationToken cancellationToken = default)
    {
        StoreStats stats = await base.GetStatsAsync(cancellationToken);
        return stats with { EntryCount = stats.EntryCount + Interlocked.Read(ref _tombstones) };
    }

    public override async ValueTask<bool> RemoveAsync(CacheScope scope, Guid entryId, CancellationToken cancellationToken = default)
    {
        bool removed = await base.RemoveAsync(scope, entryId, cancellationToken);
        Interlocked.Add(ref _tombstones, removed ? 1 : 0);
        return removed;
    }

    public override async ValueTask<int> RemoveScopeAsync(CacheScope scope, CancellationToken cancellationToken = default)
        => Tombstone(await base.RemoveScopeAsync(scope, cancellationToken));

    public override async ValueTask<int> RemoveByTagAsync(CacheScope scope, string tag, CancellationToken cancellationToken = default)
        => Tombstone(await base.RemoveByTagAsync(scope, tag, cancellationToken));

    public override async ValueTask<int> CompactAsync(CancellationToken cancellationToken = default)
    {
        int removed = await base.CompactAsync(cancellationToken);
        Interlocked.Exchange(ref _tombstones, 0);
        return removed;
    }

    private int Tombstone(int removed)
    {
        Interlocked.Add(ref _tombstones, removed);
        return removed;
    }
}
