using System.Diagnostics.Metrics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using Semdis.Abstractions.Stores;
using Semdis.Dashboard.Collection;
using Semdis.InMemory;
using Semdis.Telemetry;

namespace Semdis.Dashboard.Tests;

/// <summary>How the collector turns measurements into the feed, for every kind of instrument, and the limits on what it holds.</summary>
public sealed class MetricsCollectorTests : IDisposable
{
    private const int MaxSeries = 2_000;

    private readonly Meter _meter = new("Semdis");
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero));
    private readonly MetricsCollector _collector;

    public MetricsCollectorTests()
    {
        _collector = new MetricsCollector(_time);
        _collector.Start();
    }

    public void Dispose()
    {
        _collector.Dispose();
        _meter.Dispose();
    }

    [Fact]
    public void The_Feed_Describes_The_Instance_And_The_Process()
    {
        _time.Advance(TimeSpan.FromMinutes(5));

        JsonElement first = Feed.Read(_collector).Root;
        JsonElement second = Feed.Read(_collector).Root;

        Assert.Equal(1, first.GetProperty("schema").GetInt32());
        Assert.Equal("2026-12-22T10:05:00Z", first.GetProperty("at").GetString());
        JsonElement instance = first.GetProperty("instance");
        Assert.Equal("2026-12-22T10:00:00Z", instance.GetProperty("startedAt").GetString());
        Assert.Equal(instance.GetProperty("id").GetString(), second.GetProperty("instance").GetProperty("id").GetString());
        Assert.DoesNotContain('+', instance.GetProperty("semdisVersion").GetString()!);
        Assert.True(first.GetProperty("process").GetProperty("heapBytes").GetInt64() > 0);
        Assert.True(first.GetProperty("process").GetProperty("workingSetBytes").GetInt64() > 0);
    }

    [Fact]
    public void Every_Kind_Of_Instrument_Appears_Without_Being_Known()
    {
        _meter.CreateCounter<long>("t.counter", "{x}").Add(2);
        _meter.CreateUpDownCounter<int>("t.updown").Add(-3);
        _meter.CreateGauge<double>("t.gauge").Record(1.5);
        _meter.CreateObservableCounter("t.observable.counter", () => 7L);
        _meter.CreateObservableUpDownCounter("t.observable.updown", () => (short)-8);
        _meter.CreateObservableGauge("t.observable.gauge", () => 9m);
        _meter.CreateHistogram<float>("t.histogram").Record(3);

        _ = Feed.Read(_collector);
        Feed feed = Feed.Read(_collector); // a second reading must not add the observable values up

        Assert.Equal(("counter", 2), KindAndValue("t.counter"));
        Assert.Equal(("updowncounter", -3), KindAndValue("t.updown"));
        Assert.Equal(("gauge", 1.5), KindAndValue("t.gauge"));
        Assert.Equal(("counter", 7), KindAndValue("t.observable.counter"));
        Assert.Equal(("updowncounter", -8), KindAndValue("t.observable.updown"));
        Assert.Equal(("gauge", 9), KindAndValue("t.observable.gauge"));
        Assert.Equal("histogram", feed.Metric("t.histogram").GetProperty("kind").GetString());
        Assert.Equal("{x}", feed.Metric("t.counter").GetProperty("unit").GetString());
        Assert.Equal(JsonValueKind.Null, feed.Metric("t.gauge").GetProperty("unit").ValueKind);

        (string?, double) KindAndValue(string name) => (feed.Metric(name).GetProperty("kind").GetString(), feed.Total(name));
    }

    [Fact]
    public void A_Histogram_Counts_Into_Buckets_That_Include_Their_Upper_Boundary()
    {
        Histogram<double> histogram = _meter.CreateHistogram("t.buckets", "s", advice: new InstrumentAdvice<double> { HistogramBucketBoundaries = [1, 2, 4] });
        foreach (double value in new[] { 0.5, 1, 1.5, 4, 100, double.NaN, double.PositiveInfinity })
        {
            histogram.Record(value);
        }

        JsonElement series = Assert.Single(Feed.Read(_collector).Series("t.buckets"));

        Assert.Equal("[1,2,4]", series.GetProperty("bounds").GetRawText());
        Assert.Equal("[2,1,1,1]", series.GetProperty("counts").GetRawText());
        Assert.Equal(5, series.GetProperty("count").GetInt64());
        Assert.Equal(107, series.GetProperty("sum").GetDouble());
    }

    [Fact]
    public void Series_Are_Told_Apart_By_Tags_In_Any_Order_And_Tag_Values_Become_Text()
    {
        Counter<long> counter = _meter.CreateCounter<long>("t.tags");
        counter.Add(1, Tag("a", "x"), Tag("b", "y"));
        counter.Add(1, Tag("b", "y"), Tag("a", "x"));
        counter.Add(1, Tag("a", "y"), Tag("b", "x")); // the same values under other keys: the hash is equal, the series is not
        counter.Add(1, Tag("a", true), Tag("b", 1.5));
        counter.Add(1, Tag("a", null));

        string[] series = [.. Feed.Read(_collector).Series("t.tags").Select(s => s.GetProperty("tags").GetRawText() + s.GetProperty("value").GetRawText()).Order(StringComparer.Ordinal)];

        Assert.Equal(["""{"a":""}1""", """{"a":"true","b":"1.5"}1""", """{"a":"x","b":"y"}2""", """{"a":"y","b":"x"}1"""], series);
    }

    [Fact]
    public void A_Gauge_Value_That_Is_No_Longer_Reported_Disappears_And_Gives_Its_Room_Back()
    {
        const int perReading = 1_500; // two readings together would pass the limit
        int reading = 0;
        _meter.CreateObservableGauge("t.moving", () =>
        {
            reading++;
            return Enumerable.Range(0, perReading).Select(i => new Measurement<int>(i, Tag("id", (reading * perReading) + i)));
        });

        _ = Feed.Read(_collector);
        Feed second = Feed.Read(_collector);

        Assert.Equal(perReading, second.Series("t.moving").Length);
        Assert.Equal(0, second.Root.GetProperty("droppedSeries").GetInt32());
    }

    [Fact]
    public void A_Gauge_Keeps_Its_Place_When_Traffic_Fills_The_Limit_During_A_Reading()
    {
        Counter<long> counter = _meter.CreateCounter<long>("t.flood");
        bool flood = false;
        _meter.CreateObservableGauge("t.steady", () =>
        {
            for (int i = 0; flood && i < MaxSeries * 2; i++)
            {
                counter.Add(1, Tag("id", i));
            }

            return 5;
        });

        _ = Feed.Read(_collector);
        flood = true;

        Assert.Equal(5, Feed.Read(_collector).Total("t.steady"));
    }

    [Fact]
    public void Instruments_Past_The_Limit_Are_Dropped_And_Counted()
    {
        for (int i = 0; i < 3_000; i++)
        {
            _meter.CreateCounter<long>("t.made-up-" + i).Add(1);
        }

        JsonElement feed = Feed.Read(_collector).Root;

        Assert.Equal(500, feed.GetProperty("metrics").GetArrayLength());
        Assert.InRange(feed.GetProperty("droppedSeries").GetInt32(), 2_500, 3_000);
    }

    [Fact]
    public void An_Instrument_With_The_Name_Of_Another_Kind_Is_Left_Out()
    {
        using var other = new Meter("Semdis");
        using var third = new Meter("Semdis");
        _meter.CreateCounter<long>("t.shared").Add(2);
        other.CreateCounter<int>("t.shared").Add(3); // the same meaning, from another container
        other.CreateObservableCounter("t.shared", () => 100L);
        other.CreateHistogram("t.shared", null, null, null, new InstrumentAdvice<double> { HistogramBucketBoundaries = [1] }).Record(1);
        third.CreateHistogram("t.shared", null, null, null, new InstrumentAdvice<double> { HistogramBucketBoundaries = [2] }).Record(1); // counted apart

        _ = Feed.Read(_collector);
        Feed feed = Feed.Read(_collector);

        Assert.Equal(5, feed.Total("t.shared"));
        Assert.Equal(3, feed.Root.GetProperty("droppedSeries").GetInt32());
    }

    [Fact]
    public void Dropped_Series_That_Differ_Only_In_A_Tag_Key_Are_Told_Apart()
    {
        Counter<long> counter = _meter.CreateCounter<long>("t.keys");
        for (int i = 0; i < MaxSeries + 500; i++)
        {
            counter.Add(1, Tag("key" + i, "same"));
        }

        Assert.InRange(Feed.Read(_collector).Root.GetProperty("droppedSeries").GetInt32(), 490, 540);
    }

    [Fact]
    public void A_Dropped_Cache_Is_Collected_And_Leaves_The_Feed()
    {
        WeakReference store = ShowAndDrop();

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.False(store.IsAlive);
        Assert.DoesNotContain(Feed.Read(_collector).Series("semdis.cache.entries"), IsShortLived);
    }

    [Fact]
    public void Series_Past_The_Limit_Are_Dropped_And_Counted_Once_Each()
    {
        Counter<long> counter = _meter.CreateCounter<long>("t.many");
        for (int round = 0; round < 2; round++)
        {
            for (int i = 0; i < 10_000; i++)
            {
                counter.Add(1, Tag("id", i.ToString(CultureInfo.InvariantCulture)));
            }
        }

        Feed feed = Feed.Read(_collector);

        // Gauges of caches from earlier tests may take a few places or be dropped too, and dropped series are told apart by a 32-bit hash.
        int kept = feed.Series("t.many").Length;
        Assert.InRange(kept, MaxSeries - 20, MaxSeries);
        Assert.Equal(kept * 2, feed.Total("t.many"));
        Assert.InRange(feed.Root.GetProperty("droppedSeries").GetInt32(), 10_000 - MaxSeries - 20, 10_000 - MaxSeries + 40);
    }

    [Fact]
    public void A_Broken_Gauge_Does_Not_Hide_The_Others()
    {
        _meter.CreateObservableGauge<int>("t.broken", int () => throw new TimeoutException());
        _meter.CreateObservableGauge("t.working", () => 4);

        Assert.Equal(4, Feed.Read(_collector).Total("t.working"));
    }

    [Fact]
    public void Other_Meters_Are_Ignored()
    {
        using var other = new Meter("Other");
        other.CreateCounter<long>("t.other").Add(1);

        Assert.DoesNotContain("t.other", Feed.Read(_collector).Names);
    }

    [Fact]
    public void Two_Meters_With_The_Same_Instrument_Share_Its_Series()
    {
        using var second = new Meter("Semdis");
        _meter.CreateCounter<long>("t.shared").Add(1);
        second.CreateCounter<long>("t.shared").Add(2);

        Feed feed = Feed.Read(_collector);

        Assert.Single(feed.Names, "t.shared");
        Assert.Equal(3, feed.Total("t.shared"));
    }

    [Fact]
    public async Task Concurrent_Measurements_Are_All_Counted_While_The_Feed_Is_Read()
    {
        Counter<long> counter = _meter.CreateCounter<long>("t.concurrent");
        Histogram<double> histogram = _meter.CreateHistogram<double>("t.concurrent.histogram");
        Task[] writers =
        [
            .. Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
            {
                for (int i = 0; i < 20_000; i++)
                {
                    counter.Add(1, Tag("id", i % 50));
                    histogram.Record(1);
                }
            })),
        ];
        while (!Task.WhenAll(writers).IsCompleted)
        {
            _ = Feed.Read(_collector);
        }

        await Task.WhenAll(writers);
        Feed feed = Feed.Read(_collector);

        Assert.Equal(160_000, feed.Total("t.concurrent"));
        Assert.Equal(50, feed.Series("t.concurrent").Length);
        JsonElement series = Assert.Single(feed.Series("t.concurrent.histogram"));
        Assert.Equal(160_000, series.GetProperty("count").GetInt64());
        Assert.Equal(160_000, series.GetProperty("sum").GetDouble());
    }

    [Fact]
    public void Recording_Into_A_Known_Series_Allocates_Nothing()
    {
        Counter<long> counter = _meter.CreateCounter<long>("t.allocations");
        Histogram<double> histogram = _meter.CreateHistogram<double>("t.allocations.histogram");
        Record(100);

        long before = GC.GetAllocatedBytesForCurrentThread();
        Record(100);

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);

        void Record(int times)
        {
            for (int i = 0; i < times; i++)
            {
                counter.Add(1, Tag("a", "x"), Tag("b", "y"), Tag("c", "z"));
                histogram.Record(0.5, Tag("a", "x"), Tag("b", "y"), Tag("c", "z"));
            }
        }
    }

    private static KeyValuePair<string, object?> Tag(string key, object? value) => new(key, value);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private WeakReference ShowAndDrop()
    {
        var store = new MeteredStore(new InMemoryStore(new InMemoryStoreOptions { SimilarityThreshold = 0.9f }), "short-lived", StoreCapabilities.Baseline | StoreCapabilities.SizeLimits);
        Assert.Contains(Feed.Read(_collector).Series("semdis.cache.entries"), IsShortLived);
        return new WeakReference(store);
    }

    private static bool IsShortLived(JsonElement series) => series.GetProperty("tags").GetProperty("semdis.cache.name").GetString() == "short-lived";
}
