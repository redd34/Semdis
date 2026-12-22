using System.Diagnostics.Metrics;
using System.Globalization;
using Semdis.Telemetry;

namespace Semdis.Tests.Metrics;

/// <summary>Records every measurement on the <c>Semdis</c> meter as text: <c>instrument{tag=value,...}</c>, with its total.</summary>
internal sealed class MetricReader : IDisposable
{
    private readonly MeterListener _listener = new();
    private readonly Dictionary<string, double> _totals = new(StringComparer.Ordinal);

    public MetricReader()
    {
        _listener.InstrumentPublished = static (instrument, listener) =>
        {
            if (instrument.Meter.Name == SemdisCacheTelemetry.SourceName)
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) => Record(instrument, value, tags));
        _listener.SetMeasurementEventCallback<double>((instrument, _, tags, _) => Record(instrument, 1, tags)); // durations: count them
        _listener.Start();
    }

    public IReadOnlyDictionary<string, double> Totals => _totals;

    /// <summary>The recorded series of one cache, without the cache name, in ordinal order.</summary>
    public string[] SeriesOf(string cacheName) =>
        [.. _totals.Where(t => t.Key.Contains("semdis.cache.name=" + cacheName + ";", StringComparison.Ordinal))
            .Select(t => string.Create(CultureInfo.InvariantCulture, $"{t.Key.Replace("semdis.cache.name=" + cacheName + ";", string.Empty, StringComparison.Ordinal)} {t.Value}"))
            .Order(StringComparer.Ordinal)];

    public void ReadGauges() => _listener.RecordObservableInstruments();

    public void Dispose() => _listener.Dispose();

    private void Record(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        string key = instrument.Name + " ";
        foreach (KeyValuePair<string, object?> tag in tags)
        {
            key += $"{tag.Key}={tag.Value};";
        }

        _totals[key] = instrument.IsObservable ? value : _totals.GetValueOrDefault(key) + value;
    }
}
