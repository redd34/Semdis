using BenchmarkDotNet.Attributes;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.Benchmarks.Configuration;
using Semdis.Benchmarks.Constants;
using Semdis.Benchmarks.Data;
using Semdis.InMemory;

namespace Semdis.Benchmarks.Lookups;

/// <summary>Exact-match lookups in a store of 10,000 entries with 1536-dimension vectors.</summary>
[Config(typeof(LookupBenchmarkConfig))]
public class ExactMatchBenchmarks
{
    private InMemoryStore _store = null!;
    private CacheScope _scope = null!;
    private string _hitQuestion = null!;

    [GlobalSetup]
    public void Setup()
    {
        _scope = SyntheticCorpus.CreateScope();
        _store = new InMemoryStore(new InMemoryStoreOptions { SimilarityThreshold = BenchmarkConstants.Corpus.Threshold });
        float[][] vectors = SyntheticCorpus.CreateVectors(BenchmarkConstants.Corpus.EntryCount);
        var response = new CachedResponse(BenchmarkConstants.Corpus.ResponseText);
        for (int i = 0; i < vectors.Length; i++)
        {
            _store.Store(_scope, SyntheticCorpus.Question(i), response, vectors[i]);
        }

        _hitQuestion = SyntheticCorpus.Question(BenchmarkConstants.Probes.ProbeIndex);

        BenchmarkChecks.ExpectHit(nameof(ExactHit), ExactHit());
        BenchmarkChecks.ExpectMiss(nameof(ExactMiss), ExactMiss());
    }

    [Benchmark(Baseline = true)]
    public CacheLookupResult ExactHit() => _store.FindExact(_scope, _hitQuestion);

    [Benchmark]
    public CacheLookupResult ExactMiss() => _store.FindExact(_scope, BenchmarkConstants.Corpus.MissQuestion);
}
