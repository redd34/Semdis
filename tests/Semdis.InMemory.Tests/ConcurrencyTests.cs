using System.Collections.Concurrent;
using Microsoft.Extensions.Time.Testing;

namespace Semdis.InMemory.Tests;

public sealed class ConcurrencyTests
{
    // Only there to end a deadlock. Where other test projects take the processors, a thread can lose its turn while it holds a lock, for up to a second
    // each time: on Windows in CI, a test that takes 1 second alone has taken 30.
    private static readonly TimeSpan s_timeout = TimeSpan.FromMinutes(2);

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

    private static string ScopeId(CacheScope scope) =>
        $"{scope.TenantId}|{scope.AuthorizationScope}|{scope.KnowledgeRevision}";

    private static float[] VectorFor(int k)
    {
        float[] v = new float[TestData.Dimensions];
        for (int i = 0; i < v.Length; i++)
        {
            v[i] = ((((k * 7) + (i * 3)) % 11) + 1) / 11f;
        }

        return v;
    }

    private static void AssertNormalizedDirection(ReadOnlySpan<float> actual, float[] raw)
    {
        double norm = 0;
        foreach (float f in raw)
        {
            norm += f * f;
        }

        norm = Math.Sqrt(norm);
        Assert.Equal(raw.Length, actual.Length);
        for (int i = 0; i < raw.Length; i++)
        {
            Assert.Equal(raw[i] / norm, actual[i], 4);
        }
    }

    [Fact]
    public void C3_TenThousandConcurrentRequests_NoCrossBoundaryResults()
    {
        const int Tenants = 50;
        const int Groups = 4;
        const int Revisions = 3;
        const int StoringGroups = 3; // group index 3 never stores anything.
        const int TotalOps = 10_000;
        const int Threads = 16;

        List<CacheScope> scopes = [];
        for (int t = 0; t < Tenants; t++)
        {
            for (int g = 0; g < Groups; g++)
            {
                for (int r = 0; r < Revisions; r++)
                {
                    scopes.Add(TestData.Scope($"tenant-{t}", $"group-{g}", $"rev-{r}"));
                }
            }
        }

        Assert.Equal(600, scopes.Count);
        InMemoryStore cache = TestData.Cache();
        float[] vector = TestData.ReturnVector;
        int opsPerThread = TotalOps / Threads;
        int hits = 0;
        int neverStoredHits = 0;

        RunParallel(Threads, thread =>
        {
            Random rng = new(1000 + thread);
            for (int i = 0; i < opsPerThread; i++)
            {
                CacheScope requested = scopes[rng.Next(scopes.Count)];
                // Use a distinct (equal, not reference-identical) instance half of the time.
                CacheScope probe = rng.Next(2) == 0
                    ? requested
                    : TestData.Scope(requested.TenantId, requested.AuthorizationScope, requested.KnowledgeRevision);
                bool neverStores = requested.AuthorizationScope == "group-3";
                int op = rng.Next(4);
                if (op == 0 && !neverStores)
                {
                    StoreResult stored = cache.TryStore(probe, TestData.ReturnQuestion, TestData.Answer("scope=" + ScopeId(requested)), vector);
                    Assert.True(stored.IsStored);
                    Assert.True(stored.Entry.Scope.Equals(requested));
                    continue;
                }

                CacheLookupResult result = op == 1 ? cache.FindExact(probe, TestData.ReturnQuestion) : cache.FindSimilar(probe, TestData.ReturnParaphraseVector);
                if (!result.IsHit)
                {
                    continue;
                }

                Interlocked.Increment(ref hits);
                if (neverStores)
                {
                    Interlocked.Increment(ref neverStoredHits);
                }

                Assert.True(ReferenceEquals(result.Entry.Scope, requested) || result.Entry.Scope.Equals(requested));
                Assert.Equal("scope=" + ScopeId(requested), result.Entry.Response.Text);
            }
        });

        Assert.Equal(0, neverStoredHits);
        Assert.True(hits > 0);

        // Final deterministic pass: every storing scope hits on both paths with its own text; others miss on both.
        foreach (CacheScope scope in scopes)
        {
            CacheLookupResult exact = cache.FindExact(scope, TestData.ReturnQuestion);
            CacheLookupResult semantic = cache.FindSimilar(scope, TestData.ReturnVector);
            if (scope.AuthorizationScope == "group-3")
            {
                ExactLookupTests.AssertMiss(exact);
                ExactLookupTests.AssertMiss(semantic);
            }
            else if (exact.IsHit)
            {
                Assert.Equal("scope=" + ScopeId(scope), exact.Entry.Response.Text);
                Assert.True(semantic.IsHit);
                Assert.Equal("scope=" + ScopeId(scope), semantic.Entry.Response.Text);
            }
            else
            {
                ExactLookupTests.AssertMiss(semantic);
            }
        }

        Assert.True(cache.Count <= Tenants * StoringGroups * Revisions);
        cache.ValidateInvariants();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public void Concurrent_MixedOperations_NoExceptions_NoTornState(int seed)
    {
        const int Threads = 16;
        const int OpsPerThread = 1500;
        const int Questions = 40;

        FakeTimeProvider time = new();
        InMemoryStore cache = new(new InMemoryStoreOptions
        {
            SimilarityThreshold = 0.8f,
            TimeToLive = TimeSpan.FromSeconds(20),
            MaxEntries = 60,
            TimeProvider = time,
        });
        CacheScope[] scopes = [TestData.Scope("a"), TestData.Scope("b"), TestData.Scope("c")];

        static void Verify(CacheEntry entry, CacheScope scope)
        {
            Assert.True(entry.Scope.Equals(scope));
            int k = int.Parse(entry.Question.AsSpan(1), System.Globalization.CultureInfo.InvariantCulture);
            Assert.Equal("r" + k + ":" + ScopeId(scope), entry.Response.Text);
            AssertNormalizedDirection(entry.Embedding, VectorFor(k));
            Assert.Equal(["t" + (k % 3)], entry.Tags);
        }

        RunParallel(Threads, thread =>
        {
            Random rng = new(unchecked((seed * 7919) + thread));
            for (int i = 0; i < OpsPerThread; i++)
            {
                CacheScope scope = scopes[rng.Next(scopes.Length)];
                int k = rng.Next(Questions);
                switch (rng.Next(12))
                {
                    case 0 or 1 or 2 or 3:
                        StoreResult stored = cache.TryStore(
                            scope,
                            "q" + k,
                            TestData.Answer("r" + k + ":" + ScopeId(scope)),
                            VectorFor(k),
                            new CacheEntryOptions { Tags = ["t" + (k % 3)] });
                        if (stored.IsStored)
                        {
                            Verify(stored.Entry, scope);
                        }

                        break;
                    case 4 or 5:
                        CacheLookupResult exact = cache.FindExact(scope, "q" + k);
                        if (exact.IsHit)
                        {
                            Verify(exact.Entry, scope);
                        }

                        break;
                    case 6 or 7:
                        CacheLookupResult semantic = cache.FindSimilar(scope, VectorFor(k));
                        if (semantic.IsHit)
                        {
                            Verify(semantic.Entry, scope);
                        }

                        break;
                    case 8:
                        CacheLookupResult found = cache.FindExact(scope, "q" + k);
                        if (found.IsHit)
                        {
                            cache.Remove(found.Entry.Id);
                        }

                        break;
                    case 9:
                        if (rng.Next(10) == 0)
                        {
                            cache.RemoveScope(scope);
                        }

                        break;
                    case 10:
                        cache.RemoveByTag(scope, "t" + rng.Next(3));
                        break;
                    default:
                        if (thread == 0)
                        {
                            time.Advance(TimeSpan.FromSeconds(rng.Next(1, 8)));
                        }

                        cache.Compact();
                        Assert.True(cache.Count >= 0);
                        break;
                }
            }
        });

        cache.ValidateInvariants();
        Assert.True(cache.Count <= 60);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Concurrent_Replace_Same_Question_Count_Is_One(int seed)
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        int stored = 0;

        RunParallel(16, thread =>
        {
            Random rng = new(seed + thread);
            for (int i = 0; i < 300; i++)
            {
                StoreResult result = cache.TryStore(scope, TestData.ReturnQuestion, TestData.Answer($"w{thread}-{i}"), TestData.ReturnVector);
                Assert.True(result.Status is StoreStatus.Stored or StoreStatus.Replaced);
                Interlocked.Increment(ref stored);
                if (rng.Next(4) == 0)
                {
                    CacheLookupResult hit = cache.FindExact(scope, TestData.ReturnQuestion);
                    if (hit.IsHit)
                    {
                        Assert.StartsWith("w", hit.Entry.Response.Text, StringComparison.Ordinal);
                    }
                }
            }
        });

        Assert.Equal(16 * 300, stored);
        Assert.Equal(1, cache.Count);
        cache.ValidateInvariants();
        Assert.True(cache.FindExact(scope, TestData.ReturnQuestion).IsHit);
        Assert.True(cache.FindSimilar(scope, TestData.ReturnVector).IsHit);
    }

    [Fact]
    public void Count_Is_Exact_When_Quiescent_And_Never_Negative_Under_Contention()
    {
        const int Workers = 8;
        InMemoryStore cache = TestData.Cache();
        CacheScope[] scopes = [TestData.Scope("a"), TestData.Scope("b")];
        int minCount = int.MaxValue;
        long minBytes = long.MaxValue;
        using ManualResetEventSlim stop = new();
        Thread observer = new(() =>
        {
            while (!stop.IsSet)
            {
                minCount = Math.Min(minCount, cache.Count);
                minBytes = Math.Min(minBytes, cache.EstimatedBytes);
            }
        })
        {
            IsBackground = true,
        };
        observer.Start();

        try
        {
            RunParallel(Workers, thread =>
            {
                Random rng = new(thread);
                for (int i = 0; i < 2000; i++)
                {
                    CacheScope scope = scopes[rng.Next(2)];
                    int k = rng.Next(30);
                    switch (rng.Next(4))
                    {
                        case 0 or 1:
                            cache.TryStore(scope, "q" + k, TestData.Answer("r"), VectorFor(k), new CacheEntryOptions { Tags = ["t"] });
                            break;
                        case 2:
                            CacheLookupResult hit = cache.FindExact(scope, "q" + k);
                            if (hit.IsHit)
                            {
                                cache.Remove(hit.Entry.Id);
                            }

                            break;
                        default:
                            if (rng.Next(20) == 0)
                            {
                                cache.RemoveByTag(scope, "t");
                            }

                            break;
                    }
                }
            });
        }
        finally
        {
            stop.Set();
            observer.Join(s_timeout);
        }

        Assert.True(minCount >= 0, $"Count went negative: {minCount}");
        Assert.True(minBytes >= 0, $"EstimatedBytes went negative: {minBytes}");

        cache.ValidateInvariants();
        int live = 0;
        for (int k = 0; k < 30; k++)
        {
            foreach (CacheScope scope in scopes)
            {
                if (cache.FindExact(scope, "q" + k).IsHit)
                {
                    live++;
                }
            }
        }

        Assert.Equal(live, cache.Count);
        Assert.Equal(live, cache.RemoveScope(scopes[0]) + cache.RemoveScope(scopes[1]));
        Assert.Equal(0, cache.Count);
        Assert.Equal(0L, cache.EstimatedBytes);
    }

    /// <summary>Few questions and many removals, so tenants lose their last entry and get a new one all the time, on several threads at once.</summary>
    [Fact]
    public void Tenant_Accounting_Is_Exact_After_Concurrent_Writes_And_Removals()
    {
        const int tenants = 4;
        InMemoryStore cache = new(new InMemoryStoreOptions { SimilarityThreshold = TestData.Threshold, MaxEntries = 16, MaxTenantShare = 0.25 });
        CacheScope[] scopes = [.. Enumerable.Range(0, 2 * tenants).Select(i => TestData.Scope("tenant" + (i % tenants), revision: "kb" + (i / tenants)))];

        RunParallel(8, thread =>
        {
            Random rng = new(thread);
            for (int i = 0; i < 20_000; i++)
            {
                CacheScope scope = scopes[rng.Next(scopes.Length)];
                string question = "q" + rng.Next(8);
                switch (rng.Next(8))
                {
                    case 0:
                        cache.RemoveScope(scope);
                        break;
                    case 1 when cache.FindExact(scope, question).Entry is { } entry:
                        cache.Remove(entry.Id);
                        break;
                    case 2 when i % 50 == 0:
                        cache.Compact();
                        break;
                    default:
                        cache.Store(scope, question, TestData.Answer("answer"), TestData.ReturnVector);
                        break;
                }
            }
        });

        cache.ValidateInvariants();
        for (int tenant = 0; tenant < tenants; tenant++)
        {
            Assert.InRange(cache.RemoveScope(scopes[tenant]) + cache.RemoveScope(scopes[tenant + tenants]), 0, 4);
        }

        Assert.Equal(0, cache.TrackedTenantCount);
        Assert.Equal(0, cache.Count);
        Assert.Equal(0L, cache.EstimatedBytes);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void A_Quiet_Tenant_Keeps_Everything_While_Others_Write_At_Once_And_The_Shares_Fit_The_Cache(int tenants)
    {
        const int perTenant = 25;
        InMemoryStore cache = new(new InMemoryStoreOptions { SimilarityThreshold = TestData.Threshold, MaxEntries = perTenant * tenants, MaxTenantShare = 1.0 / tenants });
        CacheEntry[] quiet = [.. Enumerable.Range(0, perTenant).Select(i => cache.Store(TestData.Scope("quiet"), "q" + i, TestData.Answer("answer"), TestData.ReturnVector))];

        RunParallel(8, thread =>
        {
            CacheScope scope = TestData.Scope("noisy" + (thread % (tenants - 1)));
            for (int i = 0; i < 20_000; i++)
            {
                cache.Store(scope, $"n{thread}-{i}", TestData.Answer("answer"), TestData.ReturnVector);
            }
        });

        Assert.DoesNotContain(quiet, entry => entry.IsRemoved);
        Assert.Equal(perTenant * tenants, cache.Count);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Two_Step_Lookups_Find_Every_Stable_Entry_While_A_Writer_Changes_The_Scope() =>
        AssertStableEntriesAreFoundWhileAWriterChangesTheScope(new TwoStepVectorIndexFactory(), rounds: 20);

    [Fact]
    public void Hnsw_Lookups_Find_Every_Stable_Entry_While_A_Writer_Changes_The_Scope() =>
        AssertStableEntriesAreFoundWhileAWriterChangesTheScope(new HnswVectorIndexFactory(new HnswIndexOptions { MinEntries = 256, BuildCandidates = 32 }), rounds: 4); // its writes are far slower

    /// <summary>
    /// Each stable vector is always stored at least once, but every round stores it again under another question, between entries that
    /// are then removed. So live entries move between slots all the time, and each round builds what the index keeps beside the vectors and drops it again.
    /// </summary>
    private static void AssertStableEntriesAreFoundWhileAWriterChangesTheScope(IVectorIndexFactory factory, int rounds)
    {
        const int dimensions = 256;
        const int stable = 100;
        InMemoryStore cache = new(
            new InMemoryStoreOptions { SimilarityThreshold = 0.999f },
            new InMemoryStoreComponents { VectorIndexFactory = factory });
        CacheScope scope = TestData.Scope(dimensions: dimensions);
        var random = new Random(17);
        float[][] vectors = [.. Enumerable.Range(0, 600).Select(_ => Enumerable.Range(0, dimensions).Select(_ => random.NextSingle() - 0.5f).ToArray())];
        void Store(int i, string tag) =>
            cache.Store(scope, $"{tag} {i}", TestData.Answer("vector " + i), vectors[i], new CacheEntryOptions { Tags = [tag] });

        void AssertFound(int i) =>
            Assert.Equal("vector " + i, cache.FindSimilar(scope, vectors[i]).Entry?.Response.Text);

        string[] copies = ["even", "odd"];
        for (int i = 0; i < stable; i++)
        {
            Store(i, copies[1]);
        }

        bool done = false;
        RunParallel(4, worker =>
        {
            if (worker != 0)
            {
                for (int i = 0; i < stable || !Volatile.Read(ref done); i++)
                {
                    AssertFound(i % stable);
                }

                return;
            }

            try
            {
                for (int round = 0; round < rounds; round++)
                {
                    for (int i = stable; i < vectors.Length; i++)
                    {
                        Store(i, "churn");
                        if (i % 5 == 0)
                        {
                            Store((i - stable) / 5, copies[round % 2]);
                        }
                    }

                    // Now the only copy of each stable vector is one that just moved. Checking them here also gives the readers time to look.
                    Assert.Equal(stable, cache.RemoveByTag(scope, copies[1 - (round % 2)]));
                    for (int i = 0; i < stable; i++)
                    {
                        AssertFound(i);
                    }

                    Assert.Equal(vectors.Length - stable, cache.RemoveByTag(scope, "churn"));
                }
            }
            finally
            {
                Volatile.Write(ref done, true);
            }
        });

        Assert.Equal(stable, cache.Count);
        cache.ValidateInvariants();
    }
}
