namespace InMemorySemanticCache.Tests;

public sealed class EmbeddingValidationTests
{
    public static TheoryData<string, float[]> InvalidVectors => new()
    {
        { "zero vector", new float[TestData.Dimensions] },
        { "NaN", WithComponent(float.NaN) },
        { "positive infinity", WithComponent(float.PositiveInfinity) },
        { "negative infinity", WithComponent(float.NegativeInfinity) },
        { "magnitude overflows", Filled(float.MaxValue) },
        { "magnitude underflows", Filled(1e-30f) },
        { "subnormal sum of squares", new float[] { 4.5e-23f, 0, 0, 0, 0, 0, 0, 0 } },
        { "too few dimensions", new float[TestData.Dimensions - 1].Select(_ => 1f).ToArray() },
        { "too many dimensions", new float[TestData.Dimensions + 1].Select(_ => 1f).ToArray() },
        { "empty", [] },
    };

    [Theory]
    [MemberData(nameof(InvalidVectors))]
    public void Store_InvalidVector_ThrowsAndLeavesCacheUnchanged(string description, float[] vector)
    {
        SemanticCache cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        CacheEntry existing = cache.Store(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector);

        ArgumentException error = Assert.Throws<ArgumentException>(
            () => cache.Store(scope, TestData.ReturnQuestion, TestData.Answer("replacement"), vector));

        Assert.Equal("embedding", error.ParamName);
        Assert.Equal(1, cache.Count);
        Assert.Same(existing, cache.FindExact(scope, TestData.ReturnQuestion).Entry);
        Assert.NotNull(description);
    }

    [Theory]
    [MemberData(nameof(InvalidVectors))]
    public void FindSimilar_InvalidVector_Throws(string description, float[] vector)
    {
        SemanticCache cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        cache.Store(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector);

        ArgumentException error = Assert.Throws<ArgumentException>(() => cache.FindSimilar(scope, vector));

        Assert.Equal("embedding", error.ParamName);
        Assert.NotNull(description);
    }

    [Theory]
    [MemberData(nameof(InvalidVectors))]
    public void FindSimilar_InvalidVector_ThrowsEvenForEmptyScope(string description, float[] vector)
    {
        SemanticCache cache = TestData.Cache();

        Assert.Throws<ArgumentException>(() => cache.FindSimilar(TestData.Scope(), vector));
        Assert.NotNull(description);
    }

    [Fact]
    public void Store_VectorWithNegativeAndSmallComponents_IsAccepted()
    {
        SemanticCache cache = TestData.Cache();
        float[] vector = [-0.5f, 1e-12f, 0f, 0.25f, -1e-20f, 0f, 0f, 0.75f];

        cache.Store(TestData.Scope(), TestData.ReturnQuestion, TestData.ReturnAnswer, vector);

        Assert.True(cache.FindSimilar(TestData.Scope(), vector).IsHit);
    }

    [Fact]
    public void Store_NullArguments_Throw()
    {
        SemanticCache cache = TestData.Cache();
        CacheScope scope = TestData.Scope();

        Assert.Throws<ArgumentNullException>(() => cache.Store(null!, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector));
        Assert.Throws<ArgumentNullException>(() => cache.Store(scope, null!, TestData.ReturnAnswer, TestData.ReturnVector));
        Assert.Throws<ArgumentException>(() => cache.Store(scope, string.Empty, TestData.ReturnAnswer, TestData.ReturnVector));
        Assert.Throws<ArgumentNullException>(() => cache.Store(scope, TestData.ReturnQuestion, null!, TestData.ReturnVector));
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public void Find_NullArguments_Throw()
    {
        SemanticCache cache = TestData.Cache();

        Assert.Throws<ArgumentNullException>(() => cache.FindExact(null!, TestData.ReturnQuestion));
        Assert.Throws<ArgumentNullException>(() => cache.FindExact(TestData.Scope(), null!));
        Assert.Throws<ArgumentException>(() => cache.FindExact(TestData.Scope(), string.Empty));
        Assert.Throws<ArgumentNullException>(() => cache.FindSimilar(null!, TestData.ReturnVector));
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    [InlineData(0f)]
    [InlineData(-0.5f)]
    [InlineData(1.0001f)]
    public void Options_InvalidThreshold_Throws(float threshold)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SemanticCacheOptions { SimilarityThreshold = threshold });
    }

    [Theory]
    [InlineData(float.Epsilon)]
    [InlineData(0.5f)]
    [InlineData(1f)]
    public void Options_ValidThreshold_IsUsed(float threshold)
    {
        Assert.Equal(threshold, TestData.Cache(threshold).SimilarityThreshold);
    }

    [Fact]
    public void Cache_NullOptions_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => new SemanticCache(null!));
    }

    private static float[] WithComponent(float value)
    {
        float[] vector = TestData.ReturnVector;
        vector[3] = value;
        return vector;
    }

    private static float[] Filled(float value) => [.. Enumerable.Repeat(value, TestData.Dimensions)];
}
