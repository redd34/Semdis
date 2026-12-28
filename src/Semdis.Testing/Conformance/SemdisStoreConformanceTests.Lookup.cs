using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Matching;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.Abstractions.Stores;
using Semdis.Testing.Constants;

namespace Semdis.Testing.Conformance;

public abstract partial class SemdisStoreConformanceTests
{
    // Same direction, longer: the cosine does not change, the dot product does.
    private static float[] Scaled(float[] vector) => [.. vector.Select(x => x * SemdisTestingConstants.Vectors.Scale)];

    /// <summary>An exact lookup returns the stored entry as an exact hit with similarity 1.</summary>
    [Fact]
    public async Task ExactLookupFindsStoredEntry()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        CacheEntry stored = await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, VectorAt(SemdisTestingConstants.Cosines.Close));

        CacheLookupResult result = await store.FindExactAsync(scope, SemdisTestingConstants.Texts.Question, Token);

        Assert.True(result.IsHit);
        Assert.Equal(CacheMatchKind.Exact, result.MatchKind);
        Assert.Equal(1f, result.Similarity);
        Assert.Equal(stored.Id, result.Entry.Id);
        Assert.Equal(SemdisTestingConstants.Texts.Answer, result.Entry.Response.Text);
    }

    /// <summary>With normalized exact matching, extra spaces in a one-line question do not change it.</summary>
    [Fact]
    public async Task ExactLookupIgnoresExtraWhiteSpace()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, VectorAt(SemdisTestingConstants.Cosines.Close));

        Assert.True((await store.FindExactAsync(scope, SemdisTestingConstants.Texts.QuestionPadded, Token)).IsHit);
    }

    /// <summary>With ordinal exact matching, extra white space makes a different question, but the same text still hits.</summary>
    [Fact]
    public async Task OrdinalExactLookupIsLiteral()
    {
        ISemdisStore store = CreateStore(DefaultSettings with { ExactMatch = ExactMatchMode.Ordinal });
        CacheScope scope = ScopeFor();
        await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, VectorAt(SemdisTestingConstants.Cosines.Close));

        Assert.True((await store.FindExactAsync(scope, SemdisTestingConstants.Texts.Question, Token)).IsHit);
        AssertMiss(await store.FindExactAsync(scope, SemdisTestingConstants.Texts.QuestionPadded, Token));
        AssertMiss(await store.FindExactAsync(scope, SemdisTestingConstants.Texts.Question.ToUpperInvariant(), Token));
    }

    /// <summary>With normalized exact matching, letter case still matters. With the ignore-case mode, it does not.</summary>
    [Fact]
    public async Task ExactLookupHonoursLetterCaseMode()
    {
        string upper = SemdisTestingConstants.Texts.Question.ToUpperInvariant();
        CacheScope scope = ScopeFor();

        ISemdisStore normalized = CreateStore(DefaultSettings with { ExactMatch = ExactMatchMode.Normalized });
        await PutAsync(normalized, scope, SemdisTestingConstants.Texts.Question, VectorAt(SemdisTestingConstants.Cosines.Close));
        AssertMiss(await normalized.FindExactAsync(scope, upper, Token));

        ISemdisStore ignoreCase = CreateStore(DefaultSettings with { ExactMatch = ExactMatchMode.NormalizedIgnoreCase });
        await PutAsync(ignoreCase, scope, SemdisTestingConstants.Texts.Question, VectorAt(SemdisTestingConstants.Cosines.Close));
        Assert.True((await ignoreCase.FindExactAsync(scope, upper, Token)).IsHit);
        Assert.True((await ignoreCase.FindExactAsync(scope, SemdisTestingConstants.Texts.QuestionPadded, Token)).IsHit);
    }

    /// <summary>An exact lookup of a question that was never stored is a miss.</summary>
    [Fact]
    public async Task ExactLookupMissesUnknownQuestion()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, VectorAt(SemdisTestingConstants.Cosines.Close));

        AssertMiss(await store.FindExactAsync(scope, SemdisTestingConstants.Texts.UnknownQuestion, Token));
    }

    /// <summary>Storing the same question again replaces the entry instead of adding a second one.</summary>
    [Fact]
    public async Task StoringSameQuestionReplacesEntry()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, VectorAt(SemdisTestingConstants.Cosines.Close));

        StoreResult second = await store.TryStoreAsync(scope, SemdisTestingConstants.Texts.Question, new CachedResponse(SemdisTestingConstants.Texts.SecondAnswer), VectorAt(SemdisTestingConstants.Cosines.Close), cancellationToken: Token);

        Assert.Equal(StoreStatus.Replaced, second.Status);
        Assert.Equal(SemdisTestingConstants.Texts.SecondAnswer, (await store.FindExactAsync(scope, SemdisTestingConstants.Texts.Question, Token)).Entry?.Response.Text);
    }

    /// <summary>
    /// A hit tells what its own answer cost, or nothing when the store does not keep that. It never tells the cost of an answer that was replaced,
    /// also when nobody said what the new one cost.
    /// </summary>
    [Fact]
    public async Task HitNeverTellsTheUsageOfAnotherAnswer()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        var usage = new TokenUsage { InputTokens = SemdisTestingConstants.Limits.InputTokens };
        foreach (TokenUsage? given in new[] { usage, null, usage with { OutputTokens = 0 } })
        {
            await store.StoreAsync(scope, SemdisTestingConstants.Texts.Question, new CachedResponse(SemdisTestingConstants.Texts.Answer).WithUsage(given), Axis(), cancellationToken: Token);

            CacheLookupResult exact = await store.FindExactAsync(scope, SemdisTestingConstants.Texts.Question, Token);
            CacheLookupResult similar = await store.FindSimilarAsync(scope, Axis(), cancellationToken: Token);
            Assert.True(exact.IsHit);
            Assert.True(similar.IsHit);
            Assert.All([exact.Entry.Response.Usage, similar.Entry.Response.Usage], told => Assert.True(told is null || told == given));
        }
    }

    /// <summary>A semantic lookup returns an entry whose similarity is above the threshold.</summary>
    [Fact]
    public async Task SemanticLookupFindsSimilarEntry()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, VectorAt(SemdisTestingConstants.Cosines.Close));

        CacheLookupResult result = await store.FindSimilarAsync(scope, Axis(), cancellationToken: Token);

        Assert.True(result.IsHit);
        Assert.Equal(CacheMatchKind.Semantic, result.MatchKind);
        Assert.Equal(SemdisTestingConstants.Cosines.Close, result.Similarity, precision: 4);
    }

    /// <summary>A stored vector and a query that are not unit length are still scored by cosine similarity.</summary>
    [Fact]
    public async Task VectorsThatAreNotUnitLengthAreScoredByCosine()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, Scaled(VectorAt(SemdisTestingConstants.Cosines.Close)));

        CacheLookupResult result = await store.FindSimilarAsync(scope, Scaled(Axis()), cancellationToken: Token);

        Assert.True(result.IsHit);
        Assert.Equal(SemdisTestingConstants.Cosines.Close, result.Similarity, precision: 4);
    }

    /// <summary>A semantic lookup misses when the best entry is below the threshold.</summary>
    [Fact]
    public async Task SemanticLookupMissesBelowThreshold()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, VectorAt(SemdisTestingConstants.Cosines.Far));

        AssertMiss(await store.FindSimilarAsync(scope, Axis(), cancellationToken: Token));
    }

    /// <summary>The threshold is inclusive: a score equal to the threshold hits, and the next float above it misses.</summary>
    [Fact]
    public async Task SemanticThresholdIsInclusive()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, VectorAt(SemdisTestingConstants.Cosines.Boundary));

        // Measure the score this store reports for the entry, then use exactly that score as the threshold.
        float score = (await store.FindSimilarAsync(scope, Axis(), SemdisTestingConstants.Cosines.MeasureThreshold, cancellationToken: Token)).Similarity;

        Assert.True((await store.FindSimilarAsync(scope, Axis(), score, cancellationToken: Token)).IsHit);
        AssertMiss(await store.FindSimilarAsync(scope, Axis(), MathF.BitIncrement(score), cancellationToken: Token));
    }

    /// <summary>A threshold given for one call replaces the default for that call only.</summary>
    [Fact]
    public async Task SemanticLookupHonoursPerCallThreshold()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, VectorAt(SemdisTestingConstants.Cosines.Far));

        Assert.True((await store.FindSimilarAsync(scope, Axis(), SemdisTestingConstants.Cosines.LoweredThreshold, cancellationToken: Token)).IsHit);
        AssertMiss(await store.FindSimilarAsync(scope, Axis(), cancellationToken: Token));
    }

    /// <summary>When several entries qualify, the closest one is returned.</summary>
    [Fact]
    public async Task SemanticLookupReturnsClosestEntry()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, VectorAt(SemdisTestingConstants.Cosines.Close));
        CacheEntry closest = await PutAsync(store, scope, SemdisTestingConstants.Texts.SecondQuestion, VectorAt(SemdisTestingConstants.Cosines.Closest));
        await PutAsync(store, scope, SemdisTestingConstants.Texts.ThirdQuestion, VectorAt(SemdisTestingConstants.Cosines.Boundary));

        Assert.Equal(closest.Id, (await store.FindSimilarAsync(scope, Axis(), cancellationToken: Token)).Entry?.Id);
    }

    /// <summary>A threshold of 0 or below, or above 1, is rejected.</summary>
    [Fact]
    public async Task SemanticLookupRejectsInvalidThreshold()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await store.FindSimilarAsync(scope, Axis(), SemdisTestingConstants.Cosines.InvalidLow, cancellationToken: Token));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await store.FindSimilarAsync(scope, Axis(), SemdisTestingConstants.Cosines.InvalidHigh, cancellationToken: Token));
    }

    /// <summary>An empty question is rejected on store and on lookup.</summary>
    [Fact]
    public async Task EmptyQuestionIsRejected()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();

        await Assert.ThrowsAnyAsync<ArgumentException>(async () => await PutAsync(store, scope, string.Empty, Axis()));
        await Assert.ThrowsAnyAsync<ArgumentException>(async () => await store.FindExactAsync(scope, string.Empty, Token));
    }

    /// <summary>A vector of the wrong length is rejected on store and on lookup.</summary>
    [Fact]
    public async Task WrongVectorLengthIsRejected()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();

        await Assert.ThrowsAnyAsync<ArgumentException>(async () => await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, SemdisTestingConstants.Vectors.WrongLength));
        await Assert.ThrowsAnyAsync<ArgumentException>(async () => await store.FindSimilarAsync(scope, SemdisTestingConstants.Vectors.WrongLength, cancellationToken: Token));
    }

    /// <summary>A vector with NaN, or with no direction, is rejected.</summary>
    [Fact]
    public async Task InvalidVectorsAreRejected()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();

        await Assert.ThrowsAnyAsync<ArgumentException>(async () => await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, SemdisTestingConstants.Vectors.NotANumber));
        await Assert.ThrowsAnyAsync<ArgumentException>(async () => await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, SemdisTestingConstants.Vectors.Zero));
        await Assert.ThrowsAnyAsync<ArgumentException>(async () => await store.FindSimilarAsync(scope, SemdisTestingConstants.Vectors.Zero, cancellationToken: Token));
    }

    /// <summary>A missing scope or response is rejected.</summary>
    [Fact]
    public async Task NullScopeAndResponseAreRejected()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();

        await Assert.ThrowsAsync<ArgumentNullException>(async () => await store.StoreAsync(null!, SemdisTestingConstants.Texts.Question, new CachedResponse(SemdisTestingConstants.Texts.Answer), Axis(), cancellationToken: Token));
        await Assert.ThrowsAsync<ArgumentNullException>(async () => await store.StoreAsync(scope, SemdisTestingConstants.Texts.Question, null!, Axis(), cancellationToken: Token));
        await Assert.ThrowsAsync<ArgumentNullException>(async () => await store.FindExactAsync(null!, SemdisTestingConstants.Texts.Question, Token));
    }

    /// <summary>Tags with leading white space, too many tags and too-long tags are rejected.</summary>
    [Fact]
    public async Task InvalidTagsAreRejected()
    {
        RequireCapability(StoreCapabilities.Tags, SemdisTestingConstants.Skips.NoTags);
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        string[] tooMany = [.. Enumerable.Range(0, SemdisTestingConstants.Limits.TooManyTags).Select(i => "t" + i)];
        string[] tooLong = [new string('x', SemdisTestingConstants.Limits.TooLongTag)];
        string[] spaced = [SemdisTestingConstants.Texts.TagWithSpace];

        await Assert.ThrowsAnyAsync<ArgumentException>(async () => await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, Axis(), new CacheEntryOptions { Tags = tooMany }));
        await Assert.ThrowsAnyAsync<ArgumentException>(async () => await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, Axis(), new CacheEntryOptions { Tags = tooLong }));
        await Assert.ThrowsAnyAsync<ArgumentException>(async () => await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, Axis(), new CacheEntryOptions { Tags = spaced }));
    }
}
