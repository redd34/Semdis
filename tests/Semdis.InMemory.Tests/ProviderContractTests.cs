using Semdis.Abstractions.Embeddings;

namespace Semdis.InMemory.Tests;

/// <summary>
/// The pieces a store other than the in-memory one builds on: the StoreResult factories, the public exception constructor, the
/// provider-friendly CacheEntry constructor, the shared normalizer and embedding validator, and the async adapters of InMemoryStore.
/// </summary>
public sealed class ProviderContractTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static CacheEntry ProviderEntry() => new(Guid.NewGuid(), TestData.Scope(), TestData.ReturnQuestion, TestData.ReturnAnswer);

    [Fact]
    public void StoreResult_Stored_Carries_Entry_Status_And_Size()
    {
        CacheEntry entry = ProviderEntry();

        StoreResult result = StoreResult.Stored(entry, 42);

        Assert.Equal(StoreStatus.Stored, result.Status);
        Assert.True(result.IsStored);
        Assert.Same(entry, result.Entry);
        Assert.Equal(42, result.EstimatedBytes);
    }

    [Fact]
    public void StoreResult_Replaced_Carries_Entry_Status_And_Size()
    {
        CacheEntry entry = ProviderEntry();

        StoreResult result = StoreResult.Replaced(entry);

        Assert.Equal(StoreStatus.Replaced, result.Status);
        Assert.True(result.IsStored);
        Assert.Same(entry, result.Entry);
        Assert.Equal(0, result.EstimatedBytes);
    }

    [Fact]
    public void StoreResult_RejectedTooLarge_Has_No_Entry()
    {
        StoreResult result = StoreResult.RejectedTooLarge(10_000);

        Assert.Equal(StoreStatus.RejectedTooLarge, result.Status);
        Assert.False(result.IsStored);
        Assert.Null(result.Entry);
        Assert.Equal(10_000, result.EstimatedBytes);
    }

    [Fact]
    public void StoreResult_RejectedStaleScope_Has_No_Entry()
    {
        StoreResult result = StoreResult.RejectedStaleScope();

        Assert.Equal(StoreStatus.RejectedStaleScope, result.Status);
        Assert.False(result.IsStored);
        Assert.Null(result.Entry);
        Assert.Equal(0, result.EstimatedBytes);
        Assert.Equal(7, StoreResult.RejectedStaleScope(7).EstimatedBytes);
    }

    [Fact]
    public void Default_StoreResult_Is_Not_A_Success()
    {
        StoreResult result = default;

        Assert.Equal(StoreStatus.None, result.Status);
        Assert.False(result.IsStored);
        Assert.Null(result.Entry);
    }

    [Fact]
    public void StoreResult_Factories_Reject_Invalid_Arguments()
    {
        Assert.Throws<ArgumentNullException>(() => StoreResult.Stored(null!));
        Assert.Throws<ArgumentNullException>(() => StoreResult.Replaced(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => StoreResult.Stored(ProviderEntry(), -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => StoreResult.Replaced(ProviderEntry(), -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => StoreResult.RejectedTooLarge(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => StoreResult.RejectedStaleScope(-1));
    }

    [Fact]
    public void StoreResult_From_The_Engine_Reads_The_Same_As_From_The_Factories()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();

        StoreResult stored = cache.TryStore(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector);
        StoreResult replaced = cache.TryStore(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector);

        Assert.Equal(StoreStatus.Stored, stored.Status);
        Assert.Equal(StoreStatus.Replaced, replaced.Status);
    }

    [Fact]
    public void CacheEntryTooLargeException_Public_Constructor_Sets_Sizes_And_Message()
    {
        var error = new CacheEntryTooLargeException(2048, 1024);

        Assert.Equal(2048, error.EstimatedBytes);
        Assert.Equal(1024, error.LimitBytes);
        Assert.Contains("2048", error.Message, StringComparison.Ordinal);
        Assert.Contains("1024", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void CacheEntryTooLargeException_Matches_The_Engine_Exception()
    {
        var cache = new InMemoryStore(new InMemoryStoreOptions { SimilarityThreshold = TestData.Threshold, MaxEntryBytes = 16 });

        CacheEntryTooLargeException thrown = Assert.Throws<CacheEntryTooLargeException>(
            () => cache.Store(TestData.Scope(), TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector));
        var built = new CacheEntryTooLargeException(thrown.EstimatedBytes, thrown.LimitBytes);

        Assert.Equal(thrown.Message, built.Message);
    }

    [Fact]
    public void Provider_CacheEntry_Needs_No_InMemory_Bookkeeping()
    {
        var id = Guid.NewGuid();
        CacheScope scope = TestData.Scope();
        DateTimeOffset expires = new(2027, 1, 2, 3, 4, 5, TimeSpan.Zero);
        List<string> tags = ["refunds", "shipping"];

        var entry = new CacheEntry(id, scope, TestData.ReturnQuestion, TestData.ReturnAnswer, tags, expires);
        tags.Add("later");

        Assert.Equal(id, entry.Id);
        Assert.Same(scope, entry.Scope);
        Assert.Equal(TestData.ReturnQuestion, entry.Question);
        Assert.Equal(TestData.ReturnAnswer.Text, entry.Response.Text);
        Assert.Equal(["refunds", "shipping"], entry.Tags);
        Assert.Equal(expires, entry.ExpiresAt);
        Assert.True(entry.Embedding.IsEmpty);
        Assert.Equal(0, entry.EstimatedBytes);
        Assert.False(entry.IsReferenced);
        Assert.False(entry.IsRemoved);
    }

    [Fact]
    public void Provider_CacheEntry_Defaults_To_No_Tags_And_No_Expiry()
    {
        CacheEntry entry = ProviderEntry();

        Assert.Empty(entry.Tags);
        Assert.Null(entry.ExpiresAt);
        Assert.Empty(new CacheEntry(Guid.NewGuid(), TestData.Scope(), TestData.ReturnQuestion, TestData.ReturnAnswer, []).Tags);
    }

    [Fact]
    public void Provider_CacheEntry_Collapses_Duplicate_Tags_Like_The_Engine()
    {
        string[] tags = ["refunds", "shipping", "refunds", "Refunds", "shipping"];
        CacheEntry stored = TestData.Cache().Store(TestData.Scope(), TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector, new CacheEntryOptions { Tags = tags });

        var entry = new CacheEntry(Guid.NewGuid(), TestData.Scope(), TestData.ReturnQuestion, TestData.ReturnAnswer, tags);

        Assert.Equal(["refunds", "shipping", "Refunds"], entry.Tags);
        Assert.Equal(stored.Tags, entry.Tags);
    }

    [Fact]
    public void Provider_CacheEntry_Rejects_Tags_The_Engine_Rejects()
    {
        string[] tooMany = [.. Enumerable.Range(0, CacheEntryOptions.MaxTags + 1).Select(i => "tag" + i.ToString(System.Globalization.CultureInfo.InvariantCulture))];

        Assert.Throws<ArgumentException>(() => new CacheEntry(Guid.NewGuid(), TestData.Scope(), TestData.ReturnQuestion, TestData.ReturnAnswer, [" padded"]));
        Assert.Throws<ArgumentException>(() => new CacheEntry(Guid.NewGuid(), TestData.Scope(), TestData.ReturnQuestion, TestData.ReturnAnswer, [string.Empty]));
        Assert.Throws<ArgumentException>(() => new CacheEntry(Guid.NewGuid(), TestData.Scope(), TestData.ReturnQuestion, TestData.ReturnAnswer, tooMany));
        Assert.Equal(CacheEntryOptions.MaxTags, new CacheEntry(Guid.NewGuid(), TestData.Scope(), TestData.ReturnQuestion, TestData.ReturnAnswer, [.. tooMany.Take(CacheEntryOptions.MaxTags), "tag0"]).Tags.Count);
    }

    [Fact]
    public void Provider_CacheEntry_Rejects_Null_Arguments()
    {
        Assert.Throws<ArgumentNullException>(() => new CacheEntry(Guid.NewGuid(), null!, TestData.ReturnQuestion, TestData.ReturnAnswer));
        Assert.Throws<ArgumentNullException>(() => new CacheEntry(Guid.NewGuid(), TestData.Scope(), null!, TestData.ReturnAnswer));
        Assert.Throws<ArgumentNullException>(() => new CacheEntry(Guid.NewGuid(), TestData.Scope(), TestData.ReturnQuestion, null!));
    }

    // Golden cases from NormalizedExactTests (QuestionKey_Canonicalize).
    [Theory]
    [InlineData("a", "a")]
    [InlineData("  a  ", "a")]
    [InlineData("a   b", "a b")]
    [InlineData("a\t\n\r b", "a\n\n b")]
    [InlineData("a \u3000b", "a b")]
    [InlineData("   ", "")]
    [InlineData("\u00A0", "")]
    [InlineData("cafe\u0301 au  lait", "caf\u00E9 au lait")]
    [InlineData("caf\u00E9", "caf\u00E9")]
    public void Shared_Normalizer_Produces_The_Golden_Keys(string text, string expected)
    {
        IQuestionNormalizer normalized = new QuestionNormalizerFactory().Create(ExactMatchMode.Normalized);
        IQuestionNormalizer ignoreCase = new QuestionNormalizerFactory().Create(ExactMatchMode.NormalizedIgnoreCase);

        Assert.Equal(expected, normalized.Canonicalize(text));
        Assert.Equal(expected, ignoreCase.Canonicalize(text));
        IQuestionNormalizer ordinal = new QuestionNormalizerFactory().Create(ExactMatchMode.Ordinal);
        Span<char> buffer = stackalloc char[64];
        Assert.Equal(text, ordinal.Canonicalize(text));
        Assert.True(ordinal.IsCanonical(text));
        Assert.Equal(text, buffer[..ordinal.CanonicalizeInto(text, buffer)].ToString());
        Assert.Equal(expected, buffer[..normalized.CanonicalizeInto(text, buffer)].ToString());
    }

    [Theory]
    [InlineData(ExactMatchMode.Normalized, "  How  do I\treturn an item? ")]
    [InlineData(ExactMatchMode.NormalizedIgnoreCase, "HOW do  I return an ITEM?")]
    [InlineData(ExactMatchMode.Ordinal, " How do I return an item?")]
    [InlineData(ExactMatchMode.Normalized, "cafe\u0301 au  lait")]
    public void Shared_Normalizer_Builds_The_Same_Key_As_The_Engine(ExactMatchMode mode, string question)
    {
        InMemoryStore cache = TestData.Cache(exactMatch: mode);

        CacheEntry entry = cache.Store(TestData.Scope(), question, TestData.ReturnAnswer, TestData.ReturnVector);

        Assert.Equal(entry.CanonicalKey, new QuestionNormalizerFactory().Create(mode).Canonicalize(question));
    }

    [Theory]
    [MemberData(nameof(EmbeddingValidationTests.InvalidVectors), MemberType = typeof(EmbeddingValidationTests))]
    public void Shared_Validator_Rejects_The_Same_Vectors_With_The_Same_Messages(string description, float[] vector)
    {
        InMemoryStore cache = TestData.Cache();
        ArgumentException fromEngine = Assert.Throws<ArgumentException>(
            () => cache.Store(TestData.Scope(), TestData.ReturnQuestion, TestData.ReturnAnswer, vector));

        ArgumentException fromNorm = Assert.Throws<ArgumentException>(() => EmbeddingValidator.GetValidatedNorm(vector, TestData.Dimensions, "embedding"));
        ArgumentException fromCopy = Assert.Throws<ArgumentException>(() => EmbeddingValidator.CreateNormalizedCopy(vector, TestData.Dimensions, "embedding"));

        Assert.Equal(fromEngine.Message, fromNorm.Message);
        Assert.Equal(fromEngine.Message, fromCopy.Message);
        Assert.Equal("embedding", fromNorm.ParamName);
        Assert.NotNull(description);
    }

    [Fact]
    public void Shared_Validator_Returns_The_Unit_Vector_The_Engine_Stores()
    {
        InMemoryStore cache = TestData.Cache();
        CacheEntry entry = cache.Store(TestData.Scope(), TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector);

        float[] copy = EmbeddingValidator.CreateNormalizedCopy(TestData.ReturnVector, TestData.Dimensions, "embedding");

        Assert.Equal(entry.Embedding.ToArray(), copy);
        Assert.Equal(1f, EmbeddingValidator.GetValidatedNorm(copy, TestData.Dimensions, "embedding"), 5);
    }

    [Fact]
    public async Task Async_Adapters_Return_What_The_Synchronous_Methods_Return()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();

        CacheEntry entry = await cache.StoreAsync(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector, new CacheEntryOptions { Tags = ["refunds"] }, Ct);
        StoreResult second = await cache.TryStoreAsync(scope, "second question", TestData.ReturnAnswer, TestData.UnrelatedVector, cancellationToken: Ct);

        Assert.Same(entry, (await cache.FindExactAsync(scope, TestData.ReturnQuestion, Ct)).Entry);
        Assert.Same(entry, (await cache.FindSimilarAsync(scope, TestData.ReturnParaphraseVector, cancellationToken: Ct)).Entry);
        Assert.False((await cache.FindSimilarAsync(scope, TestData.ReturnParaphraseVector, 1f, Ct)).IsHit);
        Assert.Equal(new StoreStats(2, cache.EstimatedBytes), await cache.GetStatsAsync(Ct));
        Assert.Equal(SyncVersion(cache, scope), await cache.GetScopeVersionAsync(scope, Ct));
        Assert.Equal(1, await cache.RemoveByTagAsync(scope, "refunds", Ct));
        Assert.True(await cache.RemoveAsync(scope, second.Entry!.Id, Ct));
        Assert.False(await cache.RemoveAsync(scope, second.Entry.Id, Ct));
        await cache.StoreAsync(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector, cancellationToken: Ct);
        Assert.Equal(1, await cache.RemoveScopeAsync(scope, Ct));
        Assert.Equal(0, await cache.CompactAsync(Ct));
    }

    [Fact]
    public async Task Async_Adapters_Throw_On_A_Cancelled_Token_And_Change_Nothing()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        CacheEntry entry = await cache.StoreAsync(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector, new CacheEntryOptions { Tags = ["refunds"] }, Ct);
        long version = await cache.GetScopeVersionAsync(scope, Ct);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        CancellationToken cancelled = cts.Token;

        await Assert.ThrowsAsync<OperationCanceledException>(async () => await cache.StoreAsync(scope, "other", TestData.ReturnAnswer, TestData.UnrelatedVector, cancellationToken: cancelled));
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await cache.TryStoreAsync(scope, "other", TestData.ReturnAnswer, TestData.UnrelatedVector, cancellationToken: cancelled));
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await cache.FindExactAsync(scope, TestData.ReturnQuestion, cancelled));
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await cache.FindSimilarAsync(scope, TestData.ReturnVector, cancellationToken: cancelled));
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await cache.GetScopeVersionAsync(scope, cancelled));
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await cache.GetStatsAsync(cancelled));
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await cache.RemoveAsync(scope, entry.Id, cancelled));
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await cache.RemoveScopeAsync(scope, cancelled));
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await cache.RemoveByTagAsync(scope, "refunds", cancelled));
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await cache.CompactAsync(cancelled));

        Assert.Equal(1, cache.Count);
        Assert.Same(entry, (await cache.FindExactAsync(scope, TestData.ReturnQuestion, Ct)).Entry);
        Assert.Equal(version, await cache.GetScopeVersionAsync(scope, Ct));
    }

    private static long SyncVersion(InMemoryStore cache, CacheScope scope) => cache.GetScopeVersion(scope);
}
