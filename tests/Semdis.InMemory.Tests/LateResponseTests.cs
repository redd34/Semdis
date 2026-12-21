using Microsoft.Extensions.Time.Testing;

namespace Semdis.InMemory.Tests;

public sealed class LateResponseTests
{
    private static CacheEntryOptions Token(long version) => new() { ExpectedScopeVersion = version };

    private static StoreResult LateStore(InMemoryStore cache, CacheScope scope, long? token, string question = TestData.ReturnQuestion) =>
        cache.TryStore(
            scope,
            question,
            TestData.ReturnAnswer,
            TestData.ReturnVector,
            token is { } t ? Token(t) : null);

    private static void AssertRejected(InMemoryStore cache, StoreResult result, int expectedCount)
    {
        Assert.Equal(StoreStatus.RejectedStaleScope, result.Status);
        Assert.False(result.IsStored);
        Assert.Null(result.Entry);
        Assert.Equal(expectedCount, cache.Count);
        cache.ValidateInvariants();
    }

    [Fact]
    public void LateStore_After_RemoveScope_Is_Rejected_StaleScope()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        cache.Store(scope, TestData.UnrelatedQuestion, TestData.Answer("hours"), TestData.UnrelatedVector);
        long token = cache.GetScopeVersion(scope);

        Assert.Equal(1, cache.RemoveScope(scope));
        Assert.Equal(0, cache.Count);
        StoreResult result = LateStore(cache, scope, token);

        AssertRejected(cache, result, 0);
        ExactLookupTests.AssertMiss(cache.FindExact(scope, TestData.ReturnQuestion));
        Assert.Equal(0, cache.EstimatedBytes);
    }

    [Fact]
    public void LateStore_After_RemoveById_Is_Rejected_With_Old_Token()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        CacheEntry existing = cache.Store(scope, TestData.UnrelatedQuestion, TestData.Answer("hours"), TestData.UnrelatedVector);
        long token = cache.GetScopeVersion(scope);

        Assert.True(cache.Remove(existing.Id));
        StoreResult result = LateStore(cache, scope, token);

        AssertRejected(cache, result, 0);
    }

    [Fact]
    public void FreshToken_After_Removal_Is_Accepted()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        CacheEntry existing = cache.Store(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector);
        Assert.True(cache.Remove(existing.Id));

        long fresh = cache.GetScopeVersion(scope);
        StoreResult result = LateStore(cache, scope, fresh);

        Assert.Equal(StoreStatus.Stored, result.Status);
        Assert.True(result.IsStored);
        Assert.Equal(1, cache.Count);
        Assert.True(cache.FindExact(scope, TestData.ReturnQuestion).IsHit);
        cache.ValidateInvariants();
    }

    [Fact]
    public void FreshToken_After_RemoveScope_Is_Accepted()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        cache.RemoveScope(scope);

        StoreResult result = LateStore(cache, scope, cache.GetScopeVersion(scope));

        Assert.Equal(StoreStatus.Stored, result.Status);
        Assert.Equal(1, cache.Count);
    }

    [Fact]
    public void LateStore_After_RemoveByTag_With_Zero_Matches_Is_Still_Rejected()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        cache.Store(scope, TestData.UnrelatedQuestion, TestData.Answer("hours"), TestData.UnrelatedVector);
        long token = cache.GetScopeVersion(scope);

        Assert.Equal(0, cache.RemoveByTag(scope, "never-used-tag"));
        StoreResult result = cache.TryStore(
            scope,
            TestData.ReturnQuestion,
            TestData.ReturnAnswer,
            TestData.ReturnVector,
            new CacheEntryOptions { ExpectedScopeVersion = token, Tags = ["never-used-tag"] });

        AssertRejected(cache, result, 1);
        Assert.NotEqual(token, cache.GetScopeVersion(scope));
    }

    [Fact]
    public void LateStore_After_RemoveByTag_With_Matches_Is_Rejected()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        cache.Store(scope, TestData.UnrelatedQuestion, TestData.Answer("hours"), TestData.UnrelatedVector, new CacheEntryOptions { Tags = ["hours"] });
        long token = cache.GetScopeVersion(scope);

        Assert.Equal(1, cache.RemoveByTag(scope, "hours"));

        AssertRejected(cache, LateStore(cache, scope, token), 0);
    }

    [Fact]
    public void LateStore_Without_Token_Is_Accepted()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        cache.RemoveScope(scope);

        StoreResult tokenless = LateStore(cache, scope, null);
        CacheEntry viaStore = cache.Store(scope, TestData.UnrelatedQuestion, TestData.Answer("hours"), TestData.UnrelatedVector);

        Assert.Equal(StoreStatus.Stored, tokenless.Status);
        Assert.NotNull(viaStore);
        Assert.Equal(2, cache.Count);
    }

    [Fact]
    public void Token_For_Never_Used_Scope_Is_Rejected_After_RemoveScope()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        long token = cache.GetScopeVersion(scope);

        Assert.Equal(0, cache.RemoveScope(scope));
        StoreResult result = LateStore(cache, scope, token);

        AssertRejected(cache, result, 0);
        Assert.NotEqual(token, cache.GetScopeVersion(scope));
    }

    [Fact]
    public void Token_For_Never_Used_Scope_Is_Rejected_After_RemoveByTag_Even_With_Zero_Matches()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        long token = cache.GetScopeVersion(scope);

        Assert.Equal(0, cache.RemoveByTag(scope, "x"));

        AssertRejected(cache, LateStore(cache, scope, token), 0);
    }

    [Fact]
    public void Remove_Of_Unknown_Id_Does_Not_Bump_Version()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        cache.Store(scope, TestData.UnrelatedQuestion, TestData.Answer("hours"), TestData.UnrelatedVector);
        long token = cache.GetScopeVersion(scope);

        Assert.False(cache.Remove(Guid.NewGuid()));
        Assert.Equal(token, cache.GetScopeVersion(scope));

        CacheEntry entry = cache.Store(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector);
        Assert.True(cache.Remove(entry.Id));
        long afterRemove = cache.GetScopeVersion(scope);
        Assert.False(cache.Remove(entry.Id));
        Assert.Equal(afterRemove, cache.GetScopeVersion(scope));
        Assert.Equal(StoreStatus.Stored, LateStore(cache, scope, afterRemove).Status);
    }

    [Fact]
    public void Token_Survives_Compact_And_Partition_Drop()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        cache.Store(scope, TestData.UnrelatedQuestion, TestData.Answer("hours"), TestData.UnrelatedVector);
        long old = cache.GetScopeVersion(scope);

        cache.RemoveScope(scope);
        cache.Compact();

        // The partition was dropped; the floor now carries its version, so the old token still fails.
        AssertRejected(cache, LateStore(cache, scope, old), 0);

        long fresh = cache.GetScopeVersion(scope);
        Assert.NotEqual(old, fresh);
        StoreResult accepted = LateStore(cache, scope, fresh);
        Assert.Equal(StoreStatus.Stored, accepted.Status);
        Assert.Equal(1, cache.Count);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Token_Taken_After_Compact_And_Used_Later_Is_Accepted()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        cache.RemoveScope(scope);
        cache.Compact();
        long token = cache.GetScopeVersion(scope);

        cache.Compact();

        Assert.Equal(StoreStatus.Stored, LateStore(cache, scope, token).Status);
    }

    [Fact]
    public void Token_Taken_Before_Remove_Then_Compacted_Twice_Is_Still_Rejected()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        CacheEntry entry = cache.Store(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector);
        long old = cache.GetScopeVersion(scope);
        Assert.True(cache.Remove(entry.Id));

        cache.Compact();
        cache.Compact();

        AssertRejected(cache, LateStore(cache, scope, old), 0);
    }

    [Fact]
    public void Absent_Scope_Token_Accepted_When_No_Invalidation()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        long token = cache.GetScopeVersion(scope);

        StoreResult result = LateStore(cache, scope, token);

        Assert.Equal(StoreStatus.Stored, result.Status);
        Assert.Equal(1, cache.Count);
    }

    [Fact]
    public void Absent_Scope_Token_Accepted_After_Compact_With_No_Invalidation()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        long token = cache.GetScopeVersion(scope);

        cache.Compact();

        Assert.Equal(StoreStatus.Stored, LateStore(cache, scope, token).Status);
    }

    [Fact]
    public void Replace_Expiry_Eviction_Compact_Do_Not_Bump_Version()
    {
        var time = new FakeTimeProvider();
        var cache = new InMemoryStore(new InMemoryStoreOptions
        {
            SimilarityThreshold = TestData.Threshold,
            TimeProvider = time,
            MaxEntries = 2,
        });
        CacheScope scope = TestData.Scope();
        long token = cache.GetScopeVersion(scope);

        // Store, then replace the same question.
        Assert.Equal(StoreStatus.Stored, LateStore(cache, scope, token).Status);
        Assert.Equal(token, cache.GetScopeVersion(scope));
        Assert.Equal(StoreStatus.Replaced, LateStore(cache, scope, token).Status);
        Assert.Equal(token, cache.GetScopeVersion(scope));

        // Expiry: a short-lived entry expires and is physically drained.
        cache.TryStore(
            scope,
            TestData.UnrelatedQuestion,
            TestData.Answer("hours"),
            TestData.UnrelatedVector,
            new CacheEntryOptions { TimeToLive = TimeSpan.FromSeconds(10), ExpectedScopeVersion = token });
        time.Advance(TimeSpan.FromSeconds(11));
        Assert.Equal(1, cache.Compact());
        Assert.Equal(token, cache.GetScopeVersion(scope));

        // Eviction: capacity 2, store three distinct questions.
        for (int i = 0; i < 3; i++)
        {
            Assert.True(LateStore(cache, scope, token, $"question number {i}").IsStored);
        }

        Assert.Equal(2, cache.Count);
        Assert.Equal(token, cache.GetScopeVersion(scope));

        // Compact does not bump a non-empty partition either.
        cache.Compact();
        Assert.Equal(token, cache.GetScopeVersion(scope));
        cache.ValidateInvariants();
    }

    [Fact]
    public void Compact_Dropping_An_Unbumped_Empty_Partition_Does_Not_Reject_Its_Token()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        long token = cache.GetScopeVersion(scope);
        cache.FindExact(scope, TestData.ReturnQuestion);

        cache.Compact();

        Assert.Equal(StoreStatus.Stored, LateStore(cache, scope, token).Status);
    }

    [Fact]
    public void Store_With_ExpectedScopeVersion_Throws_ArgumentException()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();

        Assert.Throws<ArgumentException>(() => cache.Store(
            scope,
            TestData.ReturnQuestion,
            TestData.ReturnAnswer,
            TestData.ReturnVector,
            Token(cache.GetScopeVersion(scope))));

        Assert.Equal(0, cache.Count);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Versions_Are_Per_Scope_Invalidating_One_Scope_Does_Not_Reject_Another_Scopes_Token()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope a = TestData.Scope(tenant: "contoso");
        CacheScope b = TestData.Scope(tenant: "fabrikam");
        cache.Store(a, TestData.UnrelatedQuestion, TestData.Answer("a"), TestData.UnrelatedVector);
        cache.Store(b, TestData.UnrelatedQuestion, TestData.Answer("b"), TestData.UnrelatedVector);
        long tokenA = cache.GetScopeVersion(a);
        long tokenB = cache.GetScopeVersion(b);

        cache.RemoveScope(a);

        Assert.NotEqual(tokenA, cache.GetScopeVersion(a));
        Assert.Equal(tokenB, cache.GetScopeVersion(b));
        AssertRejected(cache, LateStore(cache, a, tokenA), 1);
        Assert.Equal(StoreStatus.Stored, LateStore(cache, b, tokenB).Status);
    }

    [Fact]
    public void Versions_Are_Strictly_Increasing_And_Unique_Across_Scopes()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope a = TestData.Scope(tenant: "contoso");
        CacheScope b = TestData.Scope(tenant: "fabrikam");
        var seen = new HashSet<long>();

        for (int i = 0; i < 5; i++)
        {
            cache.RemoveScope(a);
            Assert.True(seen.Add(cache.GetScopeVersion(a)));
            cache.RemoveScope(b);
            Assert.True(seen.Add(cache.GetScopeVersion(b)));
        }
    }

    [Fact]
    public void Invalidating_Another_Absent_Scope_And_Compacting_Does_Not_Reject_Tokens_Of_Absent_Scopes()
    {
        // Invalidating a scope with no partition is remembered for that scope alone, not by raising a
        // cache-wide floor, so a cold write to an untouched scope keeps its token.
        InMemoryStore cache = TestData.Cache();
        CacheScope absent = TestData.Scope(tenant: "never-used");
        CacheScope other = TestData.Scope(tenant: "other");
        long absentToken = cache.GetScopeVersion(absent);

        cache.RemoveScope(other);
        cache.Compact();

        Assert.Equal(absentToken, cache.GetScopeVersion(absent));
        Assert.Equal(StoreStatus.Stored, LateStore(cache, absent, absentToken).Status);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Compact_Does_Not_Reject_Token_Of_Live_Partition_In_Another_Scope()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope live = TestData.Scope(tenant: "live");
        CacheScope other = TestData.Scope(tenant: "other");
        cache.Store(live, TestData.UnrelatedQuestion, TestData.Answer("x"), TestData.UnrelatedVector);
        long token = cache.GetScopeVersion(live);

        cache.RemoveScope(other);
        cache.Compact();

        Assert.Equal(token, cache.GetScopeVersion(live));
        Assert.Equal(StoreStatus.Stored, LateStore(cache, live, token).Status);
    }

    [Fact]
    public async Task Concurrent_RemoveScope_And_LateStores_Never_Resurrect()
    {
        const int Rounds = 20;
        const int Writers = 4;
        const int StoresPerWriter = 100;

        for (int round = 0; round < Rounds; round++)
        {
            InMemoryStore cache = TestData.Cache();
            CacheScope scope = TestData.Scope();
            long preInvalidation = await cache.GetScopeVersionAsync(scope, TestContext.Current.CancellationToken);
            var start = new Barrier(Writers + 1);
            var storedEntries = new System.Collections.Concurrent.ConcurrentBag<(CacheEntry Entry, long Token)>();
            var tasks = new List<Task>();

            for (int w = 0; w < Writers; w++)
            {
                int writer = w;
                tasks.Add(Task.Factory.StartNew(
                    () =>
                    {
                        start.SignalAndWait();
                        for (int i = 0; i < StoresPerWriter; i++)
                        {
                            // Half of the writers refresh their token each iteration (legitimate
                            // fresh fills); the others keep the stale pre-invalidation token.
                            long token = writer % 2 == 0 ? cache.GetScopeVersion(scope) : preInvalidation;
                            StoreResult r = cache.TryStore(
                                scope,
                                $"question {writer}-{i}",
                                TestData.Answer($"a{writer}-{i}"),
                                TestData.ReturnVector,
                                Token(token));
                            if (r.IsStored)
                            {
                                storedEntries.Add((r.Entry, token));
                            }
                        }
                    },
                    CancellationToken.None,
                    TaskCreationOptions.LongRunning,
                    TaskScheduler.Default));
            }

            tasks.Add(Task.Factory.StartNew(
                () =>
                {
                    start.SignalAndWait();
                    cache.RemoveScope(scope);
                },
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default));

            await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

            long finalVersion = await cache.GetScopeVersionAsync(scope, TestContext.Current.CancellationToken);
            Assert.NotEqual(preInvalidation, finalVersion);

            // Every accepted store must have carried the version current when it was stored. After
            // the single RemoveScope, a surviving entry's token must therefore be the final version,
            // and no entry stored with the pre-invalidation token can remain.
            foreach ((CacheEntry entry, long token) in storedEntries)
            {
                bool survives = (await cache.FindExactAsync(scope, entry.Question, TestContext.Current.CancellationToken)) is { IsHit: true } hit && ReferenceEquals(hit.Entry, entry);
                if (token == preInvalidation)
                {
                    // Accepted before RemoveScope ran; it must have been wiped by it.
                    Assert.False(survives, "An entry stored under the stale token survived RemoveScope.");
                }
                else
                {
                    Assert.Equal(finalVersion, token);
                }
            }

            Assert.Equal(storedEntries.Count(s => s.Token != preInvalidation && cache.FindExact(scope, s.Entry.Question).IsHit), cache.Count);
            cache.ValidateInvariants();

            // After the dust settles a stale token is always rejected.
            AssertRejected(cache, LateStore(cache, scope, preInvalidation, "after the race"), cache.Count);
        }
    }

    [Fact]
    public async Task Concurrent_RemoveScope_And_Compact_Never_Let_Stale_Tokens_Through()
    {
        const int Rounds = 20;

        for (int round = 0; round < Rounds; round++)
        {
            InMemoryStore cache = TestData.Cache();
            CacheScope scope = TestData.Scope();
            long stale = await cache.GetScopeVersionAsync(scope, TestContext.Current.CancellationToken);
            var start = new Barrier(3);
            int accepted = 0;

            Task writer = Task.Factory.StartNew(
                () =>
                {
                    start.SignalAndWait();
                    for (int i = 0; i < 200; i++)
                    {
                        if (cache.TryStore(scope, $"q{i}", TestData.ReturnAnswer, TestData.ReturnVector, Token(stale)).IsStored)
                        {
                            Interlocked.Increment(ref accepted);
                        }
                    }
                },
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
            Task remover = Task.Factory.StartNew(
                () =>
                {
                    start.SignalAndWait();
                    cache.RemoveScope(scope);
                },
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
            Task compactor = Task.Factory.StartNew(
                () =>
                {
                    start.SignalAndWait();
                    for (int i = 0; i < 50; i++)
                    {
                        cache.Compact();
                    }
                },
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);

            await Task.WhenAll(writer, remover, compactor).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

            // Whatever interleaving happened, no entry accepted under the stale token may remain.
            Assert.Equal(0, cache.Count);
            AssertRejected(cache, LateStore(cache, scope, stale), 0);
            cache.ValidateInvariants();
        }
    }
}
