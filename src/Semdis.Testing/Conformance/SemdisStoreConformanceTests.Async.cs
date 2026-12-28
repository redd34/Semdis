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
    /// <summary>A cancelled token makes every call throw <see cref="OperationCanceledException"/>, and none of them changes anything.</summary>
    [Fact]
    public async Task CancelledTokenStopsEveryCallAndChangesNothing()
    {
        bool tags = Factory.Capabilities.HasFlag(StoreCapabilities.Tags);
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        CacheEntry entry = await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, Axis(), tags ? Tagged(SemdisTestingConstants.Texts.TagRefunds) : null);
        long version = await store.GetScopeVersionAsync(scope, Token);
        var other = new CachedResponse(SemdisTestingConstants.Texts.SecondAnswer);
        using var source = new CancellationTokenSource();
        await source.CancelAsync();
        CancellationToken cancelled = source.Token;

        await AssertCancelledAsync(() => store.GetStatsAsync(cancelled));
        await AssertCancelledAsync(() => store.StoreAsync(scope, SemdisTestingConstants.Texts.SecondQuestion, other, VectorAt(SemdisTestingConstants.Cosines.Close), cancellationToken: cancelled));
        await AssertCancelledAsync(() => store.TryStoreAsync(scope, SemdisTestingConstants.Texts.Question, other, Axis(), cancellationToken: cancelled));
        await AssertCancelledAsync(() => store.FindExactAsync(scope, SemdisTestingConstants.Texts.Question, cancelled));
        await AssertCancelledAsync(() => store.FindSimilarAsync(scope, Axis(), cancellationToken: cancelled));
        await AssertCancelledAsync(() => store.FindCandidatesAsync(scope, Axis(), 1, cancellationToken: cancelled));
        await AssertCancelledAsync(() => store.GetScopeVersionAsync(scope, cancelled));
        await AssertCancelledAsync(() => store.RemoveAsync(scope, entry.Id, cancelled));
        await AssertCancelledAsync(() => store.RemoveScopeAsync(scope, cancelled));
        if (tags)
        {
            await AssertCancelledAsync(() => store.RemoveByTagAsync(scope, SemdisTestingConstants.Texts.TagRefunds, cancelled));
        }

        if (Factory.Capabilities.HasFlag(StoreCapabilities.TenantRemoval))
        {
            await AssertCancelledAsync(() => store.RemoveTenantAsync(scope.TenantId, cancelled));
        }

        await AssertCancelledAsync(() => store.CompactAsync(cancelled));

        CacheLookupResult still = await store.FindExactAsync(scope, SemdisTestingConstants.Texts.Question, Token);
        Assert.Equal(entry.Id, still.Entry?.Id);
        Assert.Equal(SemdisTestingConstants.Texts.Answer, still.Entry?.Response.Text);
        AssertMiss(await store.FindExactAsync(scope, SemdisTestingConstants.Texts.SecondQuestion, Token));
        Assert.Equal(version, await store.GetScopeVersionAsync(scope, Token));
        Assert.Equal(1, (await store.GetStatsAsync(Token)).EntryCount);
    }

    /// <summary>
    /// A <c>TryStore</c> result's status matches its entry: a new entry is <see cref="StoreStatus.Stored"/>, a second write of the same
    /// question is <see cref="StoreStatus.Replaced"/>, both carry the entry a lookup then returns, and a rejection carries no entry.
    /// A <see langword="default"/> result (<see cref="StoreStatus.None"/>) fails every one of these.
    /// </summary>
    [Fact]
    public async Task TryStoreResultCarriesItsStatusAndEntry()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        var current = new CacheEntryOptions { ExpectedScopeVersion = await store.GetScopeVersionAsync(scope, Token) };

        StoreResult first = await store.TryStoreAsync(scope, SemdisTestingConstants.Texts.Question, new CachedResponse(SemdisTestingConstants.Texts.Answer), Axis(), current, Token);
        StoreResult second = await store.TryStoreAsync(scope, SemdisTestingConstants.Texts.Question, new CachedResponse(SemdisTestingConstants.Texts.SecondAnswer), Axis(), cancellationToken: Token);
        CacheLookupResult found = await store.FindExactAsync(scope, SemdisTestingConstants.Texts.Question, Token);
        await store.RemoveScopeAsync(scope, Token);
        StoreResult stale = await store.TryStoreAsync(scope, SemdisTestingConstants.Texts.Question, new CachedResponse(SemdisTestingConstants.Texts.Answer), Axis(), current, Token);

        Assert.Equal(StoreStatus.Stored, first.Status);
        Assert.Equal(SemdisTestingConstants.Texts.Answer, first.Entry?.Response.Text);
        Assert.Equal(StoreStatus.Replaced, second.Status);
        Assert.Equal(SemdisTestingConstants.Texts.SecondAnswer, second.Entry?.Response.Text);
        Assert.Equal(second.Entry?.Id, found.Entry?.Id);
        Assert.Equal(StoreStatus.RejectedStaleScope, stale.Status);
        Assert.Null(stale.Entry);
    }

    /// <summary>
    /// <c>GetStats</c> never reports a negative count or size, and the count goes up after stores and down after a remove and a scope
    /// removal. Only the direction is asserted, so an approximate count passes if it moves; the byte estimate may stay <c>0</c>.
    /// </summary>
    [Fact]
    public async Task StatsMoveWithStoresAndRemovals()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        StoreStats empty = await store.GetStatsAsync(Token);
        CacheEntry first = await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, Axis());
        await PutAsync(store, scope, SemdisTestingConstants.Texts.SecondQuestion, VectorAt(SemdisTestingConstants.Cosines.Close));
        await PutAsync(store, scope, SemdisTestingConstants.Texts.ThirdQuestion, VectorAt(SemdisTestingConstants.Cosines.Closest));
        StoreStats full = await store.GetStatsAsync(Token);
        await store.RemoveAsync(scope, first.Id, Token);
        StoreStats afterRemove = await store.GetStatsAsync(Token);
        await store.RemoveScopeAsync(scope, Token);
        StoreStats afterScope = await store.GetStatsAsync(Token);

        Assert.All([empty, full, afterRemove, afterScope], stats => Assert.True(stats.EntryCount >= 0 && stats.EstimatedBytes >= 0));
        Assert.True(full.EntryCount > empty.EntryCount);
        Assert.True(afterRemove.EntryCount < full.EntryCount);
        Assert.True(afterScope.EntryCount < afterRemove.EntryCount);
    }

    /// <summary>
    /// In every <see cref="ExactMatchMode"/>, an exact lookup of non-ASCII or multi-line text hits exactly when the shared normalizer
    /// (<see cref="QuestionNormalizerFactory"/>) says the asked and the stored question have the same key.
    /// </summary>
    [Fact]
    public async Task ExactMatchingAgreesWithSharedNormalizer()
    {
        foreach (ExactMatchMode mode in Enum.GetValues<ExactMatchMode>())
        {
            ISemdisStore store = CreateStore(DefaultSettings with { ExactMatch = mode });
            IQuestionNormalizer normalizer = new QuestionNormalizerFactory().Create(mode);
            for (int pair = 0; pair < SemdisTestingConstants.Unicode.Pairs.Length; pair++)
            {
                (string stored, string asked) = SemdisTestingConstants.Unicode.Pairs[pair];
                CacheScope scope = ScopeFor(SemdisTestingConstants.Scopes.TenantA + pair); // one partition per pair, so pairs cannot collide
                await PutAsync(store, scope, stored, Axis());
                bool sameKey = normalizer.KeyComparer.Equals(normalizer.Canonicalize(stored), normalizer.Canonicalize(asked));

                bool hit = (await store.FindExactAsync(scope, asked, Token)).IsHit;

                Assert.True((await store.FindExactAsync(scope, stored, Token)).IsHit);
                Assert.Equal((mode, pair, sameKey), (mode, pair, hit));
            }
        }
    }

    /// <summary>
    /// The entry returned by <c>Store</c>, an exact hit and a semantic hit is the one stored: same id and scope, the question exactly as
    /// given (not its exact-match key), the answer, the tags without duplicates and the expiry computed from the store's clock.
    /// </summary>
    [Fact]
    public async Task HitReturnsEntryAsStored()
    {
        bool tags = Factory.Capabilities.HasFlag(StoreCapabilities.Tags);
        bool expires = Factory.Capabilities.HasFlag(StoreCapabilities.TimeToLive);
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        var options = new CacheEntryOptions
        {
            Tags = tags ? [SemdisTestingConstants.Texts.TagRefunds, SemdisTestingConstants.Texts.TagShipping, SemdisTestingConstants.Texts.TagRefunds] : null,
            TimeToLive = expires ? SemdisTestingConstants.Limits.LongTimeToLive : null,
        };
        string[] expectedTags = tags ? [SemdisTestingConstants.Texts.TagRefunds, SemdisTestingConstants.Texts.TagShipping] : [];
        DateTimeOffset? expiresAt = expires ? Clock.GetUtcNow() + SemdisTestingConstants.Limits.LongTimeToLive : null;

        CacheEntry stored = await store.StoreAsync(scope, SemdisTestingConstants.Texts.QuestionPadded, new CachedResponse(SemdisTestingConstants.Texts.Answer), VectorAt(SemdisTestingConstants.Cosines.Close), options, Token);
        CacheLookupResult exact = await store.FindExactAsync(scope, SemdisTestingConstants.Texts.Question, Token);
        CacheLookupResult similar = await store.FindSimilarAsync(scope, Axis(), cancellationToken: Token);

        Assert.All([stored, exact.Entry, similar.Entry], entry =>
        {
            Assert.NotNull(entry);
            Assert.Equal(stored.Id, entry.Id);
            Assert.Equal(scope, entry.Scope);
            Assert.Equal(SemdisTestingConstants.Texts.QuestionPadded, entry.Question);
            Assert.Equal(SemdisTestingConstants.Texts.Answer, entry.Response.Text);
            Assert.Equal(expectedTags, entry.Tags.Order(StringComparer.Ordinal), StringComparer.Ordinal);
            Assert.Equal(expiresAt, entry.ExpiresAt);
        });
    }

    /// <summary>
    /// Stress test, bounded and fast: in each round, writes that carry the version read at the start of the round race one
    /// <c>RemoveScope</c>: some start before it, some while it runs and one after it has finished. A write that lands before the
    /// removal is removed by it, and one that lands after must be rejected, so whatever the interleaving the scope is empty afterwards.
    /// A store that checks the version and then writes in a second step loses this race.
    /// </summary>
    [Fact]
    public async Task LateWritesNeverSurviveConcurrentInvalidation()
    {
        const int half = SemdisTestingConstants.Limits.StressWriters / 2;
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        var response = new CachedResponse(SemdisTestingConstants.Texts.Answer);
        for (int round = 0; round < SemdisTestingConstants.Limits.StressRounds; round++)
        {
            var stale = new CacheEntryOptions { ExpectedScopeVersion = await store.GetScopeVersionAsync(scope, Token) };
            Task<StoreResult> Write(int writer) => store.TryStoreAsync(scope, SemdisTestingConstants.Texts.Question + writer, response, Axis(), stale, Token).AsTask();

            List<Task<StoreResult>> writes = [.. Enumerable.Range(0, half).Select(Write)];
            Task<int> removal = Task.Run(async () => await store.RemoveScopeAsync(scope, Token), Token);
            writes.AddRange(Enumerable.Range(half, half).Select(Write));
            await removal;
            writes.Add(Write(SemdisTestingConstants.Limits.StressWriters));
            StoreResult[] results = await Task.WhenAll(writes);

            Assert.All(results, result => Assert.True(result.IsStored || result.Status == StoreStatus.RejectedStaleScope));
            for (int writer = 0; writer <= SemdisTestingConstants.Limits.StressWriters; writer++)
            {
                AssertMiss(await store.FindExactAsync(scope, SemdisTestingConstants.Texts.Question + writer, Token));
            }

            AssertMiss(await store.FindSimilarAsync(scope, Axis(), cancellationToken: Token));
        }
    }

    private static async Task AssertCancelledAsync<T>(Func<ValueTask<T>> call)
        => await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await call());
}
