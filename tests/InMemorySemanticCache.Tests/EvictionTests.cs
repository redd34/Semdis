using Microsoft.Extensions.Time.Testing;

namespace InMemorySemanticCache.Tests;

public sealed class EvictionTests
{
    private static SemanticCache CacheWithMax(int maxEntries, TimeProvider? time = null) =>
        new(new SemanticCacheOptions
        {
            SimilarityThreshold = TestData.Threshold,
            MaxEntries = maxEntries,
            TimeProvider = time ?? TimeProvider.System,
        });

    private static float[] Vec(int index)
    {
        float[] v = new float[TestData.Dimensions];
        v[index % TestData.Dimensions] = 1f;
        return v;
    }

    private static CacheEntry Put(SemanticCache cache, CacheScope scope, string question, int axis = 0, CacheEntryOptions? options = null) =>
        cache.Store(scope, question, TestData.Answer("answer " + question), Vec(axis), options);

    private static bool Exists(SemanticCache cache, CacheScope scope, string question) =>
        cache.FindExact(scope, question).IsHit;

    [Fact]
    public void Eviction_Without_Hits_Is_Insertion_Order()
    {
        SemanticCache cache = CacheWithMax(3);
        CacheScope scope = TestData.Scope();

        Put(cache, scope, "A");
        Put(cache, scope, "B");
        Put(cache, scope, "C");
        Put(cache, scope, "D");

        Assert.Equal(3, cache.Count);
        Assert.False(Exists(cache, scope, "A"));
        Assert.True(Exists(cache, scope, "B"));
        Assert.True(Exists(cache, scope, "C"));
        Assert.True(Exists(cache, scope, "D"));
        cache.ValidateInvariants();
    }

    [Fact]
    public void Eviction_Without_Hits_Continues_In_Insertion_Order()
    {
        SemanticCache cache = CacheWithMax(2);
        CacheScope scope = TestData.Scope();
        string[] names = ["A", "B", "C", "D", "E", "F"];

        foreach (string name in names)
        {
            Put(cache, scope, name);
        }

        Assert.Equal(2, cache.Count);
        foreach (string gone in names[..4])
        {
            Assert.False(Exists(cache, scope, gone));
        }

        Assert.True(Exists(cache, scope, "E"));
        Assert.True(Exists(cache, scope, "F"));
        cache.ValidateInvariants();
    }

    [Fact]
    public void Hit_Gives_Second_Chance()
    {
        SemanticCache cache = CacheWithMax(3);
        CacheScope scope = TestData.Scope();
        Put(cache, scope, "A");
        Put(cache, scope, "B");
        Put(cache, scope, "C");

        Assert.True(Exists(cache, scope, "A"));
        Put(cache, scope, "D");

        Assert.True(Exists(cache, scope, "A"));
        Assert.False(Exists(cache, scope, "B"));
        Assert.True(Exists(cache, scope, "C"));
        Assert.True(Exists(cache, scope, "D"));
        cache.ValidateInvariants();
    }

    [Fact]
    public void Semantic_Hit_Also_Gives_Second_Chance()
    {
        SemanticCache cache = CacheWithMax(3);
        CacheScope scope = TestData.Scope();
        Put(cache, scope, "A", axis: 0);
        Put(cache, scope, "B", axis: 1);
        Put(cache, scope, "C", axis: 2);

        Assert.True(cache.FindSimilar(scope, Vec(0)).IsHit);
        Put(cache, scope, "D", axis: 3);

        Assert.True(Exists(cache, scope, "A"));
        Assert.False(Exists(cache, scope, "B"));
        cache.ValidateInvariants();
    }

    [Fact]
    public void Referenced_Bit_Cleared_After_One_Reprieve()
    {
        SemanticCache cache = CacheWithMax(3);
        CacheScope scope = TestData.Scope();
        Put(cache, scope, "A");
        Put(cache, scope, "B");
        Put(cache, scope, "C");
        Assert.True(Exists(cache, scope, "A"));

        Put(cache, scope, "D"); // B evicted, A reprieved (queue: C, D, A)
        Put(cache, scope, "E"); // C evicted
        Put(cache, scope, "F"); // D evicted

        // Checking presence of A would set the bit again, so only probe the others first.
        Assert.False(Exists(cache, scope, "B"));
        Assert.False(Exists(cache, scope, "C"));
        Assert.False(Exists(cache, scope, "D"));

        Put(cache, scope, "G"); // A was not hit since its reprieve, so it goes now

        Assert.False(Exists(cache, scope, "A"));
        Assert.True(Exists(cache, scope, "E"));
        Assert.True(Exists(cache, scope, "F"));
        Assert.True(Exists(cache, scope, "G"));
        Assert.Equal(3, cache.Count);
        cache.ValidateInvariants();
    }

    [Fact]
    public void All_Entries_Referenced_Evicts_Oldest_And_Keeps_New_Entry()
    {
        SemanticCache cache = CacheWithMax(3);
        CacheScope scope = TestData.Scope();
        foreach (string name in new[] { "A", "B", "C" })
        {
            Put(cache, scope, name);
            Assert.True(Exists(cache, scope, name));
        }

        StoreResult stored = cache.TryStore(scope, "D", TestData.Answer("D"), TestData.AtCosine(0.5f));

        // Every older entry spends its reprieve and the new entry is passed over once, so the oldest goes.
        Assert.True(stored.IsStored);
        Assert.Equal(3, cache.Count);
        Assert.True(Exists(cache, scope, "D"));
        Assert.False(Exists(cache, scope, "A"));
        cache.ValidateInvariants();
    }

    [Fact]
    public void Expired_Entries_Evicted_Before_Live_Ones()
    {
        var time = new FakeTimeProvider();
        SemanticCache cache = CacheWithMax(3, time);
        CacheScope scope = TestData.Scope();
        Put(cache, scope, "A");
        Put(cache, scope, "B", options: new CacheEntryOptions { TimeToLive = TimeSpan.FromMinutes(1) });
        Put(cache, scope, "C");
        time.Advance(TimeSpan.FromMinutes(2));

        Put(cache, scope, "D");

        Assert.Equal(3, cache.Count);
        Assert.True(Exists(cache, scope, "A"));
        Assert.False(Exists(cache, scope, "B"));
        Assert.True(Exists(cache, scope, "C"));
        Assert.True(Exists(cache, scope, "D"));
        cache.ValidateInvariants();
    }

    [Fact]
    public void Expired_Entries_Evicted_Before_Live_Ones_Even_When_Newer_Than_Live()
    {
        var time = new FakeTimeProvider();
        SemanticCache cache = CacheWithMax(4, time);
        CacheScope scope = TestData.Scope();
        Put(cache, scope, "live1");
        Put(cache, scope, "live2");
        Put(cache, scope, "dead1", options: new CacheEntryOptions { TimeToLive = TimeSpan.FromSeconds(10) });
        Put(cache, scope, "dead2", options: new CacheEntryOptions { TimeToLive = TimeSpan.FromSeconds(10) });
        time.Advance(TimeSpan.FromSeconds(11));

        Put(cache, scope, "live3");
        Put(cache, scope, "live4");

        Assert.True(Exists(cache, scope, "live1"));
        Assert.True(Exists(cache, scope, "live2"));
        Assert.True(Exists(cache, scope, "live3"));
        Assert.True(Exists(cache, scope, "live4"));
        Assert.Equal(4, cache.Count);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Eviction_Is_Cross_Scope()
    {
        SemanticCache cache = CacheWithMax(3);
        CacheScope tenantA = TestData.Scope(tenant: "tenant-a");
        CacheScope tenantB = TestData.Scope(tenant: "tenant-b");
        Put(cache, tenantA, "A1");
        Put(cache, tenantB, "B1");
        Put(cache, tenantA, "A2");

        // A write in tenant B evicts the globally oldest entry, which belongs to tenant A.
        Put(cache, tenantB, "B2");

        Assert.False(Exists(cache, tenantA, "A1"));
        Assert.True(Exists(cache, tenantB, "B1"));
        Assert.True(Exists(cache, tenantA, "A2"));
        Assert.True(Exists(cache, tenantB, "B2"));
        Assert.Equal(3, cache.Count);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Evicted_Entry_Unreachable_Via_Exact_Semantic_And_Id()
    {
        SemanticCache cache = CacheWithMax(2);
        CacheScope scope = TestData.Scope();
        CacheEntry first = Put(cache, scope, "A", axis: 0);
        Put(cache, scope, "B", axis: 1);
        Put(cache, scope, "C", axis: 2);

        ExactLookupTests.AssertMiss(cache.FindExact(scope, "A"));
        ExactLookupTests.AssertMiss(cache.FindSimilar(scope, Vec(0)));
        Assert.False(cache.Remove(first.Id));
        Assert.Equal(2, cache.Count);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Evicted_Key_Can_Be_Stored_Again()
    {
        SemanticCache cache = CacheWithMax(2);
        CacheScope scope = TestData.Scope();
        Put(cache, scope, "A");
        Put(cache, scope, "B");
        Put(cache, scope, "C");

        StoreResult result = cache.TryStore(scope, "A", TestData.Answer("again"), Vec(0));

        Assert.Equal(StoreStatus.Stored, result.Status);
        Assert.True(Exists(cache, scope, "A"));
        Assert.Equal(2, cache.Count);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Eviction_Releases_Bytes()
    {
        SemanticCache cache = CacheWithMax(2);
        CacheScope scope = TestData.Scope();
        CacheEntry a = Put(cache, scope, "A");
        CacheEntry b = Put(cache, scope, "B");
        Assert.Equal(a.EstimatedBytes + b.EstimatedBytes, cache.EstimatedBytes);

        CacheEntry c = Put(cache, scope, "C");

        Assert.Equal(b.EstimatedBytes + c.EstimatedBytes, cache.EstimatedBytes);
    }

    [Fact]
    public void Queue_Tombstones_Stay_Bounded_Under_Replace_Churn()
    {
        SemanticCache cache = TestData.Cache();
        CacheScope scope = TestData.Scope();

        for (int i = 0; i < 100_000; i++)
        {
            cache.Store(scope, "hot", TestData.Answer("v" + i), Vec(0));
        }

        cache.Store(scope, "other", TestData.Answer("x"), Vec(1));

        Assert.Equal(2, cache.Count);
        Assert.True(
            cache.EvictionQueueLength <= (2 * cache.Count) + 1024 + 16,
            $"Queue length {cache.EvictionQueueLength} exceeds bound for Count {cache.Count}.");
        Assert.Equal("v99999", cache.FindExact(scope, "hot").Entry!.Response.Text);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Queue_Tombstones_Stay_Bounded_Under_Replace_Churn_With_Limit()
    {
        SemanticCache cache = CacheWithMax(10);
        CacheScope scope = TestData.Scope();

        for (int i = 0; i < 100_000; i++)
        {
            cache.Store(scope, "hot", TestData.Answer("v" + i), Vec(0));
        }

        cache.Store(scope, "other", TestData.Answer("x"), Vec(1));

        Assert.True(cache.EvictionQueueLength <= (2 * cache.Count) + 1024 + 16);
        Assert.True(Exists(cache, scope, "hot"));
        cache.ValidateInvariants();
    }

    [Fact]
    public async Task Eviction_During_Parallel_Writes_Does_Not_Deadlock()
    {
        const int Workers = 8;
        const int WritesPerWorker = 2_000;
        const int Max = 50;
        SemanticCache cache = CacheWithMax(Max);
        CacheScope[] scopes = [TestData.Scope(tenant: "t1"), TestData.Scope(tenant: "t2"), TestData.Scope(tenant: "t3")];
        using var barrier = new Barrier(Workers);

        Task[] tasks = new Task[Workers];
        for (int w = 0; w < Workers; w++)
        {
            int worker = w;
            tasks[w] = Task.Factory.StartNew(
                () =>
                {
                    barrier.SignalAndWait();
                    for (int i = 0; i < WritesPerWorker; i++)
                    {
                        CacheScope scope = scopes[(worker + i) % scopes.Length];
                        string key = "q" + (((worker * 7) + i) % 120);
                        cache.Store(scope, key, TestData.Answer(key), Vec(i));
                        _ = cache.FindExact(scope, key);
                        _ = cache.FindSimilar(scope, Vec(i + worker));
                    }
                },
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
        }

        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        Assert.True(cache.Count <= Max, $"Count {cache.Count} exceeds MaxEntries {Max} after quiescence.");
        cache.ValidateInvariants();
        Assert.True(cache.EvictionQueueLength <= (2 * cache.Count) + 1024 + (Workers * 2));
    }
}
