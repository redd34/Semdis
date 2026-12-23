using System.Globalization;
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
    /// Removing by tag and removing a scope reach every entry of a large scope, past the size of a delete batch or a result page,
    /// and count them all. The tag half runs only when the store reports tags.
    /// </summary>
    [Fact]
    public async Task LargeScopeRemovalsCoverEveryEntry()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        if (Factory.Capabilities.HasFlag(StoreCapabilities.Tags))
        {
            await FillAsync(Tagged(SemdisTestingConstants.Texts.TagRefunds));
            Assert.Equal(SemdisTestingConstants.Limits.ManyEntries, await store.RemoveByTagAsync(scope, SemdisTestingConstants.Texts.TagRefunds, Token));
            await AssertAllMissAsync();
        }

        await FillAsync(null);
        Assert.Equal(SemdisTestingConstants.Limits.ManyEntries, await store.RemoveScopeAsync(scope, Token));
        await AssertAllMissAsync();

        Task FillAsync(CacheEntryOptions? options)
            => InParallelAsync(SemdisTestingConstants.Limits.ManyEntries, async i => await PutAsync(store, scope, Numbered(i), Axis(), options));

        Task AssertAllMissAsync()
            => InParallelAsync(SemdisTestingConstants.Limits.ManyEntries, async i => AssertMiss(await store.FindExactAsync(scope, Numbered(i), Token)));
    }

    /// <summary>
    /// Many other scopes that hold the query's own vector do not crowd out the match of the scope that is asked, as they would in a
    /// search that takes the closest entries first and filters by scope afterwards.
    /// </summary>
    [Fact]
    public async Task OtherScopesDoNotCrowdOutAMatch()
    {
        ISemdisStore store = CreateStore();
        await InParallelAsync(
            SemdisTestingConstants.Limits.CrowdScopes,
            async i => await PutAsync(store, ScopeFor(SemdisTestingConstants.Scopes.NumberedTenant + i.ToString(CultureInfo.InvariantCulture)), SemdisTestingConstants.Texts.Question, Axis()));
        CacheEntry own = await PutAsync(store, ScopeFor(), SemdisTestingConstants.Texts.SecondQuestion, VectorAt(SemdisTestingConstants.Cosines.Close));

        CacheLookupResult found = await store.FindSimilarAsync(ScopeFor(), Axis(), cancellationToken: Token);

        Assert.Equal(own.Id, found.Entry?.Id);
    }

    /// <summary>Two long questions that differ only at the end are two entries: no part of a question is cut from its exact-match key.</summary>
    [Fact]
    public async Task LongQuestionsThatDifferAtTheEndStayApart()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        var start = new string(SemdisTestingConstants.Texts.LongQuestionFiller, SemdisTestingConstants.Limits.LongQuestionLength);
        CacheEntry first = await PutAsync(store, scope, start + SemdisTestingConstants.Texts.LongQuestionFirstEnd, Axis());
        CacheEntry second = await PutAsync(store, scope, start + SemdisTestingConstants.Texts.LongQuestionSecondEnd, VectorAt(SemdisTestingConstants.Cosines.Close));

        CacheLookupResult foundFirst = await store.FindExactAsync(scope, start + SemdisTestingConstants.Texts.LongQuestionFirstEnd, Token);
        CacheLookupResult foundSecond = await store.FindExactAsync(scope, start + SemdisTestingConstants.Texts.LongQuestionSecondEnd, Token);

        Assert.Equal(first.Id, foundFirst.Entry?.Id);
        Assert.Equal(first.Question, foundFirst.Entry?.Question);
        Assert.Equal(second.Id, foundSecond.Entry?.Id);
        Assert.Equal(second.Question, foundSecond.Entry?.Question);
    }

    /// <summary>
    /// Text with U+0000 or an unpaired surrogate, as a question, an answer or a tag, is either returned exactly as it was given, or
    /// refused with an exception and nothing stored. A store may refuse what its database cannot hold, but must never change it.
    /// </summary>
    [Fact]
    public async Task UnusualTextIsKeptExactlyOrRefused()
    {
        ISemdisStore store = CreateStore();
        bool tags = Factory.Capabilities.HasFlag(StoreCapabilities.Tags);
        int number = 0;
        foreach (string text in SemdisTestingConstants.Texts.Unusual)
        {
            await CheckAsync(text, SemdisTestingConstants.Texts.Answer, tag: null);
            await CheckAsync(SemdisTestingConstants.Texts.Question, text, tag: null);
            if (tags)
            {
                await CheckAsync(SemdisTestingConstants.Texts.Question, SemdisTestingConstants.Texts.Answer, text);
            }
        }

        async Task CheckAsync(string question, string answer, string? tag)
        {
            // A scope for each case, so that nothing stored by one case answers for another.
            CacheScope scope = ScopeFor(SemdisTestingConstants.Scopes.NumberedTenant + (++number).ToString(CultureInfo.InvariantCulture));
            try
            {
                await store.StoreAsync(scope, question, new CachedResponse(answer), Axis(), tag is null ? null : Tagged(tag), Token);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                AssertMiss(await store.FindSimilarAsync(scope, Axis(), cancellationToken: Token));
                return;
            }

            CacheLookupResult found = await store.FindExactAsync(scope, question, Token);
            Assert.True(found.IsHit);
            Assert.Equal(question, found.Entry?.Question);
            Assert.Equal(answer, found.Entry?.Response.Text);
            if (tag is not null)
            {
                Assert.Equal(tag, Assert.Single(found.Entry!.Tags));
                Assert.Equal(1, await store.RemoveByTagAsync(scope, tag, Token));
                AssertMiss(await store.FindExactAsync(scope, question, Token));
            }
        }
    }

    /// <summary>The largest time to live a caller can give is accepted, and the entry does not expire.</summary>
    [Fact]
    public async Task HugeTimeToLiveIsAccepted()
    {
        RequireCapability(StoreCapabilities.TimeToLive, SemdisTestingConstants.Skips.NoTimeToLive);
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        CacheEntry entry = await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, Axis(), new CacheEntryOptions { TimeToLive = TimeSpan.MaxValue });

        Clock.Advance(SemdisTestingConstants.Limits.Forever);

        Assert.Equal(entry.Id, (await store.FindExactAsync(scope, SemdisTestingConstants.Texts.Question, Token)).Entry?.Id);
    }

    /// <summary>Writes of one question that run at once leave one entry: after it is removed, nothing answers.</summary>
    [Fact]
    public async Task ConcurrentWritesOfOneQuestionLeaveOneEntry()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();

        CacheEntry[] written = await Task.WhenAll(Enumerable.Range(0, SemdisTestingConstants.Limits.ConcurrentWriters)
            .Select(_ => Task.Run(async () => await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, Axis()), Token)));

        Guid kept = Assert.IsType<CacheEntry>((await store.FindExactAsync(scope, SemdisTestingConstants.Texts.Question, Token)).Entry).Id;
        Assert.Contains(kept, written.Select(entry => entry.Id));
        Assert.True(await store.RemoveAsync(scope, kept, Token));
        AssertMiss(await store.FindExactAsync(scope, SemdisTestingConstants.Texts.Question, Token));
        AssertMiss(await store.FindSimilarAsync(scope, Axis(), cancellationToken: Token));
    }

    /// <summary>
    /// Writes with a version token that run while their tag or their entry is removed never leave a readable entry that the removal
    /// should have taken. A removal by id that returns <see langword="false"/> means that a write had already replaced the entry.
    /// The tag half runs only when the store reports tags.
    /// </summary>
    [Fact]
    public async Task LateWritesNeverSurviveRemovalByTagOrId()
    {
        const int half = SemdisTestingConstants.Limits.StressWriters / 2;
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        var response = new CachedResponse(SemdisTestingConstants.Texts.Answer);
        for (int round = 0; round < SemdisTestingConstants.Limits.RemovalRaceRounds; round++)
        {
            if (Factory.Capabilities.HasFlag(StoreCapabilities.Tags))
            {
                await RaceAsync(Numbered, Tagged(SemdisTestingConstants.Texts.TagRefunds).Tags, async () => await store.RemoveByTagAsync(scope, SemdisTestingConstants.Texts.TagRefunds, Token));
                for (int writer = 0; writer <= SemdisTestingConstants.Limits.StressWriters; writer++)
                {
                    AssertMiss(await store.FindExactAsync(scope, Numbered(writer), Token));
                }

                AssertMiss(await store.FindSimilarAsync(scope, Axis(), cancellationToken: Token));
            }

            CacheEntry old = await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, Axis());
            bool removed = await RaceAsync(_ => SemdisTestingConstants.Texts.Question, tags: null, async () => await store.RemoveAsync(scope, old.Id, Token));
            CacheLookupResult found = await store.FindExactAsync(scope, SemdisTestingConstants.Texts.Question, Token);
            if (removed)
            {
                AssertMiss(found);
                AssertMiss(await store.FindSimilarAsync(scope, Axis(), cancellationToken: Token));
            }
            else
            {
                Assert.NotEqual(old.Id, Assert.IsType<CacheEntry>(found.Entry).Id);
                await store.RemoveScopeAsync(scope, Token);
            }
        }

        // Half of the writes start before the removal, half while it runs, and one after it, all with the token read before it.
        async Task<T> RaceAsync<T>(Func<int, string> question, IReadOnlyCollection<string>? tags, Func<Task<T>> remove)
        {
            var stale = new CacheEntryOptions { ExpectedScopeVersion = await store.GetScopeVersionAsync(scope, Token), Tags = tags };
            Task<StoreResult> Write(int writer) => store.TryStoreAsync(scope, question(writer), response, Axis(), stale, Token).AsTask();

            List<Task<StoreResult>> writes = [.. Enumerable.Range(0, half).Select(Write)];
            Task<T> removal = Task.Run(remove, Token);
            writes.AddRange(Enumerable.Range(half, half).Select(Write));
            T removed = await removal;
            writes.Add(Write(SemdisTestingConstants.Limits.StressWriters));
            StoreResult[] results = await Task.WhenAll(writes);

            Assert.All(results, result => Assert.True(result.IsStored || result.Status == StoreStatus.RejectedStaleScope));
            return removed;
        }
    }

    /// <summary>A write that is rejected for a stale token changes nothing: the entry it would have replaced still answers.</summary>
    [Fact]
    public async Task RejectedReplaceKeepsTheOldEntry()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        CacheEntry old = await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, Axis());
        CacheEntry other = await PutAsync(store, scope, SemdisTestingConstants.Texts.SecondQuestion, VectorAt(SemdisTestingConstants.Cosines.Far));
        var stale = new CacheEntryOptions { ExpectedScopeVersion = await store.GetScopeVersionAsync(scope, Token) };
        Assert.True(await store.RemoveAsync(scope, other.Id, Token));

        StoreResult rejected = await store.TryStoreAsync(scope, SemdisTestingConstants.Texts.Question, new CachedResponse(SemdisTestingConstants.Texts.SecondAnswer), Axis(), stale, Token);

        Assert.Equal(StoreStatus.RejectedStaleScope, rejected.Status);
        CacheLookupResult exact = await store.FindExactAsync(scope, SemdisTestingConstants.Texts.Question, Token);
        Assert.Equal(old.Id, exact.Entry?.Id);
        Assert.Equal(SemdisTestingConstants.Texts.Answer, exact.Entry?.Response.Text);
        Assert.Equal(old.Id, (await store.FindSimilarAsync(scope, Axis(), cancellationToken: Token)).Entry?.Id);
    }

    /// <summary>When two calls remove one entry at once, exactly one of them returns <see langword="true"/>.</summary>
    [Fact]
    public async Task ConcurrentRemovalsOfOneEntryReportItOnce()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        for (int round = 0; round < SemdisTestingConstants.Limits.DoubleRemoveRounds; round++)
        {
            CacheEntry entry = await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, Axis());
            Task<bool> Remove() => Task.Run(async () => await store.RemoveAsync(scope, entry.Id, Token), Token);

            bool[] removed = await Task.WhenAll(Remove(), Remove());

            Assert.Single(removed, true);
            AssertMiss(await store.FindExactAsync(scope, SemdisTestingConstants.Texts.Question, Token));
        }
    }

    /// <summary>
    /// A second store of the same cache sees the first one's entries and scope version, its invalidations hide them from the first,
    /// and a write through the first with a token read before them is rejected. Runs only when
    /// <see cref="SharesDataBetweenStores"/> is <see langword="true"/>.
    /// </summary>
    [Fact]
    public async Task SecondStoreInstanceSeesTheSameData()
    {
        Assert.SkipUnless(SharesDataBetweenStores, SemdisTestingConstants.Skips.NoSharedData);
        ISemdisStore first = CreateStore();
        ISemdisStore second = OpenSameCache();
        CacheScope scope = ScopeFor();
        CacheEntry entry = await PutAsync(first, scope, SemdisTestingConstants.Texts.Question, Axis());

        Assert.Equal(entry.Id, (await second.FindExactAsync(scope, SemdisTestingConstants.Texts.Question, Token)).Entry?.Id);
        Assert.Equal(entry.Id, (await second.FindSimilarAsync(scope, Axis(), cancellationToken: Token)).Entry?.Id);
        long before = await first.GetScopeVersionAsync(scope, Token);
        Assert.Equal(before, await second.GetScopeVersionAsync(scope, Token));

        Assert.True(await second.RemoveAsync(scope, entry.Id, Token));

        AssertMiss(await first.FindExactAsync(scope, SemdisTestingConstants.Texts.Question, Token));
        AssertMiss(await first.FindSimilarAsync(scope, Axis(), cancellationToken: Token));
        long after = await second.GetScopeVersionAsync(scope, Token);
        Assert.NotEqual(before, after);
        Assert.Equal(after, await first.GetScopeVersionAsync(scope, Token));
        var stale = new CacheEntryOptions { ExpectedScopeVersion = before };
        StoreResult late = await first.TryStoreAsync(scope, SemdisTestingConstants.Texts.Question, new CachedResponse(SemdisTestingConstants.Texts.Answer), Axis(), stale, Token);
        Assert.Equal(StoreStatus.RejectedStaleScope, late.Status);
        AssertMiss(await second.FindExactAsync(scope, SemdisTestingConstants.Texts.Question, Token));
    }

    /// <summary>
    /// Two caches keep their data apart, although their scopes are equal: a scope fingerprint does not include the cache name. An
    /// entry of one is a miss in the other, is not counted there, and survives the other's removal of the scope and compaction.
    /// </summary>
    [Fact]
    public async Task CachesDoNotShareEntries()
    {
        ISemdisStore first = CreateStore();
        ISemdisStore second = CreateStore();
        CacheScope scope = ScopeFor();
        CacheEntry entry = await PutAsync(first, scope, SemdisTestingConstants.Texts.Question, Axis());

        AssertMiss(await second.FindExactAsync(scope, SemdisTestingConstants.Texts.Question, Token));
        AssertMiss(await second.FindSimilarAsync(scope, Axis(), cancellationToken: Token));
        Assert.Equal(0, (await second.GetStatsAsync(Token)).EntryCount);
        await second.RemoveScopeAsync(scope, Token);
        await second.CompactAsync(Token);

        Assert.Equal(entry.Id, (await first.FindExactAsync(scope, SemdisTestingConstants.Texts.Question, Token)).Entry?.Id);
    }

    /// <summary>
    /// Removals by tag that run at once on one scope each raise its version. A store that writes the version in a step after the one
    /// that checked it loses some of them, and with a lost removal an answer can come back.
    /// </summary>
    [Fact]
    public async Task ConcurrentRemovalsByTagEachRaiseTheScopeVersion()
    {
        RequireCapability(StoreCapabilities.Tags, SemdisTestingConstants.Skips.NoTags);
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        for (int round = 0; round < SemdisTestingConstants.Limits.ConcurrentInvalidationRounds; round++)
        {
            long before = await store.GetScopeVersionAsync(scope, Token);

            await Task.WhenAll(Enumerable.Range(0, SemdisTestingConstants.Limits.ConcurrentInvalidations)
                .Select(number => Task.Run(
                    async () => await store.RemoveByTagAsync(scope, SemdisTestingConstants.Texts.TagRefunds + number.ToString(CultureInfo.InvariantCulture), Token),
                    Token)));

            long after = await store.GetScopeVersionAsync(scope, Token);
            Assert.True(after - before >= SemdisTestingConstants.Limits.ConcurrentInvalidations);
        }
    }

    private static string Numbered(int number) => SemdisTestingConstants.Texts.Question + number.ToString(CultureInfo.InvariantCulture);

    private static Task InParallelAsync(int count, Func<int, Task> action)
        => Parallel.ForEachAsync(
            Enumerable.Range(0, count),
            new ParallelOptions { MaxDegreeOfParallelism = SemdisTestingConstants.Limits.Parallelism, CancellationToken = Token },
            (number, _) => new ValueTask(action(number)));
}
