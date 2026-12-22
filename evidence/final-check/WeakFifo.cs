using System.Diagnostics.CodeAnalysis;
using Semdis.Abstractions.Eviction;
using Semdis.Abstractions.Results;

public sealed class WeakFifo : EvictionPolicyBase
{
    private readonly Lock _gate = new();
    private Queue<WeakReference<CacheEntry>> _queue = new();
    public override int Length { get { lock (_gate) { return _queue.Count; } } }
    public override void OnAdded(CacheEntry entry, int liveCount)
    {
        lock (_gate) { _queue.Enqueue(new(entry)); if (_queue.Count > 2 * liveCount + 16) Rebuild(); }
    }
    public override bool TryTakeVictim(ref CacheEntry? justAdded, ref int reprieveBudget, [NotNullWhen(true)] out CacheEntry? victim)
    {
        lock (_gate) { while (_queue.TryDequeue(out var w)) { if (w.TryGetTarget(out victim) && !victim.IsRemoved) return true; } }
        victim = null; return false;
    }
    public override void Compact() { lock (_gate) { Rebuild(); } }
    private void Rebuild() => _queue = new(_queue.Where(w => w.TryGetTarget(out var e) && !e.IsRemoved));
}
