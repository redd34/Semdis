using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Semdis.Abstractions.Results;
using Semdis.Constants;

namespace Semdis.Telemetry;

/// <summary>
/// The metrics every cache emits once <c>AddMetrics()</c> is on, and <c>semdis.cache.fallbacks</c>, which needs no <c>AddMetrics()</c>.
/// Subscribe with <c>AddMeter("Semdis")</c>, the same name the chat middleware uses.
/// There are no exporters and no network calls, and no question, answer, vector, tenant or scope value appears in any tag.
/// </summary>
public static class SemdisCacheTelemetry
{
    /// <summary>The name of the <see cref="System.Diagnostics.Metrics.Meter"/>.</summary>
    public const string SourceName = SemdisConstants.Telemetry.MeterName;

    internal static readonly Meter Meter = new(SourceName, typeof(SemdisCacheTelemetry).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);

    private static readonly Counter<long> s_lookups = Meter.CreateCounter<long>(SemdisConstants.Telemetry.Metrics.Lookups, SemdisConstants.Telemetry.Units.Lookup, SemdisConstants.Telemetry.Descriptions.Lookups);

    private static readonly Histogram<double> s_lookupDuration = CreateDuration(SemdisConstants.Telemetry.Metrics.LookupDuration, SemdisConstants.Telemetry.Descriptions.LookupDuration);

    private static readonly Counter<long> s_writes = Meter.CreateCounter<long>(SemdisConstants.Telemetry.Metrics.Writes, SemdisConstants.Telemetry.Units.Write, SemdisConstants.Telemetry.Descriptions.Writes);

    private static readonly Histogram<double> s_writeDuration = CreateDuration(SemdisConstants.Telemetry.Metrics.WriteDuration, SemdisConstants.Telemetry.Descriptions.WriteDuration);

    private static readonly Counter<long> s_removals = Meter.CreateCounter<long>(SemdisConstants.Telemetry.Metrics.Removals, SemdisConstants.Telemetry.Units.Entry, SemdisConstants.Telemetry.Descriptions.Removals);

    private static readonly Counter<long> s_errors = Meter.CreateCounter<long>(SemdisConstants.Telemetry.Metrics.Errors, SemdisConstants.Telemetry.Units.Error, SemdisConstants.Telemetry.Descriptions.Errors);

    private static readonly Counter<long> s_fallbacks = Meter.CreateCounter<long>(SemdisConstants.Telemetry.Metrics.Fallbacks, SemdisConstants.Telemetry.Units.Failure, SemdisConstants.Telemetry.Descriptions.Fallbacks);

    // Weak keys: the meter lives as long as the process, and must not keep a dropped cache alive.
    private static readonly ConditionalWeakTable<MeteredStore, object> s_stores = [];

    static SemdisCacheTelemetry()
    {
        CreateGauge(SemdisConstants.Telemetry.Metrics.Entries, SemdisConstants.Telemetry.Units.Entry, SemdisConstants.Telemetry.Descriptions.Entries, static (store, stats) => stats.EntryCount);
        CreateGauge(SemdisConstants.Telemetry.Metrics.Size, SemdisConstants.Telemetry.Units.Bytes, SemdisConstants.Telemetry.Descriptions.Size, static (store, stats) => stats.EstimatedBytes);
        CreateGauge(SemdisConstants.Telemetry.Metrics.EntriesLimit, SemdisConstants.Telemetry.Units.Entry, SemdisConstants.Telemetry.Descriptions.EntriesLimit, static (store, _) => store.MaxEntries);
        CreateGauge(SemdisConstants.Telemetry.Metrics.SizeLimit, SemdisConstants.Telemetry.Units.Bytes, SemdisConstants.Telemetry.Descriptions.SizeLimit, static (store, _) => store.MaxBytes);
    }

    internal static bool LookupsObserved => s_lookups.Enabled || s_lookupDuration.Enabled || s_errors.Enabled;

    internal static void Track(MeteredStore store) => s_stores.Add(store, string.Empty);

    internal static void RecordLookup(string cacheName, string stage, string result, long start)
    {
        KeyValuePair<string, object?> cache = CacheTag(cacheName);
        var stageTag = new KeyValuePair<string, object?>(SemdisConstants.Telemetry.Tags.Stage, stage);
        var resultTag = new KeyValuePair<string, object?>(SemdisConstants.Telemetry.Tags.Result, result);
        s_lookupDuration.Record(Stopwatch.GetElapsedTime(start).TotalSeconds, cache, stageTag, resultTag);
        s_lookups.Add(1, cache, stageTag, resultTag);
    }

    internal static void RecordWrite(string cacheName, string result, long start, string? reason = null)
    {
        KeyValuePair<string, object?> cache = CacheTag(cacheName);
        var resultTag = new KeyValuePair<string, object?>(SemdisConstants.Telemetry.Tags.Result, result);
        s_writeDuration.Record(Stopwatch.GetElapsedTime(start).TotalSeconds, cache, resultTag);
        if (reason is null)
        {
            s_writes.Add(1, cache, resultTag);
        }
        else
        {
            s_writes.Add(1, cache, resultTag, new KeyValuePair<string, object?>(SemdisConstants.Telemetry.Tags.Reason, reason));
        }
    }

    internal static void RecordRemovals(string cacheName, string reason, int count)
    {
        if (count > 0)
        {
            s_removals.Add(count, CacheTag(cacheName), new KeyValuePair<string, object?>(SemdisConstants.Telemetry.Tags.Reason, reason));
        }
    }

    internal static void RecordError(string cacheName, string operation, Exception exception) => RecordFailure(s_errors, cacheName, operation, exception);

    // Not part of AddMetrics(): it costs nothing while the cache works, and an outage that nobody is told about would only show on the bill.
    internal static void RecordFallback(string cacheName, string operation, Exception exception) => RecordFailure(s_fallbacks, cacheName, operation, exception);

    private static void RecordFailure(Counter<long> counter, string cacheName, string operation, Exception exception) => counter.Add(
        1,
        CacheTag(cacheName),
        new KeyValuePair<string, object?>(SemdisConstants.Telemetry.Tags.Operation, operation),
        new KeyValuePair<string, object?>(SemdisConstants.Telemetry.Tags.ErrorType, exception.GetType().Name));

    private static KeyValuePair<string, object?> CacheTag(string cacheName) => new(SemdisConstants.Telemetry.Tags.CacheName, cacheName);

    private static Histogram<double> CreateDuration(string name, string description) =>
        Meter.CreateHistogram(name, SemdisConstants.Telemetry.Units.Seconds, description, advice: new InstrumentAdvice<double> { HistogramBucketBoundaries = SemdisConstants.Telemetry.DurationBuckets });

    private static void CreateGauge(string name, string unit, string description, Func<MeteredStore, StoreStats, long?> read) =>
        Meter.CreateObservableGauge(name, () => Observe(read), unit, description);

    // Live caches that share a name are added up. A name is left out when any of its caches has no value: a partial sum would mislead.
    private static List<Measurement<long>> Observe(Func<MeteredStore, StoreStats, long?> read)
    {
        var totals = new Dictionary<string, long?>(StringComparer.Ordinal);
        foreach ((MeteredStore store, _) in s_stores)
        {
            long? value = store.TryReadStats(out StoreStats stats) ? read(store, stats) : null;
            totals[store.CacheName] = totals.TryGetValue(store.CacheName, out long? total) ? total + value : value;
        }

        var measurements = new List<Measurement<long>>(totals.Count);
        foreach ((string cacheName, long? total) in totals)
        {
            if (total is { } value)
            {
                measurements.Add(new Measurement<long>(value, CacheTag(cacheName)));
            }
        }

        return measurements;
    }
}
