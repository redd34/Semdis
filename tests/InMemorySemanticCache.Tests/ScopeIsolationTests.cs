namespace InMemorySemanticCache.Tests;

public sealed class ScopeIsolationTests
{
    public static TheoryData<string, CacheScope> ChangedScopes => new()
    {
        { "tenant", TestData.Scope(tenant: "fabrikam") },
        { "tenant case", TestData.Scope(tenant: "Contoso") },
        { "authorization", TestData.Scope(authorization: "role:admin") },
        { "knowledge revision", TestData.Scope(revision: "kb-2026-12-02") },
        { "request context", TestData.Scope(context: "faq-assistant:v2") },
        { "embedding model", TestData.Scope(model: "other-embedding-8d") },
    };

    [Theory]
    [MemberData(nameof(ChangedScopes))]
    public void OneChangedScopeField_ExactTextAndIdenticalVectorBothMiss(string field, CacheScope other)
    {
        SemanticCache cache = TestData.Cache();
        CacheScope original = TestData.Scope();
        cache.Store(original, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector);

        Assert.NotEqual(original, other);
        Assert.False(cache.FindExact(other, TestData.ReturnQuestion).IsHit, field);
        Assert.False(cache.FindSimilar(other, TestData.ReturnVector).IsHit, field);

        // The original partition is unaffected.
        Assert.True(cache.FindExact(original, TestData.ReturnQuestion).IsHit, field);
        Assert.True(cache.FindSimilar(original, TestData.ReturnVector).IsHit, field);
    }

    [Theory]
    [MemberData(nameof(ChangedScopes))]
    public void SameQuestionInTwoScopes_EachScopeReturnsItsOwnAnswer(string field, CacheScope other)
    {
        SemanticCache cache = TestData.Cache();
        CacheScope original = TestData.Scope();
        cache.Store(original, TestData.ReturnQuestion, TestData.Answer("original"), TestData.ReturnVector);
        cache.Store(other, TestData.ReturnQuestion, TestData.Answer("other"), TestData.ReturnVector);

        Assert.Equal(2, cache.Count);
        Assert.Equal("original", cache.FindExact(original, TestData.ReturnQuestion).Entry?.Response.Text);
        Assert.Equal("other", cache.FindExact(other, TestData.ReturnQuestion).Entry?.Response.Text);
        Assert.Equal("original", cache.FindSimilar(original, TestData.ReturnParaphraseVector).Entry?.Response.Text);
        Assert.Equal("other", cache.FindSimilar(other, TestData.ReturnParaphraseVector).Entry?.Response.Text);
        Assert.NotNull(field);
    }

    [Fact]
    public void CrossTenant_IdenticalQuestionAndVector_Miss()
    {
        SemanticCache cache = TestData.Cache();
        cache.Store(TestData.Scope(tenant: "contoso"), TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector);
        CacheScope otherTenant = TestData.Scope(tenant: "fabrikam");

        Assert.False(cache.FindExact(otherTenant, TestData.ReturnQuestion).IsHit);
        Assert.False(cache.FindSimilar(otherTenant, TestData.ReturnVector).IsHit);
    }

    [Fact]
    public void ChangedPermissions_IdenticalQuestionAndVector_Miss()
    {
        SemanticCache cache = TestData.Cache();
        cache.Store(TestData.Scope(authorization: "group:finance"), "What is the Q4 budget?", TestData.Answer("Confidential."), TestData.ReturnVector);
        CacheScope reducedPermissions = TestData.Scope(authorization: "group:everyone");

        Assert.False(cache.FindExact(reducedPermissions, "What is the Q4 budget?").IsHit);
        Assert.False(cache.FindSimilar(reducedPermissions, TestData.ReturnVector).IsHit);
    }

    [Fact]
    public void NewKnowledgeRevision_StartsEmpty()
    {
        SemanticCache cache = TestData.Cache();
        cache.Store(TestData.Scope(revision: "kb-1"), TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector);
        CacheScope nextRevision = TestData.Scope(revision: "kb-2");

        Assert.False(cache.FindExact(nextRevision, TestData.ReturnQuestion).IsHit);
        Assert.False(cache.FindSimilar(nextRevision, TestData.ReturnVector).IsHit);
    }

    [Fact]
    public void DifferentEmbeddingModel_IdenticalVector_Misses()
    {
        SemanticCache cache = TestData.Cache();
        cache.Store(TestData.Scope(model: "model-a"), TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector);

        Assert.False(cache.FindSimilar(TestData.Scope(model: "model-b"), TestData.ReturnVector).IsHit);
    }

    [Fact]
    public void DifferentEmbeddingDimensions_SameModel_Isolated()
    {
        SemanticCache cache = TestData.Cache();
        cache.Store(TestData.Scope(dimensions: 8), TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector);
        CacheScope fourDimensions = TestData.Scope(dimensions: 4);

        Assert.False(cache.FindExact(fourDimensions, TestData.ReturnQuestion).IsHit);
        Assert.False(cache.FindSimilar(fourDimensions, TestData.ReturnVector.AsSpan(0, 4)).IsHit);
    }

    [Fact]
    public void FieldsAreComparedSeparately_SoConcatenationCannotCollide()
    {
        SemanticCache cache = TestData.Cache();
        cache.Store(TestData.Scope(tenant: "a|b", authorization: "c"), TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector);
        CacheScope shifted = TestData.Scope(tenant: "a", authorization: "b|c");

        Assert.False(cache.FindExact(shifted, TestData.ReturnQuestion).IsHit);
        Assert.False(cache.FindSimilar(shifted, TestData.ReturnVector).IsHit);
    }
}
