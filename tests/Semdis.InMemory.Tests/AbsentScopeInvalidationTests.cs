using System.Collections.Concurrent;

namespace Semdis.InMemory.Tests;

/// <summary>
/// Invalidating a scope that has no partition (or dropping an empty one) must reject late writes to that scope
/// and to no other scope, except when the bounded per-scope record overflows and the store falls back to
/// raising its cache-wide floor.
/// </summary>
public sealed class AbsentScopeInvalidationTests
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);

    private static StoreResult LateStore(InMemoryStore cache, CacheScope scope, long token, string question = TestData.ReturnQuestion) =>
        cache.TryStore(scope, question, TestData.ReturnAnswer, TestData.ReturnVector, new CacheEntryOptions { ExpectedScopeVersion = token });

    private static CacheScope Tenant(string tenant) => TestData.Scope(tenant: tenant);

    [Fact]
    public void Cold_Write_Survives_Another_Tenants_Absent_Scope_Invalidation()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope b = Tenant("tenant-b");
        CacheScope x = Tenant("tenant-a-unrelated");
        long tokenB = cache.GetScopeVersion(b);
        long tokenX = cache.GetScopeVersion(x);

        // Tenant A invalidates an empty scope while tenant B's model call is in flight.
        Assert.Equal(0, cache.RemoveScope(x));
        Assert.Equal(0, cache.RemoveByTag(Tenant("tenant-a-other"), "orders"));

        Assert.Equal(tokenB, cache.GetScopeVersion(b));
        Assert.Equal(StoreStatus.Stored, LateStore(cache, b, tokenB).Status);
        Assert.Equal(StoreStatus.RejectedStaleScope, LateStore(cache, x, tokenX).Status);
        Assert.Equal(1, cache.Count);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Same_Scope_Late_Write_Is_Rejected_After_Absent_Scope_Invalidation_Among_Others()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = Tenant("target");
        long stale = cache.GetScopeVersion(scope);

        cache.RemoveScope(Tenant("noise-1"));
        Assert.Equal(0, cache.RemoveByTag(scope, "t"));
        cache.RemoveScope(Tenant("noise-2"));
        long fresh = cache.GetScopeVersion(scope);
        cache.Compact();

        Assert.NotEqual(stale, fresh);
        Assert.Equal(StoreStatus.RejectedStaleScope, LateStore(cache, scope, stale).Status);
        Assert.Equal(StoreStatus.Stored, LateStore(cache, scope, fresh).Status);
        Assert.Equal(fresh, cache.GetScopeVersion(scope));
        Assert.Equal(StoreStatus.RejectedStaleScope, LateStore(cache, scope, stale, "another question").Status);
        Assert.Equal(1, cache.Count);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Rejected_Stale_Write_To_An_Absent_Scope_Leaves_No_Empty_Partition()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = Tenant("target");
        long stale = cache.GetScopeVersion(scope);
        cache.RemoveScope(scope);

        Assert.Equal(StoreStatus.RejectedStaleScope, LateStore(cache, scope, stale).Status);

        Assert.Equal(0, cache.PartitionCount);
        Assert.Equal(StoreStatus.Stored, LateStore(cache, scope, cache.GetScopeVersion(scope)).Status);
        Assert.Equal(1, cache.PartitionCount);
    }

    [Fact]
    public void Compact_Dropping_A_Bumped_Partition_Does_Not_Reject_Other_Absent_Scopes_Tokens()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope dropped = Tenant("dropped");
        CacheScope cold = Tenant("cold");
        cache.Store(dropped, TestData.UnrelatedQuestion, TestData.Answer("x"), TestData.UnrelatedVector);
        long droppedToken = cache.GetScopeVersion(dropped);
        long coldToken = cache.GetScopeVersion(cold);

        cache.RemoveScope(dropped);
        cache.Compact();

        Assert.Equal(0, cache.PartitionCount);
        Assert.Equal(StoreStatus.Stored, LateStore(cache, cold, coldToken).Status);
        Assert.Equal(StoreStatus.RejectedStaleScope, LateStore(cache, dropped, droppedToken).Status);
        cache.ValidateInvariants();
    }

    [Fact]
    public void A_Scopes_Version_Never_Goes_Back_Across_Records_Partitions_And_Drops()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = Tenant("target");
        var tokens = new List<long> { cache.GetScopeVersion(scope) };

        void Invalidated(Action invalidate)
        {
            invalidate();
            long next = cache.GetScopeVersion(scope);
            Assert.True(next > tokens[^1], $"version went from {tokens[^1]} to {next}");
            tokens.Add(next);
        }

        void Unchanged(Action action)
        {
            action();
            Assert.Equal(tokens[^1], cache.GetScopeVersion(scope));
        }

        Invalidated(() => cache.RemoveScope(scope)); // absent: recorded
        Unchanged(() => cache.RemoveScope(Tenant("noise")));
        Unchanged(() => cache.Store(scope, TestData.UnrelatedQuestion, TestData.Answer("x"), TestData.UnrelatedVector)); // partition created from the record
        Invalidated(() => cache.RemoveScope(scope)); // partition bumped, now empty
        Unchanged(() => cache.Compact()); // partition dropped: its version is recorded
        Invalidated(() => cache.RemoveByTag(scope, "t")); // absent again
        Unchanged(() => cache.Compact());
        Unchanged(() => cache.Store(scope, TestData.UnrelatedQuestion, TestData.Answer("x"), TestData.UnrelatedVector));

        for (int i = 0; i < tokens.Count - 1; i++)
        {
            Assert.Equal(StoreStatus.RejectedStaleScope, LateStore(cache, scope, tokens[i]).Status);
        }

        Assert.Equal(StoreStatus.Stored, LateStore(cache, scope, tokens[^1]).Status);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Record_Overflow_Falls_Back_To_The_Floor_And_Stays_Safe()
    {
        const int Cap = InMemoryConstants.Store.AbsentScopeVersionCap;
        InMemoryStore cache = TestData.Cache();
        CacheScope untouched = Tenant("untouched");
        CacheScope first = Tenant("scope-0");
        long untouchedToken = cache.GetScopeVersion(untouched);
        var stale = new long[Cap + 1];
        for (int i = 0; i <= Cap; i++)
        {
            stale[i] = cache.GetScopeVersion(Tenant("scope-" + i));
        }

        cache.RemoveScope(first);
        long firstAfterInvalidation = cache.GetScopeVersion(first);
        for (int i = 1; i <= Cap; i++)
        {
            cache.RemoveScope(Tenant("scope-" + i)); // the last one overflows the record
        }

        // Every invalidated scope still rejects its old token, and none of its versions went back.
        Assert.True(cache.GetScopeVersion(first) >= firstAfterInvalidation);
        for (int i = 0; i <= Cap; i++)
        {
            Assert.Equal(StoreStatus.RejectedStaleScope, LateStore(cache, Tenant("scope-" + i), stale[i]).Status);
        }

        // The fallback is the old, conservative behaviour: a token of an untouched absent scope is rejected too.
        Assert.Equal(StoreStatus.RejectedStaleScope, LateStore(cache, untouched, untouchedToken).Status);
        Assert.Equal(0, cache.PartitionCount);

        // Fresh tokens work again, and the record keeps working after the overflow.
        long freshUntouched = cache.GetScopeVersion(untouched);
        long freshFirst = cache.GetScopeVersion(first);
        cache.RemoveScope(Tenant("after-overflow"));
        Assert.Equal(StoreStatus.Stored, LateStore(cache, untouched, freshUntouched).Status);
        Assert.Equal(StoreStatus.Stored, LateStore(cache, first, freshFirst).Status);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Concurrent_Absent_Scope_Invalidations_Reject_Only_Their_Own_Late_Writes()
    {
        const int Rounds = 20;
        const int Writers = 8;
        const int Victims = 8;
        const int NoiseScopes = 32;

        for (int round = 0; round < Rounds; round++)
        {
            InMemoryStore cache = TestData.Cache();
            CacheScope[] own = [.. Enumerable.Range(0, Writers).Select(i => Tenant("writer-" + i))];
            CacheScope[] victims = [.. Enumerable.Range(0, Victims).Select(i => Tenant("victim-" + i))];
            long[] ownTokens = [.. own.Select(cache.GetScopeVersion)];
            long[] victimTokens = [.. victims.Select(cache.GetScopeVersion)];
            ConcurrentQueue<string> failures = new();

            RunParallel(Writers + 3, thread =>
            {
                if (thread < Writers)
                {
                    // Cold writes whose scopes nobody invalidates must all be stored.
                    for (int i = 0; i < 20; i++)
                    {
                        StoreResult result = LateStore(cache, own[thread], ownTokens[thread], $"question {i}");
                        if (!result.IsStored)
                        {
                            failures.Enqueue($"writer {thread} store {i}: {result.Status}");
                        }

                        // Late writes to victims race their invalidation: stored before it (then removed by it) or rejected.
                        int v = (thread + i) % Victims;
                        LateStore(cache, victims[v], victimTokens[v], $"late {thread}-{i}");
                    }
                }
                else if (thread == Writers)
                {
                    foreach (CacheScope victim in victims)
                    {
                        cache.RemoveScope(victim);
                    }
                }
                else
                {
                    // Noise: other tenants invalidate absent scopes, fill and empty partitions, and compact.
                    for (int i = 0; i < 200; i++)
                    {
                        CacheScope noise = Tenant($"noise-{thread}-{i % NoiseScopes}");
                        cache.RemoveByTag(noise, "t");
                        cache.Store(noise, TestData.UnrelatedQuestion, TestData.Answer("n"), TestData.UnrelatedVector);
                        cache.RemoveScope(noise);
                        if (i % 16 == 0)
                        {
                            cache.Compact();
                        }
                    }
                }
            });

            Assert.Empty(failures);
            for (int v = 0; v < Victims; v++)
            {
                Assert.NotEqual(victimTokens[v], cache.GetScopeVersion(victims[v]));
                Assert.Equal(StoreStatus.RejectedStaleScope, LateStore(cache, victims[v], victimTokens[v], "after").Status);
                for (int w = 0; w < Writers; w++)
                {
                    for (int i = 0; i < 20; i++)
                    {
                        Assert.False(cache.FindExact(victims[v], $"late {w}-{i}").IsHit, $"stale write resurrected in victim {v}");
                    }
                }
            }

            for (int w = 0; w < Writers; w++)
            {
                Assert.Equal(ownTokens[w], cache.GetScopeVersion(own[w]));
            }

            cache.ValidateInvariants();
        }
    }

    /// <summary>Runs <paramref name="worker"/> on <paramref name="threads"/> dedicated threads released together by a barrier.</summary>
    private static void RunParallel(int threads, Action<int> worker)
    {
        ConcurrentQueue<Exception> errors = new();
        using Barrier barrier = new(threads);
        Thread[] pool = new Thread[threads];
        for (int t = 0; t < threads; t++)
        {
            int index = t;
            pool[t] = new Thread(() =>
            {
                try
                {
                    barrier.SignalAndWait();
                    worker(index);
                }
                catch (Exception ex)
                {
                    errors.Enqueue(ex);
                }
            })
            {
                IsBackground = true,
            };
            pool[t].Start();
        }

        foreach (Thread thread in pool)
        {
            Assert.True(thread.Join(s_timeout), "Worker did not finish in time.");
        }

        if (!errors.IsEmpty)
        {
            throw new AggregateException(errors);
        }
    }
}
