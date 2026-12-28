using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.Abstractions.Stores;
using Semdis.Testing.Constants;

namespace Semdis.Testing.Conformance;

public abstract partial class SemdisStoreConformanceTests
{
    /// <summary>
    /// Gets whether <see cref="ISemdisStore.FindCandidatesAsync"/> returns several entries. The default is <see langword="false"/>, which suits a
    /// store that keeps the default implementation and skips the test that needs more than one.
    /// </summary>
    protected virtual bool FindsSeveralCandidates => false;

    /// <summary>
    /// Candidates obey the rules of a semantic lookup: the first is what that lookup returns, and all are different entries of the scope, at or
    /// above the threshold and best first.
    /// </summary>
    [Fact]
    public async Task CandidatesObeyTheRulesOfASemanticLookup()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        Assert.Empty(await store.FindCandidatesAsync(scope, Axis(), SemdisTestingConstants.Limits.Candidates, cancellationToken: Token));
        await PutAsync(store, ScopeFor(SemdisTestingConstants.Scopes.TenantB), SemdisTestingConstants.Texts.Question, Axis());
        await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, VectorAt(SemdisTestingConstants.Cosines.Close));
        await PutAsync(store, scope, SemdisTestingConstants.Texts.SecondQuestion, VectorAt(SemdisTestingConstants.Cosines.Closest));
        await PutAsync(store, scope, SemdisTestingConstants.Texts.ThirdQuestion, VectorAt(SemdisTestingConstants.Cosines.Far));

        CacheLookupResult best = await store.FindSimilarAsync(scope, Axis(), cancellationToken: Token);
        IReadOnlyList<CacheLookupResult> found = await store.FindCandidatesAsync(scope, Axis(), SemdisTestingConstants.Limits.Candidates, cancellationToken: Token);

        Assert.InRange(found.Count, 1, 2);
        Assert.Equal((best.Entry?.Id, best.Similarity), (found[0].Entry?.Id, found[0].Similarity));
        Assert.All(found, candidate =>
        {
            Assert.Equal(CacheMatchKind.Semantic, candidate.MatchKind);
            Assert.Equal(scope, candidate.Entry?.Scope);
            Assert.True(candidate.Similarity >= store.SimilarityThreshold);
        });
        Assert.Equal(found.Select(candidate => candidate.Entry?.Id).Distinct(), found.OrderByDescending(candidate => candidate.Similarity).Select(candidate => candidate.Entry?.Id));
        Assert.Single(await store.FindCandidatesAsync(scope, Axis(), 1, cancellationToken: Token));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await store.FindCandidatesAsync(scope, Axis(), 0, cancellationToken: Token));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await store.FindCandidatesAsync(scope, Axis(), 1, SemdisTestingConstants.Cosines.InvalidLow, Token));
    }

    /// <summary>
    /// Several candidates come back best first, as many as asked for, with those below the default threshold only when the call lowers it. A
    /// removed or an expired entry is not among them, and does not take the place of another.
    /// </summary>
    [Fact]
    public async Task SeveralCandidatesComeBestFirst()
    {
        Assert.SkipUnless(FindsSeveralCandidates, SemdisTestingConstants.Skips.OneCandidate);
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        async Task ExpectAsync(int count, float? threshold, params string[] questions)
            => Assert.Equal(questions, (await store.FindCandidatesAsync(scope, Axis(), count, threshold, Token)).Select(candidate => candidate.Entry?.Question), StringComparer.Ordinal);

        await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, VectorAt(SemdisTestingConstants.Cosines.Close));
        CacheEntry closest = await PutAsync(store, scope, SemdisTestingConstants.Texts.SecondQuestion, VectorAt(SemdisTestingConstants.Cosines.Closest));
        await PutAsync(store, scope, SemdisTestingConstants.Texts.ThirdQuestion, VectorAt(SemdisTestingConstants.Cosines.Far));
        if (Factory.Capabilities.HasFlag(StoreCapabilities.TimeToLive))
        {
            await PutAsync(store, scope, SemdisTestingConstants.Texts.UnknownQuestion, Axis(), new CacheEntryOptions { TimeToLive = SemdisTestingConstants.Limits.TimeToLive });
            Clock.Advance(SemdisTestingConstants.Limits.TimeToLive);
        }

        await ExpectAsync(SemdisTestingConstants.Limits.Candidates, null, SemdisTestingConstants.Texts.SecondQuestion, SemdisTestingConstants.Texts.Question);
        await ExpectAsync(2, SemdisTestingConstants.Cosines.LoweredThreshold, SemdisTestingConstants.Texts.SecondQuestion, SemdisTestingConstants.Texts.Question);
        await ExpectAsync(int.MaxValue, SemdisTestingConstants.Cosines.LoweredThreshold, SemdisTestingConstants.Texts.SecondQuestion, SemdisTestingConstants.Texts.Question, SemdisTestingConstants.Texts.ThirdQuestion);

        await store.RemoveAsync(scope, closest.Id, Token);

        await ExpectAsync(2, SemdisTestingConstants.Cosines.LoweredThreshold, SemdisTestingConstants.Texts.Question, SemdisTestingConstants.Texts.ThirdQuestion);
    }
}
