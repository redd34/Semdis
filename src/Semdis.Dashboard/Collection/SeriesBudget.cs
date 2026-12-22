using System.Collections.Concurrent;
using Semdis.Dashboard.Constants;

namespace Semdis.Dashboard.Collection;

/// <summary>Shares one limit on the number of series between all instruments, and counts the series that found no room.</summary>
internal sealed class SeriesBudget
{
    private readonly ConcurrentDictionary<int, bool> _dropped = new();
    private int _droppedCount;
    private int _used;

    /// <summary>Gets how many different series were dropped. It stops at <see cref="DashboardConstants.Limits.MaxDroppedSeriesCounted"/>.</summary>
    public int Dropped => Math.Min(Volatile.Read(ref _droppedCount), DashboardConstants.Limits.MaxDroppedSeriesCounted);

    /// <summary>Returns whether a series has no room and is counted already. It takes no lock, so a flood of series does not slow lookups down.</summary>
    /// <param name="identity">A hash of the series.</param>
    /// <returns><see langword="true"/> when there is nothing left to do for it.</returns>
    public bool IsDropped(int identity) =>
        Volatile.Read(ref _used) >= DashboardConstants.Limits.MaxSeries
        && (Volatile.Read(ref _droppedCount) >= DashboardConstants.Limits.MaxDroppedSeriesCounted || _dropped.ContainsKey(identity));

    /// <summary>Takes room for one series.</summary>
    /// <param name="identity">A hash of the series, so a series that is dropped again is counted once.</param>
    /// <returns><see langword="false"/> when there is no room.</returns>
    public bool TryTake(int identity)
    {
        if (Interlocked.Increment(ref _used) <= DashboardConstants.Limits.MaxSeries)
        {
            return true;
        }

        Interlocked.Decrement(ref _used);
        Drop(identity);
        return false;
    }

    /// <summary>Counts something that found no room, once per identity.</summary>
    /// <param name="identity">A hash of the series, or of the instrument when that was refused as a whole.</param>
    public void Drop(int identity)
    {
        if (Volatile.Read(ref _droppedCount) < DashboardConstants.Limits.MaxDroppedSeriesCounted && _dropped.TryAdd(identity, value: true))
        {
            Interlocked.Increment(ref _droppedCount);
        }
    }

    /// <summary>Gives room back.</summary>
    /// <param name="count">The number of series let go.</param>
    public void Return(int count) => Interlocked.Add(ref _used, -count);
}
