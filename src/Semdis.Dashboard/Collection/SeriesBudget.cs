using Semdis.Dashboard.Constants;

namespace Semdis.Dashboard.Collection;

/// <summary>Shares one limit on the number of series between all instruments, and counts the series that found no room.</summary>
internal sealed class SeriesBudget
{
    private readonly HashSet<int> _dropped = [];
    private int _used;

    /// <summary>Gets how many different series were dropped. It stops at <see cref="DashboardConstants.Limits.MaxDroppedSeriesCounted"/>.</summary>
    public int Dropped
    {
        get
        {
            lock (_dropped)
            {
                return _dropped.Count;
            }
        }
    }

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
        lock (_dropped)
        {
            if (_dropped.Count < DashboardConstants.Limits.MaxDroppedSeriesCounted)
            {
                _dropped.Add(identity);
            }
        }

        return false;
    }

    /// <summary>Gives room back.</summary>
    /// <param name="count">The number of series let go.</param>
    public void Return(int count) => Interlocked.Add(ref _used, -count);
}
