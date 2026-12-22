using BenchmarkDotNet.Attributes;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.Benchmarks.Configuration;
using Semdis.Benchmarks.Constants;
using Semdis.Benchmarks.Data;
using Semdis.InMemory;
using Semdis.InMemory.Indexing;

namespace Semdis.Benchmarks.Lookups;

/// <summary>
/// Semantic (vector) lookups over 10,000 entries with 1536 dimensions, with the flat scan and with the two-step index. The vectors are random,
/// so nothing is near the threshold by chance, which is the best case for two steps; <c>eval/Semdis.Eval --search</c> compares them on real embeddings.
/// </summary>
[Config(typeof(LookupBenchmarkConfig))]
public class SemanticLookupBenchmarks
{
    private InMemoryStore _store = null!;
    private CacheScope _scope = null!;
    private float[] _nearVector = null!;
    private float[] _missVector = null!;

    [Params(false, true)]
    public bool TwoStep { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _scope = SyntheticCorpus.CreateScope();
        _store = new InMemoryStore(
            new InMemoryStoreOptions { SimilarityThreshold = BenchmarkConstants.Corpus.Threshold },
            new InMemoryStoreComponents { VectorIndexFactory = TwoStep ? new TwoStepVectorIndexFactory() : new FlatVectorIndexFactory() });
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
