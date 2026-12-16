namespace InMemorySemanticCache.Tests;

public sealed class CacheScopeTests
{
    [Fact]
    public void EqualFields_AreEqualWithSameHashCode()
    {
        CacheScope a = TestData.Scope();
        CacheScope b = TestData.Scope();

        Assert.NotSame(a, b);
        Assert.Equal(a, b);
        Assert.True(a == b);
        Assert.False(a != b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
    }

    [Fact]
    public void DifferentDimensions_AreNotEqual()
    {
        Assert.NotEqual(TestData.Scope(dimensions: 8), TestData.Scope(dimensions: 9));
    }

    [Fact]
    public void Null_IsNotEqual()
    {
        CacheScope scope = TestData.Scope();

        Assert.False(scope.Equals(null));
        Assert.False(scope == null);
        Assert.True(scope != null);
        Assert.False(scope.Equals((object?)"contoso"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void MissingTextField_Throws(string? value)
    {
        AssertInvalid(nameof(CacheScope.TenantId), () => TestData.Scope(tenant: value!));
        AssertInvalid(nameof(CacheScope.AuthorizationScope), () => TestData.Scope(authorization: value!));
        AssertInvalid(nameof(CacheScope.KnowledgeRevision), () => TestData.Scope(revision: value!));
        AssertInvalid(nameof(CacheScope.RequestContext), () => TestData.Scope(context: value!));
        AssertInvalid(nameof(CacheScope.EmbeddingModel), () => TestData.Scope(model: value!));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void NonPositiveDimensions_Throw(int dimensions)
    {
        ArgumentOutOfRangeException error = Assert.Throws<ArgumentOutOfRangeException>(() => TestData.Scope(dimensions: dimensions));
        Assert.Equal(nameof(CacheScope.EmbeddingDimensions), error.ParamName);
    }

    private static void AssertInvalid(string property, Func<CacheScope> create)
    {
        ArgumentException error = Assert.ThrowsAny<ArgumentException>(create);
        Assert.Equal(property, error.ParamName);
    }
}
