using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Numerics;
using System.Text.Json;
using Semdis.Dashboard.Constants;

namespace Semdis.Dashboard.Collection;

/// <summary>Every series of one instrument. Finding the series of a measurement takes no lock and allocates nothing.</summary>
internal sealed class InstrumentSeries
{
    private readonly ConcurrentDictionary<int, MetricSeries> _series = new(); // by hash; series that share a hash form a chain
    private readonly Lock _adding = new();
    private readonly SeriesBudget _budget;
    private readonly string _name;
    private readonly string? _unit;
    private readonly string _kind;
    private readonly double[]? _bounds;
    private readonly bool _isAdditive;
    private int _count;
    private int _reserved; // room kept from the previous reading

    private InstrumentSeries(Instrument instrument, string kind, bool isAdditive, SeriesBudget budget)
    {
        _name = instrument.Name;
        _unit = instrument.Unit;
        _kind = kind;
        _isAdditive = isAdditive;
        _bounds = string.Equals(kind, DashboardConstants.Feed.Histogram, StringComparison.Ordinal) ? BoundsOf(instrument) : null;
        _budget = budget;
        IsObservable = instrument.IsObservable;
    }

    /// <summary>Gets a value indicating whether the values are read on demand, so they are replaced by every reading.</summary>
    public bool IsObservable { get; }

    /// <summary>Creates the series of an instrument.</summary>
    /// <param name="instrument">The instrument. It is not kept.</param>
    /// <param name="budget">The shared limit.</param>
    /// <returns>The series, or <see langword="null"/> for a kind of instrument this version does not know.</returns>
    public static InstrumentSeries? TryCreate(Instrument instrument, SeriesBudget budget)
    {
        Type type = instrument.GetType();
        Type? definition = type.IsGenericType ? type.GetGenericTypeDefinition() : null;
        if (definition == typeof(Counter<>))
        {
            return new InstrumentSeries(instrument, DashboardConstants.Feed.Counter, isAdditive: true, budget);
        }

        if (definition == typeof(ObservableCounter<>))
        {
            return new InstrumentSeries(instrument, DashboardConstants.Feed.Counter, isAdditive: false, budget);
        }

        if (definition == typeof(UpDownCounter<>))
        {
            return new InstrumentSeries(instrument, DashboardConstants.Feed.UpDownCounter, isAdditive: true, budget);
        }

        if (definition == typeof(ObservableUpDownCounter<>))
        {
            return new InstrumentSeries(instrument, DashboardConstants.Feed.UpDownCounter, isAdditive: false, budget);
        }

        if (definition == typeof(Gauge<>) || definition == typeof(ObservableGauge<>))
        {
            return new InstrumentSeries(instrument, DashboardConstants.Feed.Gauge, isAdditive: false, budget);
        }

        return definition == typeof(Histogram<>) ? new InstrumentSeries(instrument, DashboardConstants.Feed.Histogram, isAdditive: true, budget) : null;
    }

    /// <summary>
    /// Returns whether another instrument with this name means the same thing. If not, sharing the series would mix, for example, totals that
    /// are added up with totals that are replaced.
    /// </summary>
    /// <param name="other">The series that the other instrument would get.</param>
    /// <returns><see langword="true"/> when kind, unit and buckets are the same.</returns>
    public bool IsCompatibleWith(InstrumentSeries other) =>
        string.Equals(_kind, other._kind, StringComparison.Ordinal)
        && string.Equals(_unit, other._unit, StringComparison.Ordinal)
        && IsObservable == other.IsObservable
        && _bounds.AsSpan().SequenceEqual(other._bounds);

    /// <summary>Gets a hash of all that <see cref="IsCompatibleWith"/> compares, and the name, to tell refused instruments apart.</summary>
    /// <returns>The hash.</returns>
    public int Identity()
    {
        var hash = new HashCode();
        hash.Add(_name, StringComparer.Ordinal);
        hash.Add(_kind, StringComparer.Ordinal);
        hash.Add(_unit, StringComparer.Ordinal);
        hash.Add(IsObservable);
        foreach (double bound in _bounds.AsSpan())
        {
            hash.Add(bound);
        }

        return hash.ToHashCode();
    }

    /// <summary>Records one measurement. It is dropped when its series is new and there is no room.</summary>
    /// <param name="value">The value.</param>
    /// <param name="tags">The tags.</param>
    public void Record(double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        if (!double.IsFinite(value) || FindOrAdd(tags) is not { } series)
        {
            return;
        }

        if (_bounds is not null)
        {
            series.Observe(value);
        }
        else if (_isAdditive)
        {
            series.Add(value);
        }
        else
        {
            series.Set(value);
        }
    }

    /// <summary>
    /// Lets every series go, before a new reading of an observable instrument, so what is no longer reported disappears. Their room stays
    /// reserved until <see cref="EndReading"/>, or traffic on other threads could take it during the reading.
    /// </summary>
    public void BeginReading()
    {
        lock (_adding)
        {
            _series.Clear();
            _reserved += _count;
            _count = 0;
        }
    }

    /// <summary>Gives back the room that the new reading did not need.</summary>
    public void EndReading()
    {
        lock (_adding)
        {
            _budget.Return(_reserved);
            _reserved = 0;
        }
    }

    /// <summary>Writes the instrument and its series as one JSON object.</summary>
    /// <param name="writer">Where to write.</param>
    public void Write(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();
        writer.WriteString(DashboardConstants.Feed.Name, _name);
        writer.WriteString(DashboardConstants.Feed.Kind, _kind);
        writer.WriteString(DashboardConstants.Feed.Unit, _unit);
        writer.WriteStartArray(DashboardConstants.Feed.Series);
        foreach ((_, MetricSeries head) in _series)
        {
            for (MetricSeries? series = head; series is not null; series = series.Next)
            {
                series.Write(writer);
            }
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static MetricSeries? Find(MetricSeries? head, ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        MetricSeries? series = head;
        while (series is not null && !series.Matches(tags))
        {
            series = series.Next;
        }

        return series;
    }

    private static double[] BoundsOf(Instrument instrument) => instrument switch
    {
        Histogram<double> histogram => BoundsOf(histogram.Advice),
        Histogram<float> histogram => BoundsOf(histogram.Advice),
        Histogram<decimal> histogram => BoundsOf(histogram.Advice),
        Histogram<long> histogram => BoundsOf(histogram.Advice),
        Histogram<int> histogram => BoundsOf(histogram.Advice),
        Histogram<short> histogram => BoundsOf(histogram.Advice),
        Histogram<byte> histogram => BoundsOf(histogram.Advice),
        _ => DashboardConstants.Histograms.DefaultBounds,
    };

    private static double[] BoundsOf<T>(InstrumentAdvice<T>? advice)
        where T : struct, INumber<T> =>
        advice?.HistogramBucketBoundaries is { Count: > 0 } bounds ? [.. bounds.Select(double.CreateChecked)] : DashboardConstants.Histograms.DefaultBounds;

    private MetricSeries? FindOrAdd(ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        int hash = MetricSeries.Hash(tags);
        if (Find(_series.GetValueOrDefault(hash), tags) is { } known)
        {
            return known;
        }

        int identity = HashCode.Combine(_name, MetricSeries.Identity(tags));
        if (!IsObservable && _budget.IsDropped(identity))
        {
            return null;
        }

        lock (_adding)
        {
            MetricSeries? head = _series.GetValueOrDefault(hash);
            if (Find(head, tags) is { } added)
            {
                return added;
            }

            if (_reserved > 0)
            {
                _reserved--;
            }
            else if (!_budget.TryTake(identity))
            {
                return null;
            }

            var series = new MetricSeries(tags, _bounds, head);
            _series[hash] = series;
            _count++;
            return series;
        }
    }
}
