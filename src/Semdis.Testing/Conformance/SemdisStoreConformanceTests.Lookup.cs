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
    /// <summary>An exact lookup returns the stored entry as an exact hit with similarity 1.</summary>
    [Fact]
    public void ExactLookupFindsStoredEntry()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        CacheEntry stored = Put(store, scope, SemdisTestingConstants.Texts.Question, VectorAt(SemdisTestingConstants.Cosines.Close));

        CacheLookupResult result = store.FindExact(scope, SemdisTestingConstants.Texts.Question);

        Assert.True(result.IsHit);
        Assert.Equal(CacheMatchKind.Exact, result.MatchKind);
        Assert.Equal(1f, result.Similarity);
        Assert.Equal(stored.Id, result.Entry.Id);
        Assert.Equal(SemdisTestingConstants.Texts.Answer, result.Entry.Response.Text);
    }

    /// <summary>With normalized exact matching, extra white space does not change the question.</summary>
    [Fact]
    public void ExactLookupIgnoresExtraWhiteSpace()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        Put(store, scope, SemdisTestingConstants.Texts.Question, VectorAt(SemdisTestingConstants.Cosines.Close));

        Assert.True(store.FindExact(scope, SemdisTestingConstants.Texts.QuestionPadded).IsHit);
    }

    /// <summary>With ordinal exact matching, extra white space makes a different question, but the same text still hits.</summary>
    [Fact]
    public void OrdinalExactLookupIsLiteral()
    {
        ISemdisStore store = CreateStore(DefaultSettings with { ExactMatch = ExactMatchMode.Ordinal });
        CacheScope scope = ScopeFor();
        Put(store, scope, SemdisTestingConstants.Texts.Question, VectorAt(SemdisTestingConstants.Cosines.Close));

        Assert.True(store.FindExact(scope, SemdisTestingConstants.Texts.Question).IsHit);
        AssertMiss(store.FindExact(scope, SemdisTestingConstants.Texts.QuestionPadded));
        AssertMiss(store.FindExact(scope, SemdisTestingConstants.Texts.Question.ToUpperInvariant()));
    }

    /// <summary>With normalized exact matching, letter case still matters. With the ignore-case mode, it does not.</summary>
    [Fact]
    public void ExactLookupHonoursLetterCaseMode()
    {
        string upper = SemdisTestingConstants.Texts.Question.ToUpperInvariant();
        CacheScope scope = ScopeFor();

        ISemdisStore normalized = CreateStore(DefaultSettings with { ExactMatch = ExactMatchMode.Normalized });
        Put(normalized, scope, SemdisTestingConstants.Texts.Question, VectorAt(SemdisTestingConstants.Cosines.Close));
        AssertMiss(normalized.FindExact(scope, upper));

        ISemdisStore ignoreCase = CreateStore(DefaultSettings with { ExactMatch = ExactMatchMode.NormalizedIgnoreCase });
        Put(ignoreCase, scope, SemdisTestingConstants.Texts.Question, VectorAt(SemdisTestingConstants.Cosines.Close));
        Assert.True(ignoreCase.FindExact(scope, upper).IsHit);
        Assert.True(ignoreCase.FindExact(scope, SemdisTestingConstants.Texts.QuestionPadded).IsHit);
    }

    /// <summary>An exact lookup of a question that was never stored is a miss.</summary>
    [Fact]
    public void ExactLookupMissesUnknownQuestion()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        Put(store, scope, SemdisTestingConstants.Texts.Question, VectorAt(SemdisTestingConstants.Cosines.Close));

        AssertMiss(store.FindExact(scope, SemdisTestingConstants.Texts.UnknownQuestion));
    }

    /// <summary>Storing the same question again replaces the entry instead of adding a second one.</summary>
    [Fact]
    public void StoringSameQuestionReplacesEntry()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        Put(store, scope, SemdisTestingConstants.Texts.Question, VectorAt(SemdisTestingConstants.Cosines.Close));

        StoreResult second = store.TryStore(scope, SemdisTestingConstants.Texts.Question, new CachedResponse(SemdisTestingConstants.Texts.SecondAnswer), VectorAt(SemdisTestingConstants.Cosines.Close));

        Assert.Equal(StoreStatus.Replaced, second.Status);
        Assert.Equal(SemdisTestingConstants.Texts.SecondAnswer, store.FindExact(scope, SemdisTestingConstants.Texts.Question).Entry?.Response.Text);
    }

    /// <summary>A semantic lookup returns an entry whose similarity is above the threshold.</summary>
    [Fact]
    public void SemanticLookupFindsSimilarEntry()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        Put(store, scope, SemdisTestingConstants.Texts.Question, VectorAt(SemdisTestingConstants.Cosines.Close));

        CacheLookupResult result = store.FindSimilar(scope, Axis());

        Assert.True(result.IsHit);
        Assert.Equal(CacheMatchKind.Semantic, result.MatchKind);
        Assert.Equal(SemdisTestingConstants.Cosines.Close, result.Similarity, precision: 4);
    }

    /// <summary>A semantic lookup misses when the best entry is below the threshold.</summary>
    [Fact]
    public void SemanticLookupMissesBelowThreshold()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        Put(store, scope, SemdisTestingConstants.Texts.Question, VectorAt(SemdisTestingConstants.Cosines.Far));

        AssertMiss(store.FindSimilar(scope, Axis()));
    }

    /// <summary>The threshold is inclusive: a score equal to the threshold hits, and the next float above it misses.</summary>
    [Fact]
    public void SemanticThresholdIsInclusive()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        Put(store, scope, SemdisTestingConstants.Texts.Question, VectorAt(SemdisTestingConstants.Cosines.Boundary));

        // Measure the score this store reports for the entry, then use exactly that score as the threshold.
        float score = store.FindSimilar(scope, Axis(), SemdisTestingConstants.Cosines.MeasureThreshold).Similarity;

        Assert.True(store.FindSimilar(scope, Axis(), score).IsHit);
        AssertMiss(store.FindSimilar(scope, Axis(), MathF.BitIncrement(score)));
    }

    /// <summary>A threshold given for one call replaces the default for that call only.</summary>
    [Fact]
    public void SemanticLookupHonoursPerCallThreshold()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        Put(store, scope, SemdisTestingConstants.Texts.Question, VectorAt(SemdisTestingConstants.Cosines.Far));

        Assert.True(store.FindSimilar(scope, Axis(), SemdisTestingConstants.Cosines.LoweredThreshold).IsHit);
        AssertMiss(store.FindSimilar(scope, Axis()));
    }

    /// <summary>When several entries qualify, the closest one is returned.</summary>
    [Fact]
    public void SemanticLookupReturnsClosestEntry()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        Put(store, scope, SemdisTestingConstants.Texts.Question, VectorAt(SemdisTestingConstants.Cosines.Close));
        CacheEntry closest = Put(store, scope, SemdisTestingConstants.Texts.SecondQuestion, VectorAt(SemdisTestingConstants.Cosines.Closest));
        Put(store, scope, SemdisTestingConstants.Texts.ThirdQuestion, VectorAt(SemdisTestingConstants.Cosines.Boundary));

        Assert.Equal(closest.Id, store.FindSimilar(scope, Axis()).Entry?.Id);
    }

    /// <summary>A threshold of 0 or below, or above 1, is rejected.</summary>
    [Fact]
    public void SemanticLookupRejectsInvalidThreshold()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();

        Assert.Throws<ArgumentOutOfRangeException>(() => store.FindSimilar(scope, Axis(), SemdisTestingConstants.Cosines.InvalidLow));
        Assert.Throws<ArgumentOutOfRangeException>(() => store.FindSimilar(scope, Axis(), SemdisTestingConstants.Cosines.InvalidHigh));
    }

    /// <summary>An empty question is rejected on store and on lookup.</summary>
    [Fact]
    public void EmptyQuestionIsRejected()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();

        Assert.ThrowsAny<ArgumentException>(() => Put(store, scope, string.Empty, Axis()));
        Assert.ThrowsAny<ArgumentException>(() => store.FindExact(scope, string.Empty));
    }

    /// <summary>A vector of the wrong length is rejected on store and on lookup.</summary>
    [Fact]
    public void WrongVectorLengthIsRejected()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();

        Assert.ThrowsAny<ArgumentException>(() => Put(store, scope, SemdisTestingConstants.Texts.Question, SemdisTestingConstants.Vectors.WrongLength));
        Assert.ThrowsAny<ArgumentException>(() => store.FindSimilar(scope, SemdisTestingConstants.Vectors.WrongLength));
    }

    /// <summary>A vector with NaN, or with no direction, is rejected.</summary>
    [Fact]
    public void InvalidVectorsAreRejected()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();

        Assert.ThrowsAny<ArgumentException>(() => Put(store, scope, SemdisTestingConstants.Texts.Question, SemdisTestingConstants.Vectors.NotANumber));
        Assert.ThrowsAny<ArgumentException>(() => Put(store, scope, SemdisTestingConstants.Texts.Question, SemdisTestingConstants.Vectors.Zero));
        Assert.ThrowsAny<ArgumentException>(() => store.FindSimilar(scope, SemdisTestingConstants.Vectors.Zero));
    }

    /// <summary>A missing scope or response is rejected.</summary>
    [Fact]
    public void NullScopeAndResponseAreRejected()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();

        Assert.Throws<ArgumentNullException>(() => store.Store(null!, SemdisTestingConstants.Texts.Question, new CachedResponse(SemdisTestingConstants.Texts.Answer), Axis()));
        Assert.Throws<ArgumentNullException>(() => store.Store(scope, SemdisTestingConstants.Texts.Question, null!, Axis()));
        Assert.Throws<ArgumentNullException>(() => store.FindExact(null!, SemdisTestingConstants.Texts.Question));
    }

    /// <summary>Tags with leading white space, too many tags and too-long tags are rejected.</summary>
    [Fact]
    public void InvalidTagsAreRejected()
    {
        RequireCapability(StoreCapabilities.Tags, SemdisTestingConstants.Skips.NoTags);
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        string[] tooMany = [.. Enumerable.Range(0, SemdisTestingConstants.Limits.TooManyTags).Select(i => "t" + i)];
        string[] tooLong = [new string('x', SemdisTestingConstants.Limits.TooLongTag)];
        string[] spaced = [SemdisTestingConstants.Texts.TagWithSpace];

        Assert.ThrowsAny<ArgumentException>(() => Put(store, scope, SemdisTestingConstants.Texts.Question, Axis(), new CacheEntryOptions { Tags = tooMany }));
        Assert.ThrowsAny<ArgumentException>(() => Put(store, scope, SemdisTestingConstants.Texts.Question, Axis(), new CacheEntryOptions { Tags = tooLong }));
        Assert.ThrowsAny<ArgumentException>(() => Put(store, scope, SemdisTestingConstants.Texts.Question, Axis(), new CacheEntryOptions { Tags = spaced }));
    }
}
