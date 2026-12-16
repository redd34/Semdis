namespace InMemorySemanticCache.Tests;

public sealed class StorageBehaviorTests
{
    [Fact]
    public void EmptyCache_EveryLookupMisses()
    {
        SemanticCache cache = TestData.Cache();
        CacheScope scope = TestData.Scope();

        Assert.Equal(0, cache.Count);
        ExactLookupTests.AssertMiss(cache.FindExact(scope, TestData.ReturnQuestion));
        ExactLookupTests.AssertMiss(cache.FindSimilar(scope, TestData.ReturnVector));
    }

    [Fact]
    public void DefaultLookupResult_IsMiss()
    {
        ExactLookupTests.AssertMiss(default);
        ExactLookupTests.AssertMiss(CacheLookupResult.Miss);
    }

    [Fact]
    public void Store_AssignsUniqueIds()
    {
        SemanticCache cache = TestData.Cache();
        CacheScope scope = TestData.Scope();

        CacheEntry first = cache.Store(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector);
        CacheEntry second = cache.Store(scope, TestData.UnrelatedQuestion, TestData.Answer("9am"), TestData.UnrelatedVector);

        Assert.NotEqual(Guid.Empty, first.Id);
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(2, cache.Count);
    }

    [Fact]
    public void Store_SameQuestionAndScope_ReplacesEntry()
    {
        SemanticCache cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        CacheEntry original = cache.Store(scope, TestData.ReturnQuestion, TestData.Answer("old"), TestData.ReturnVector);

        CacheEntry replacement = cache.Store(TestData.Scope(), TestData.ReturnQuestion, TestData.Answer("new"), TestData.UnrelatedVector);

        Assert.Equal(1, cache.Count);
        Assert.NotEqual(original.Id, replacement.Id);
        Assert.Same(replacement, cache.FindExact(scope, TestData.ReturnQuestion).Entry);

        // The replaced vector is gone from semantic search; only the new one is matched.
        Assert.False(cache.FindSimilar(scope, TestData.ReturnVector).IsHit);
        Assert.Same(replacement, cache.FindSimilar(scope, TestData.UnrelatedVector).Entry);
    }

    [Fact]
    public void Store_ReplacingOneEntry_LeavesOthersSearchable()
    {
        SemanticCache cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        CacheEntry unrelated = cache.Store(scope, TestData.UnrelatedQuestion, TestData.Answer("9am"), TestData.UnrelatedVector);
        cache.Store(scope, TestData.ReturnQuestion, TestData.Answer("old"), TestData.ReturnVector);
        cache.Store(scope, TestData.ReturnQuestion, TestData.Answer("new"), TestData.ReturnVector);

        Assert.Equal(2, cache.Count);
        Assert.Same(unrelated, cache.FindExact(scope, TestData.UnrelatedQuestion).Entry);
        Assert.Same(unrelated, cache.FindSimilar(scope, TestData.UnrelatedVector).Entry);
        Assert.Equal("new", cache.FindSimilar(scope, TestData.ReturnParaphraseVector).Entry?.Response.Text);
    }

    [Fact]
    public void Store_ReturnsEntryWithSuppliedValues()
    {
        SemanticCache cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        CachedResponse answer = TestData.ReturnAnswer;

        CacheEntry entry = cache.Store(scope, TestData.ReturnQuestion, answer, TestData.ReturnVector);

        Assert.Same(scope, entry.Scope);
        Assert.Equal(TestData.ReturnQuestion, entry.Question);
        Assert.Same(answer, entry.Response);
        Assert.Equal(TestData.Dimensions, entry.Embedding.Length);
    }

    [Fact]
    public void Lookups_DoNotAllocate()
    {
        SemanticCache cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        for (int i = 0; i < 64; i++)
        {
            cache.Store(scope, "question " + i, TestData.Answer("answer"), TestData.AtCosine(i / 100f));
        }

        cache.Store(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector);
        float[] query = TestData.ReturnParaphraseVector;

        // Warm up so that one-time initialization is not measured.
        for (int i = 0; i < 3; i++)
        {
            cache.FindSimilar(scope, query);
            cache.FindExact(scope, TestData.ReturnQuestion);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        CacheLookupResult semantic = cache.FindSimilar(scope, query);
        CacheLookupResult exact = cache.FindExact(scope, TestData.ReturnQuestion);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(semantic.IsHit);
        Assert.True(exact.IsHit);
        Assert.Equal(0, allocated);
    }
}
