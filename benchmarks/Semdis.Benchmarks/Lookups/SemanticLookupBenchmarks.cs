using BenchmarkDotNet.Attributes;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.Benchmarks.Configuration;
using Semdis.Benchmarks.Constants;
using Semdis.Benchmarks.Data;
using Semdis.InMemory;

namespace Semdis.Benchmarks.Lookups;

/// <summary>Semantic (vector) lookups: a full scan over 10,000 entries with 1536 dimensions.</summary>
[Config(typeof(LookupBenchmarkConfig))]
public class SemanticLookupBenchmarks
{
    private InMemoryStore _store = null!;
    private CacheScope _scope = null!;
    private float[] _nearVector = null!;
    private float[] _missVector = null!;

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

        _nearVector = SyntheticCorpus.NearVector(vectors[BenchmarkConstants.Probes.ProbeIndex], BenchmarkConstants.Corpus.NearSimilarity);
        _missVector = SyntheticCorpus.CreateMissVector();

        BenchmarkChecks.ExpectHit(nameof(SemanticHit), SemanticHit());
        BenchmarkChecks.ExpectMiss(nameof(SemanticMiss), SemanticMiss());
    }

    [Benchmark(Baseline = true)]
    public CacheLookupResult SemanticHit() => _store.FindSimilar(_scope, _nearVector);

    [Benchmark]
    public CacheLookupResult SemanticMiss() => _store.FindSimilar(_scope, _missVector);
}
