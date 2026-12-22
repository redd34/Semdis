using System.Runtime.CompilerServices;
using Semdis.Abstractions.Stores;
using Semdis.Telemetry;

namespace Semdis.Tests.Metrics;

/// <summary>Entry count, size and limits: who reports them, how caches with one name add up, and what a slow or failing store does.</summary>
[Collection(MetricsGroup.Name)]
public sealed class SizeGaugeTests : IDisposable
{
    private const StoreCapabilities Sized = StoreCapabilities.Baseline | StoreCapabilities.SizeLimits;

    private readonly MetricReader _metrics = new();

    public void Dispose() => _metrics.Dispose();

    [Fact]
    public void Caches_That_Share_A_Name_Are_Added_Up_And_A_Limit_Needs_Every_One_Of_Them()
    {
        var first = new MeteredStore(new StubStore { Stats = new StoreStats(3, 300) }, "shared", Sized, Settings(maxEntries: 10, maxBytes: 1_000));
        var second = new MeteredStore(new StubStore { Stats = new StoreStats(4, 400) }, "shared", Sized, Settings(maxEntries: 20, maxBytes: null));

        _metrics.ReadGauges();

        Assert.Equal(["semdis.cache.entries  7", "semdis.cache.entries.limit  30", "semdis.cache.size  700"], _metrics.SeriesOf("shared"));
        GC.KeepAlive(first);
        GC.KeepAlive(second);
    }

    [Fact]
    public void A_Store_Without_SizeLimits_Is_Never_Asked()
    {
        var inner = new StubStore();
        var store = new MeteredStore(inner, "unsized", StoreCapabilities.Baseline, Settings(maxEntries: 10, maxBytes: 10));

        _metrics.ReadGauges();

        Assert.Equal(0, inner.StatsReads);
        Assert.Empty(_metrics.SeriesOf("unsized"));
        GC.KeepAlive(store);
    }

    [Fact]
    public void A_Store_That_Does_Not_Answer_At_Once_Is_Cancelled_And_Never_Asked_Again()
    {
        var gate = new TaskCompletionSource();
        var inner = new StubStore { Behaviour = () => new ValueTask(gate.Task) };
        var store = new MeteredStore(inner, "slow", Sized, Settings(maxEntries: 10, maxBytes: 10));

        _metrics.ReadGauges();
        Assert.True(inner.StatsToken.IsCancellationRequested); // or a slow query would go on for nobody
        gate.SetResult();
        _metrics.ReadGauges();

        Assert.Equal(1, inner.StatsReads);
        Assert.Empty(_metrics.SeriesOf("slow"));
        GC.KeepAlive(store);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_Failing_Store_Reports_Nothing_Until_It_Recovers(bool throws)
    {
        string name = "failing-" + throws; // stores of the other case may not be collected yet, and would be added up
        var inner = new StubStore { Behaviour = () => throws ? throw new TimeoutException() : ValueTask.FromException(new TimeoutException()) };
        var store = new MeteredStore(inner, name, Sized);

        _metrics.ReadGauges();
        Assert.Empty(_metrics.SeriesOf(name));

        inner.Behaviour = static () => ValueTask.CompletedTask;
        _metrics.ReadGauges();
        Assert.Equal(["semdis.cache.entries  3", "semdis.cache.size  300"], _metrics.SeriesOf(name));
        GC.KeepAlive(store);
    }

    [Fact]
    public void Dropped_Caches_Are_Collected()
    {
        WeakReference[] stores = CreateAndDrop(1_000);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.DoesNotContain(stores, s => s.IsAlive);
        _metrics.ReadGauges();
        Assert.Empty(_metrics.SeriesOf("dropped"));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference[] CreateAndDrop(int count) =>
        [.. Enumerable.Range(0, count).Select(_ => new WeakReference(new MeteredStore(new StubStore(), "dropped", Sized)))];

    private static StoreSettings Settings(int? maxEntries, long? maxBytes) => new(0.9f, ExactMatchMode.Normalized, TimeToLive: null, maxEntries, maxBytes, MaxEntryBytes: null);
}
