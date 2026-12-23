using System.ComponentModel.DataAnnotations;
using Semdis.Constants;

namespace Semdis;

/// <summary>Settings of the background removal of expired entries, turned on with <c>AddSweeper()</c>. Read once per cache, when it is created.</summary>
public class SemdisSweeperOptions
{
    /// <summary>
    /// Gets or sets the time between two sweeps of a cache, from 1 second to 49 days. Default 5 minutes. The first sweep runs one interval
    /// after the cache is created. A sweep that takes longer than this delays the next one; two sweeps of one cache never overlap.
    /// </summary>
    [Range(typeof(TimeSpan), SemdisConstants.Limits.MinSweepInterval, SemdisConstants.Limits.MaxSweepInterval, ParseLimitsInInvariantCulture = true)]
    public TimeSpan Interval { get; set; } = SemdisConstants.Defaults.SweepInterval;

    /// <summary>
    /// Gets or sets what to call when a sweep fails, with the cache name and the exception, for example to log it. The cache is tried again
    /// after the next interval either way. It runs on a background thread, for several caches at once. What it throws is ignored.
    /// </summary>
    public Action<string, Exception>? OnError { get; set; }
}
