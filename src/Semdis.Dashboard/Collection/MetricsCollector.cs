using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Semdis.Dashboard.Constants;
using Semdis.Dashboard.Hosting;
using Semdis.Dashboard.Interfaces;
using Semdis.Telemetry;

namespace Semdis.Dashboard.Collection;

/// <summary>
/// The default <see cref="IMetricsCollector"/>. It knows no instrument by name: whatever is published on the <c>Semdis</c> meter appears in
/// the feed. It holds at most 2,000 series of at most 500 instruments, and only numbers and tag text, so its memory does not grow with traffic.
/// </summary>
public class MetricsCollector : IMetricsCollector, IDisposable
{
    private static readonly string s_version = SemdisVersion();

    private readonly ConcurrentDictionary<string, InstrumentSeries> _instruments = new(StringComparer.Ordinal);
    private readonly SeriesBudget _budget = new();
    private readonly Lock _reading = new();
    private readonly Lock _publishing = new();
    private readonly TimeProvider _timeProvider;
    private readonly ILogger _logger;
    private readonly MeterListener _listener = new();
    private readonly string _instanceId = Guid.NewGuid().ToString(DashboardConstants.Feed.GuidFormat);
    private DateTimeOffset _startedAt;
    private bool _started;

    /// <summary>Initializes a new instance of the <see cref="MetricsCollector"/> class.</summary>
    /// <param name="timeProvider">The clock, or <see langword="null"/> for the system clock.</param>
    /// <param name="loggerFactory">Creates the logger, or <see langword="null"/> to log nothing.</param>
    public MetricsCollector(TimeProvider? timeProvider = null, ILoggerFactory? loggerFactory = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = loggerFactory?.CreateLogger(DashboardConstants.Logging.Category) ?? NullLogger.Instance;
        _startedAt = _timeProvider.GetUtcNow();
    }

    /// <inheritdoc/>
    public virtual void Start()
    {
        lock (_reading)
        {
            if (_started)
            {
                return;
            }

            _started = true;
            _startedAt = _timeProvider.GetUtcNow();
        }

        _listener.InstrumentPublished = OnInstrumentPublished;
        _listener.SetMeasurementEventCallback<long>(static (_, value, tags, state) => Record(state, value, tags));
        _listener.SetMeasurementEventCallback<double>(static (_, value, tags, state) => Record(state, value, tags));
        _listener.SetMeasurementEventCallback<int>(static (_, value, tags, state) => Record(state, value, tags));
        _listener.SetMeasurementEventCallback<float>(static (_, value, tags, state) => Record(state, value, tags));
        _listener.SetMeasurementEventCallback<decimal>(static (_, value, tags, state) => Record(state, (double)value, tags));
        _listener.SetMeasurementEventCallback<short>(static (_, value, tags, state) => Record(state, value, tags));
        _listener.SetMeasurementEventCallback<byte>(static (_, value, tags, state) => Record(state, value, tags));
        _listener.Start();
    }

    /// <inheritdoc/>
    public virtual void Stop() => _listener.Dispose();

    /// <inheritdoc/>
    public virtual void Write(Utf8JsonWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);

        // One reading at a time: a reading replaces the values of the gauges.
        lock (_reading)
        {
            ReadGauges();
            writer.WriteStartObject();
            writer.WriteNumber(DashboardConstants.Feed.Schema, DashboardConstants.Feed.SchemaVersion);
            WriteInstance(writer);
            writer.WriteString(DashboardConstants.Feed.At, _timeProvider.GetUtcNow().UtcDateTime);
            writer.WriteNumber(DashboardConstants.Feed.DroppedSeries, _budget.Dropped);
            writer.WriteStartObject(DashboardConstants.Feed.Process);
            writer.WriteNumber(DashboardConstants.Feed.HeapBytes, GC.GetTotalMemory(forceFullCollection: false));
            writer.WriteNumber(DashboardConstants.Feed.WorkingSetBytes, Environment.WorkingSet);
            writer.WriteEndObject();
            writer.WriteStartArray(DashboardConstants.Feed.Metrics);
            foreach ((_, InstrumentSeries instrument) in _instruments.OrderBy(static i => i.Key, StringComparer.Ordinal))
            {
                instrument.Write(writer);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Stops listening.</summary>
    /// <param name="disposing"><see langword="true"/> when called from <see cref="Dispose()"/>.</param>
    protected virtual void Dispose(bool disposing)
    {
        if (disposing)
        {
            _listener.Dispose();
        }
    }

    private static void Record(object? state, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags) => ((InstrumentSeries)state!).Record(value, tags);

    private static string SemdisVersion()
    {
        string version = typeof(SemdisCache).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? DashboardConstants.Feed.UnknownVersion;
        int metadata = version.IndexOf(DashboardConstants.Feed.BuildMetadataSeparator, StringComparison.Ordinal);
        return metadata < 0 ? version : version[..metadata];
    }

    // Several meters may publish the same instrument (one per container, say). They share one entry, so the number of entries stays bounded.
    private void OnInstrumentPublished(Instrument instrument, MeterListener listener)
    {
        if (!string.Equals(instrument.Meter.Name, SemdisCacheTelemetry.SourceName, StringComparison.Ordinal))
        {
            return;
        }

        if (FindOrAdd(instrument) is { } series)
        {
            listener.EnableMeasurementEvents(instrument, series);
        }
    }

    private InstrumentSeries? FindOrAdd(Instrument instrument)
    {
        if (InstrumentSeries.TryCreate(instrument, _budget) is not { } created)
        {
            return null;
        }

        lock (_publishing)
        {
            if (_instruments.TryGetValue(instrument.Name, out InstrumentSeries? known))
            {
                if (created.IsCompatibleWith(known))
                {
                    return known;
                }
            }
            else if (_instruments.Count < DashboardConstants.Limits.MaxInstruments)
            {
                return _instruments[instrument.Name] = created;
            }
        }

        // The name means something else already, or there is no room. Without a limit, made-up names would grow the feed for ever.
        _budget.Drop(HashCode.Combine(instrument.Name, instrument.GetType(), instrument.Unit));
        return null;
    }

    private void ReadGauges()
    {
        InstrumentSeries[] observed = [.. _instruments.Values.Where(static i => i.IsObservable)];
        foreach (InstrumentSeries instrument in observed)
        {
            instrument.BeginReading();
        }

        try
        {
            _listener.RecordObservableInstruments();
        }
        catch (AggregateException ex)
        {
            // Every gauge was read; the ones that threw are missing. One broken gauge must not hide the rest.
            DashboardLog.GaugeFailed(_logger, ex.InnerExceptions[0].GetType().Name);
        }

        foreach (InstrumentSeries instrument in observed)
        {
            instrument.EndReading();
        }
    }

    private void WriteInstance(Utf8JsonWriter writer)
    {
        writer.WriteStartObject(DashboardConstants.Feed.Instance);
        writer.WriteString(DashboardConstants.Feed.Id, _instanceId);
        writer.WriteString(DashboardConstants.Feed.StartedAt, _startedAt.UtcDateTime);
        writer.WriteString(DashboardConstants.Feed.SemdisVersion, s_version);
        writer.WriteString(DashboardConstants.Feed.Runtime, RuntimeInformation.FrameworkDescription);
        writer.WriteString(DashboardConstants.Feed.Architecture, RuntimeInformation.ProcessArchitecture.ToString());
        writer.WriteEndObject();
    }
}
