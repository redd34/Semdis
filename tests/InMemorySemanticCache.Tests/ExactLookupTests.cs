namespace InMemorySemanticCache.Tests;

public sealed class ExactLookupTests
{
    [Fact]
    public void FindExact_IdenticalQuestion_ReturnsExactHitWithoutEmbedding()
    {
        SemanticCache cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        CacheEntry stored = cache.Store(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector);

        CacheLookupResult result = cache.FindExact(scope, TestData.ReturnQuestion);

        Assert.True(result.IsHit);
        Assert.Equal(CacheMatchKind.Exact, result.MatchKind);
        Assert.Equal(1f, result.Similarity);
        Assert.Same(stored, result.Entry);
        Assert.Equal(TestData.ReturnAnswer.Text, result.Entry.Response.Text);
    }

    [Fact]
    public void FindExact_DifferentQuestion_Misses()
    {
        SemanticCache cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        cache.Store(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector);

        CacheLookupResult result = cache.FindExact(scope, TestData.ReturnParaphrase);

        AssertMiss(result);
    }

    [Theory]
    [InlineData("how do I return an item?")]
    [InlineData("How do I return an item? ")]
    [InlineData(" How do I return an item?")]
    [InlineData("How do I return an item")]
    public void FindExact_OrdinalMode_ComparesTextExactly(string variant)
    {
        SemanticCache cache = TestData.Cache(exactMatch: ExactMatchMode.Ordinal);
        CacheScope scope = TestData.Scope();
        cache.Store(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector);

        AssertMiss(cache.FindExact(scope, variant));
    }

    [Theory]
    [InlineData("How do I return an item? ")]
    [InlineData(" How do I return an item?")]
    [InlineData("How  do I return\tan item?")]
    [InlineData("How do I return an item?\n")]
    public void FindExact_DefaultNormalizedMode_IgnoresWhiteSpaceDifferences(string variant)
    {
        SemanticCache cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        cache.Store(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector);

        Assert.Equal(CacheMatchKind.Exact, cache.FindExact(scope, variant).MatchKind);
    }

    [Theory]
    [InlineData("how do I return an item?")]
    [InlineData("How do I return an item")]
    [InlineData("How do I returnan item?")]
    public void FindExact_DefaultNormalizedMode_StillDistinguishesCaseAndCharacters(string variant)
    {
        SemanticCache cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        cache.Store(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector);

        AssertMiss(cache.FindExact(scope, variant));
    }

    [Fact]
    public void FindExact_EqualScopeInstance_SharesPartition()
    {
        SemanticCache cache = TestData.Cache();
        cache.Store(TestData.Scope(), TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector);

        CacheLookupResult result = cache.FindExact(TestData.Scope(), TestData.ReturnQuestion);

        Assert.True(result.IsHit);
    }

    internal static void AssertMiss(CacheLookupResult result)
    {
        Assert.False(result.IsHit);
        Assert.Null(result.Entry);
        Assert.Equal(CacheMatchKind.None, result.MatchKind);
        Assert.Equal(0f, result.Similarity);
    }
}
