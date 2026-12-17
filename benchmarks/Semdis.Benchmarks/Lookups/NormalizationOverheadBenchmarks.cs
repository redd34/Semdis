using BenchmarkDotNet.Attributes;
using Semdis.Abstractions.Matching;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.Benchmarks.Configuration;
using Semdis.Benchmarks.Constants;
using Semdis.Benchmarks.Data;
using Semdis.InMemory;

namespace Semdis.Benchmarks.Lookups;

/// <summary>Exact lookups with normalized matching against ordinal matching, on the same data.</summary>
[Config(typeof(LookupBenchmarkConfig))]
public class NormalizationOverheadBenchmarks
{
    private InMemoryStore _normalized = null!;
    private InMemoryStore _ordinal = null!;
    private CacheScope _scope = null!;
    private string _cleanQuestion = null!;

    [GlobalSetup]
    public void Setup()
    {
        _scope = SyntheticCorpus.CreateScope();
        _normalized = CreateStore(ExactMatchMode.Normalized);
        _ordinal = CreateStore(ExactMatchMode.Ordinal);
        _cleanQuestion = SyntheticCorpus.Question(BenchmarkConstants.Probes.ProbeIndex);

        BenchmarkChecks.ExpectHit(nameof(OrdinalCleanText), OrdinalCleanText());
        BenchmarkChecks.ExpectHit(nameof(NormalizedCleanText), NormalizedCleanText());
        BenchmarkChecks.ExpectHit(nameof(NormalizedTextNeedingNormalization), NormalizedTextNeedingNormalization());
        BenchmarkChecks.ExpectMiss(nameof(OrdinalMiss), OrdinalMiss());
        BenchmarkChecks.ExpectMiss(nameof(NormalizedMiss), NormalizedMiss());
    }

    [Benchmark(Baseline = true)]
    public CacheLookupResult OrdinalCleanText() => _ordinal.FindExact(_scope, _cleanQuestion);

    [Benchmark]
    public CacheLookupResult NormalizedCleanText() => _normalized.FindExact(_scope, _cleanQuestion);

    [Benchmark]
    public CacheLookupResult NormalizedTextNeedingNormalization() => _normalized.FindExact(_scope, BenchmarkConstants.Probes.QuestionNeedingNormalization);

    [Benchmark]
    public CacheLookupResult OrdinalMiss() => _ordinal.FindExact(_scope, BenchmarkConstants.Corpus.MissQuestion);

    [Benchmark]
    public CacheLookupResult NormalizedMiss() => _normalized.FindExact(_scope, BenchmarkConstants.Corpus.MissQuestion);

    private InMemoryStore CreateStore(ExactMatchMode mode)
    {
        var store = new InMemoryStore(new InMemoryStoreOptions
        {
            SimilarityThreshold = BenchmarkConstants.Corpus.Threshold,
            ExactMatch = mode,
        });
        float[][] vectors = SyntheticCorpus.CreateVectors(BenchmarkConstants.Corpus.EntryCount);
        var response = new CachedResponse(BenchmarkConstants.Corpus.ResponseText);
        for (int i = 0; i < vectors.Length; i++)
        {
            store.Store(_scope, SyntheticCorpus.Question(i), response, vectors[i]);
        }

        return store;
    }
}
