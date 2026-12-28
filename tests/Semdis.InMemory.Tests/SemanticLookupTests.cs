using System.Numerics.Tensors;

namespace Semdis.InMemory.Tests;

public sealed class SemanticLookupTests
{
    [Fact]
    public void FirstWorkingExample_ParaphraseHits_AndIdenticalVectorInOtherScopeMisses()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        CacheEntry stored = cache.Store(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector);

        Assert.False(cache.FindExact(scope, TestData.ReturnParaphrase).IsHit);
        CacheLookupResult paraphrase = cache.FindSimilar(scope, TestData.ReturnParaphraseVector);
        CacheLookupResult otherScope = cache.FindSimilar(TestData.Scope(authorization: "role:guest"), TestData.ReturnVector);

        Assert.True(paraphrase.IsHit);
        Assert.Same(stored, paraphrase.Entry);
        Assert.False(otherScope.IsHit);
    }

    [Fact]
    public void FindSimilar_Paraphrase_ReturnsSemanticHitWithCosineScore()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        cache.Store(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector);
        float expected = TensorPrimitives.CosineSimilarity(TestData.ReturnVector, TestData.ReturnParaphraseVector);

        CacheLookupResult result = cache.FindSimilar(scope, TestData.ReturnParaphraseVector);

        Assert.True(result.IsHit);
        Assert.Equal(CacheMatchKind.Semantic, result.MatchKind);
        Assert.Equal(TestData.ReturnQuestion, result.Entry.Question);
        Assert.Equal(expected, result.Similarity, 5);
        Assert.InRange(result.Similarity, TestData.Threshold, 1f);
    }

    [Fact]
    public void FindSimilar_UnrelatedQuestion_Misses()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        cache.Store(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector);
        Assert.True(TensorPrimitives.CosineSimilarity(TestData.ReturnVector, TestData.UnrelatedVector) < 0.3f);

        ExactLookupTests.AssertMiss(cache.FindSimilar(scope, TestData.UnrelatedVector));
    }

    [Fact]
    public void FindSimilar_IdenticalVector_ScoresOne()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        cache.Store(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector);

        CacheLookupResult result = cache.FindSimilar(scope, TestData.ReturnVector);

        Assert.Equal(CacheMatchKind.Semantic, result.MatchKind);
        Assert.Equal(1f, result.Similarity, 6);
    }

    [Fact]
    public void FindSimilar_QueryScale_DoesNotAffectScore()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        cache.Store(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector);
        float[] scaled = [.. TestData.ReturnParaphraseVector.Select(x => x * 250f)];

        CacheLookupResult unit = cache.FindSimilar(scope, TestData.ReturnParaphraseVector);
        CacheLookupResult large = cache.FindSimilar(scope, scaled);

        Assert.Equal(unit.Similarity, large.Similarity, 5);
    }

    [Theory]
    [InlineData(0, 1, 2)]
    [InlineData(0, 2, 1)]
    [InlineData(1, 0, 2)]
    [InlineData(1, 2, 0)]
    [InlineData(2, 0, 1)]
    [InlineData(2, 1, 0)]
    public void FindSimilar_SeveralCandidatesAboveThreshold_ReturnsHighestScore(int first, int second, int third)
    {
        (string Question, float Cosine)[] candidates = [("close", 0.95f), ("closest", 0.98f), ("near", 0.92f)];
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        foreach (int i in new[] { first, second, third })
        {
            cache.Store(scope, candidates[i].Question, TestData.Answer(candidates[i].Question), TestData.AtCosine(candidates[i].Cosine));
        }

        CacheLookupResult result = cache.FindSimilar(scope, TestData.Axis);

        Assert.True(result.IsHit);
        Assert.Equal("closest", result.Entry.Question);
        Assert.Equal(0.98f, result.Similarity, 5);
    }

    [Fact]
    public void FindSimilar_BestCandidateBelowThreshold_MissesEvenWithOtherEntries()
    {
        InMemoryStore cache = TestData.Cache(threshold: 0.9f);
        CacheScope scope = TestData.Scope();
        cache.Store(scope, "a", TestData.Answer("a"), TestData.AtCosine(0.85f));
        cache.Store(scope, "b", TestData.Answer("b"), TestData.AtCosine(0.5f));
        cache.Store(scope, "c", TestData.Answer("c"), TestData.AtCosine(-0.9f));

        ExactLookupTests.AssertMiss(cache.FindSimilar(scope, TestData.Axis));
    }

    [Fact]
    public void FindSimilar_ScoreEqualToThreshold_Hits_AndJustAboveThreshold_Misses()
    {
        CacheScope scope = TestData.Scope();
        float[] candidate = TestData.AtCosine(0.9f);

        // Measure the exact score this candidate produces, then use it as the threshold.
        InMemoryStore probe = TestData.Cache(threshold: 0.5f);
        probe.Store(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, candidate);
        float score = probe.FindSimilar(scope, TestData.Axis).Similarity;
        Assert.Equal(0.9f, score, 5);

        InMemoryStore atScore = TestData.Cache(threshold: score);
        atScore.Store(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, candidate);
        InMemoryStore aboveScore = TestData.Cache(threshold: MathF.BitIncrement(score));
        aboveScore.Store(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, candidate);

        CacheLookupResult hit = atScore.FindSimilar(scope, TestData.Axis);
        Assert.True(hit.IsHit);
        Assert.Equal(score, hit.Similarity);
        ExactLookupTests.AssertMiss(aboveScore.FindSimilar(scope, TestData.Axis));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(8)]
    [InlineData(384)]
    [InlineData(1536)]
    [InlineData(4096)]
    public void FindSimilar_ThresholdOne_IdenticalVectorsAlwaysHitWithScoreOne(int dimensions)
    {
        // Without rounding tolerance roughly a third of these lookups scored just below 1.
        var random = new Random(dimensions);
        CacheScope scope = TestData.Scope(dimensions: dimensions);
        for (int i = 0; i < 100; i++)
        {
            InMemoryStore cache = TestData.Cache(threshold: 1f);
            float scale = MathF.Pow(10, random.Next(-3, 4));
            float[] vector = new float[dimensions];
            for (int d = 0; d < dimensions; d++)
            {
                vector[d] = ((random.NextSingle() * 2f) - 1f) * scale;
            }

            cache.Store(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, vector);
            CacheLookupResult result = cache.FindSimilar(scope, vector);

            Assert.True(result.IsHit);
            Assert.Equal(1f, result.Similarity);
        }
    }

    [Fact]
    public void FindSimilar_ThresholdOne_DistinctDirectionMisses()
    {
        InMemoryStore cache = TestData.Cache(threshold: 1f);
        CacheScope scope = TestData.Scope();
        cache.Store(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.AtCosine(0.9999f));

        ExactLookupTests.AssertMiss(cache.FindSimilar(scope, TestData.Axis));
    }

    [Fact]
    public void FindCandidates_EntryRefusedByTheGuard_LeavesTheNextOne()
    {
        InMemoryStore cache = TestData.Cache(components: new InMemoryStoreComponents { MatchGuard = new RefuseBestGuard() });
        CacheScope scope = TestData.Scope();
        cache.Store(scope, "best", TestData.ReturnAnswer, TestData.AtCosine(0.99f));
        cache.Store(scope, "second", TestData.ReturnAnswer, TestData.AtCosine(0.95f));

        ExactLookupTests.AssertMiss(cache.FindSimilar(scope, TestData.Axis));
        Assert.Equal("second", Assert.Single(cache.FindCandidates(scope, TestData.Axis, 2, TestData.Threshold)).Entry?.Question);
    }

    [Theory]
    [InlineData(0.95f, true)]
    [InlineData(0.85f, false)]
    public void FindCandidates_OnlyAMatchCountsAsAUse_NotANearMiss(float similarity, bool staysWhenFull)
    {
        InMemoryStore cache = new(new InMemoryStoreOptions { SimilarityThreshold = TestData.Threshold, MaxEntries = 2 });
        CacheScope scope = TestData.Scope();
        cache.Store(scope, "oldest", TestData.ReturnAnswer, TestData.AtCosine(similarity));
        cache.Store(scope, "newer", TestData.ReturnAnswer, TestData.UnrelatedVector);
        Assert.Single(cache.FindCandidates(scope, TestData.Axis, 3, 0.5f));

        cache.Store(scope, "newest", TestData.ReturnAnswer, TestData.UnrelatedVector);

        Assert.Equal(staysWhenFull, cache.FindExact(scope, "oldest").IsHit);
    }

    private sealed class RefuseBestGuard : IMatchGuard
    {
        public bool Accept(in MatchCandidate candidate) => candidate.Entry.Question != "best";
    }
}
