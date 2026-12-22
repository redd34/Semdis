using BenchmarkDotNet.Attributes;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.Abstractions.Stores;
using Semdis.Benchmarks.Configuration;
using Semdis.Benchmarks.Constants;
using Semdis.Benchmarks.Data;
using Semdis.Dashboard.Collection;
using Semdis.InMemory;
using Semdis.Telemetry;

namespace Semdis.Benchmarks.Lookups;

/// <summary>What metrics add to an exact hit, the fastest call there is: switched off, on with nobody listening, and on with the dashboard listening.</summary>
#pragma warning disable CA1001 // BenchmarkDotNet calls Cleanup; it does not dispose benchmark classes.
[Config(typeof(LookupBenchmarkConfig))]
public class MetricsOverheadBenchmarks
#pragma warning restore CA1001
{
    private ISemdisStore _store = null!;
    private CacheScope _scope = null!;
    private string _question = null!;
    private MetricsCollector? _collector;

    [GlobalSetup(Target = nameof(NoMetricsAsync))]
    public void SetupNoMetrics() => Setup(metered: false, listening: false);

    [GlobalSetup(Target = nameof(MetricsNobodyListeningAsync))]
    public void SetupNobodyListening() => Setup(metered: true, listening: false);

    [GlobalSetup(Target = nameof(MetricsDashboardListeningAsync))]
    public void SetupDashboardListening() => Setup(metered: true, listening: true);

    [GlobalCleanup]
    public void Cleanup() => _collector?.Dispose();

    [Benchmark(Baseline = true)]
    public ValueTask<CacheLookupResult> NoMetricsAsync() => _store.FindExactAsync(_scope, _question);

    [Benchmark]
    public ValueTask<CacheLookupResult> MetricsNobodyListeningAsync() => _store.FindExactAsync(_scope, _question);

    [Benchmark]
    public ValueTask<CacheLookupResult> MetricsDashboardListeningAsync() => _store.FindExactAsync(_scope, _question);

    private void Setup(bool metered, bool listening)
    {
        _scope = SyntheticCorpus.CreateScope();
        _question = SyntheticCorpus.Question(0);
        var store = new InMemoryStore(new InMemoryStoreOptions { SimilarityThreshold = BenchmarkConstants.Corpus.Threshold });
        store.Store(_scope, _question, new CachedResponse(BenchmarkConstants.Corpus.ResponseText), SyntheticCorpus.CreateVectors(1)[0]);
        _store = metered ? new MeteredStore(store, BenchmarkConstants.Metrics.CacheName, StoreCapabilities.Baseline | StoreCapabilities.SizeLimits) : store;
        if (listening)
        {
            _collector = new MetricsCollector();
            _collector.Start();
        }

        BenchmarkChecks.ExpectHit(nameof(MetricsOverheadBenchmarks), store.FindExact(_scope, _question));
    }
}
