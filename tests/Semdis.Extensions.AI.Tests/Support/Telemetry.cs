using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;

namespace Semdis.Extensions.AI.Tests.Support;

internal sealed record Measure(string Instrument, double Value, IReadOnlyDictionary<string, object?> Tags)
{
    public string? Tag(string key) => Tags.TryGetValue(key, out object? v) ? Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) : null;
}

/// <summary>Captures every Semdis measurement of one cache name (the meter is static, so tests filter by their unique cache name).</summary>
internal sealed class MetricCapture : IDisposable
{
    private readonly MeterListener _listener = new();
    private readonly List<Measure> _all = [];
    private readonly string _cacheName;

    public MetricCapture(string cacheName)
    {
        _cacheName = cacheName;
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == SemdisChatTelemetry.SourceName)
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<long>(Record);
        _listener.SetMeasurementEventCallback<double>(Record);
        _listener.SetMeasurementEventCallback<int>(Record);
        _listener.Start();
    }

    public IReadOnlyList<Measure> All
    {
        get
        {
            lock (_all)
            {
                return [.. _all];
            }
        }
    }

    public IEnumerable<Measure> Of(string instrument) => All.Where(m => m.Instrument == instrument);

    public double Sum(string instrument, params (string Key, string Value)[] tags) =>
        Of(instrument).Where(m => tags.All(t => m.Tag(t.Key) == t.Value)).Sum(m => m.Value);

    public void Poll() => _listener.RecordObservableInstruments();

    public void Dispose() => _listener.Dispose();

    private void Record<T>(Instrument instrument, T measurement, ReadOnlySpan<KeyValuePair<string, object?>> tags, object? state)
        where T : struct
    {
        var dictionary = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, object?> tag in tags)
        {
            dictionary[tag.Key] = tag.Value;
        }

        if (dictionary.TryGetValue(ChatTags.CacheName, out object? name) && (string?)name == _cacheName)
        {
            lock (_all)
            {
                _all.Add(new Measure(instrument.Name, Convert.ToDouble(measurement, System.Globalization.CultureInfo.InvariantCulture), dictionary));
            }
        }
    }
}

internal sealed class ActivityCapture : IDisposable
{
    private readonly ActivityListener _listener;
    private readonly List<Activity> _activities = [];

    public ActivityCapture(string cacheName)
    {
        _listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == SemdisChatTelemetry.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                lock (_activities)
                {
                    _activities.Add(activity);
                }
            },
        };
        ActivitySource.AddActivityListener(_listener);
        _ = cacheName;
    }

    public IReadOnlyList<Activity> Stopped
    {
        get
        {
            lock (_activities)
            {
                return [.. _activities];
            }
        }
    }

    public void Dispose() => _listener.Dispose();
}

internal sealed class FakeLoggerFactory(FakeLogCollector collector) : ILoggerFactory
{
    public void AddProvider(ILoggerProvider provider)
    {
    }

    public ILogger CreateLogger(string categoryName) => new FakeLogger(collector, categoryName);

    public void Dispose()
    {
    }
}

internal sealed class RecordingObserver : ISemdisChatObserver
{
    private readonly List<ChatCacheOutcome> _outcomes = [];

    public Exception? Throw { get; set; }

    public IReadOnlyList<ChatCacheOutcome> Outcomes
    {
        get
        {
            lock (_outcomes)
            {
                return [.. _outcomes];
            }
        }
    }

    public ChatCacheOutcome Single => Assert.Single(Outcomes);

    public void OnOutcome(in ChatCacheOutcome outcome)
    {
        lock (_outcomes)
        {
            _outcomes.Add(outcome);
        }

        if (Throw is { } ex)
        {
            throw ex;
        }
    }
}

internal sealed class RecordingResolver : ISemdisChatScopeResolver
{
    private int _calls;

    public int Calls => Volatile.Read(ref _calls);

    public Func<ChatRequestView, CancellationToken, ValueTask<ChatScopeResolution>> Resolve { get; set; } =
        (_, _) => new ValueTask<ChatScopeResolution>(ChatScopeResolution.Resolved("tenant-A", "auth-1", "rev-1"));

    public ValueTask<ChatScopeResolution> ResolveAsync(ChatRequestView request, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        return Resolve(request, cancellationToken);
    }
}
