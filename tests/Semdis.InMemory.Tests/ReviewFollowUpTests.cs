using System.Text;
using Microsoft.Extensions.Time.Testing;

namespace Semdis.InMemory.Tests;

/// <summary>
/// Tests added after the Phase 1 adversarial review: deterministic blocking checks, queue bounds,
/// allocation-free lookups on real-world text, NFC safety of the fast path, and partition hygiene.
/// </summary>
public sealed class ReviewFollowUpTests
{
    private static readonly TimeSpan s_wait = TimeSpan.FromSeconds(10);

    // ---------------------------------------------------------------- blocking (review T1)

    [Fact]
    public async Task Lookups_Proceed_While_Another_Lookup_Holds_The_Same_Scope_Read_Lock()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var gate = new GatedVectorIndexFactory();
        InMemoryStore cache = TestData.Cache(components: new InMemoryStoreComponents { VectorIndexFactory = gate });
        CacheScope scope = TestData.Scope();
        await cache.StoreAsync(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector, cancellationToken: TestContext.Current.CancellationToken);

        using var inScan = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        gate.OnScan = () => { inScan.Set(); release.Wait(s_wait, ct); };

        var scanner = new Thread(() => cache.FindSimilar(scope, TestData.ReturnVector));
        scanner.Start();
        try
        {
            Assert.True(inScan.Wait(s_wait, ct), "The scan never started.");

            // The scanner is parked inside FindSimilar holding the scope's read lock.
            CacheLookupResult result = await Task.Run(() => cache.FindExact(scope, TestData.ReturnQuestion), ct).WaitAsync(s_wait, ct);
            Assert.True(result.IsHit);
        }
        finally
        {
            release.Set();
            scanner.Join(s_wait);
            gate.OnScan = null;
        }
    }

    [Fact]
    public async Task Writes_To_Another_Scope_Proceed_While_A_Scope_Is_Being_Scanned()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var gate = new GatedVectorIndexFactory();
        InMemoryStore cache = TestData.Cache(components: new InMemoryStoreComponents { VectorIndexFactory = gate });
        CacheScope scanned = TestData.Scope(tenant: "scanned");
        CacheScope other = TestData.Scope(tenant: "other");
        await cache.StoreAsync(scanned, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector, cancellationToken: TestContext.Current.CancellationToken);

        using var inScan = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        gate.OnScan = () => { inScan.Set(); release.Wait(s_wait, ct); };

        var scanner = new Thread(() => cache.FindSimilar(scanned, TestData.ReturnVector));
        scanner.Start();
        try
        {
            Assert.True(inScan.Wait(s_wait, ct));
            await Task.Run(() => cache.Store(other, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector), ct).WaitAsync(s_wait, ct);
            Assert.True((await cache.FindExactAsync(other, TestData.ReturnQuestion, TestContext.Current.CancellationToken)).IsHit);
        }
        finally
        {
            release.Set();
            scanner.Join(s_wait);
            gate.OnScan = null;
        }
    }

    [Fact]
    public async Task A_Write_To_The_Scanned_Scope_Waits_Until_The_Scan_Ends()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var gate = new GatedVectorIndexFactory();
        InMemoryStore cache = TestData.Cache(components: new InMemoryStoreComponents { VectorIndexFactory = gate });
        CacheScope scope = TestData.Scope();
        await cache.StoreAsync(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector, cancellationToken: TestContext.Current.CancellationToken);

        using var inScan = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        gate.OnScan = () => { inScan.Set(); release.Wait(s_wait, ct); };

        var scanner = new Thread(() => cache.FindSimilar(scope, TestData.ReturnVector));
        scanner.Start();
        Assert.True(inScan.Wait(s_wait, ct));

        Task writer = Task.Run(() => cache.Store(scope, "another question", TestData.Answer("x"), TestData.UnrelatedVector), ct);
        bool finishedWhileScanning = await Task.WhenAny(writer, Task.Delay(200, ct)) == writer;
        release.Set();
        scanner.Join(s_wait);
        gate.OnScan = null;

        Assert.False(finishedWhileScanning, "A write to a scope completed while a reader held its lock.");
        await writer.WaitAsync(s_wait, ct);
        cache.ValidateInvariants();
    }

    // ---------------------------------------------------------------- queue bounds and draining (T2, T3)

    [Fact]
    public void Expiry_Heap_Tombstones_Stay_Bounded_Under_Replace_Churn()
    {
        var time = new FakeTimeProvider();
        var cache = new InMemoryStore(new InMemoryStoreOptions { SimilarityThreshold = 0.9f, TimeProvider = time, TimeToLive = TimeSpan.FromHours(1) });
        CacheScope scope = TestData.Scope();

        for (int i = 0; i < 100_000; i++)
        {
            cache.Store(scope, "same question", TestData.Answer("answer " + i), TestData.ReturnVector);
        }

        Assert.Equal(1, cache.Count);
        Assert.InRange(cache.ExpiryHeapLength, 1, (2 * cache.Count) + 1024 + 1);
        Assert.InRange(cache.EvictionQueueLength, 1, (2 * cache.Count) + 1024 + 1);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Eviction_Removes_All_Expired_Entries_Before_Any_Live_One()
    {
        var time = new FakeTimeProvider();
        var cache = new InMemoryStore(new InMemoryStoreOptions { SimilarityThreshold = 0.9f, TimeProvider = time, MaxEntries = 300 });
        CacheScope scope = TestData.Scope();

        // The oldest entry is live; 200 newer ones expire. More than one write's drain allowance (64).
        cache.Store(scope, "live and oldest", TestData.Answer("live"), TestData.AtCosine(0.1f));
        for (int i = 0; i < 200; i++)
        {
            cache.Store(scope, "short-lived " + i, TestData.Answer("x"), TestData.AtCosine(0.2f), new CacheEntryOptions { TimeToLive = TimeSpan.FromMinutes(1) });
        }

        time.Advance(TimeSpan.FromMinutes(2));
        for (int i = 0; i < 99; i++)
        {
            cache.Store(scope, "filler " + i, TestData.Answer("f"), TestData.AtCosine(0.3f));
        }

        // Now at the limit with 200 expired entries; this store must evict expired ones, never the live oldest.
        Assert.True(cache.Count <= 300);
        cache.Store(scope, "one more", TestData.Answer("m"), TestData.AtCosine(0.4f));

        Assert.True(cache.FindExact(scope, "live and oldest").IsHit);
        Assert.True(cache.FindExact(scope, "one more").IsHit);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Compact_Rebuilds_Queues_To_Live_Entries_Only()
    {
        var time = new FakeTimeProvider();
        var cache = new InMemoryStore(new InMemoryStoreOptions { SimilarityThreshold = 0.9f, TimeProvider = time });
        CacheScope scope = TestData.Scope();
        for (int i = 0; i < 500; i++)
        {
            cache.Store(scope, "q" + (i % 50), TestData.Answer("a" + i), TestData.AtCosine(0.5f), new CacheEntryOptions { TimeToLive = TimeSpan.FromHours(1) });
        }

        Assert.True(cache.EvictionQueueLength > cache.Count);

        cache.Compact();

        Assert.Equal(cache.Count, cache.EvictionQueueLength);
        Assert.Equal(cache.Count, cache.ExpiryHeapLength);
        cache.ValidateInvariants();
    }

    // ---------------------------------------------------------------- allocations (T4, perf-1)

    [Theory]
    [InlineData("How do I return an item?")]
    [InlineData("What’s your “return” policy — in short?")]
    [InlineData("Où est ma commande ?")]
    [InlineData("  Messy   question\twith odd spacing  ")]
    public void Lookups_Allocate_Nothing_For_Real_World_Text_With_Expired_Entries_Present(string question)
    {
        var time = new FakeTimeProvider();
        var cache = new InMemoryStore(new InMemoryStoreOptions { SimilarityThreshold = 0.9f, TimeProvider = time, MaxEntries = 1000 });
        CacheScope scope = TestData.Scope();
        for (int i = 0; i < 64; i++)
        {
            cache.Store(scope, "expiring " + i, TestData.Answer("x"), TestData.AtCosine(i / 100f), new CacheEntryOptions { TimeToLive = TimeSpan.FromMinutes(1) });
        }

        cache.Store(scope, question, TestData.ReturnAnswer, TestData.ReturnVector);
        time.Advance(TimeSpan.FromMinutes(5));
        float[] query = TestData.ReturnParaphraseVector;

        // A few warm-up calls only: the hot path must not rely on JIT tier-up to stop allocating.
        for (int i = 0; i < 3; i++)
        {
            cache.FindExact(scope, question);
            cache.FindSimilar(scope, query);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        CacheLookupResult exact = cache.FindExact(scope, question);
        CacheLookupResult similar = cache.FindSimilar(scope, query);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(exact.IsHit);
        Assert.True(similar.IsHit);
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void TimeProvider_Is_Never_Called_While_An_Engine_Lock_Is_Held()
    {
        var clock = new LockCheckingTimeProvider();
        var cache = new InMemoryStore(new InMemoryStoreOptions
        {
            SimilarityThreshold = 0.9f,
            TimeProvider = clock,
            TimeToLive = TimeSpan.FromMinutes(1),
            MaxEntries = 20,
        });
        clock.Cache = cache;
        CacheScope scope = TestData.Scope();

        for (int i = 0; i < 100; i++)
        {
            cache.TryStore(scope, "q" + i, TestData.Answer("a"), TestData.AtCosine(i / 200f), new CacheEntryOptions { Tags = ["t" + (i % 3)] });
            cache.FindExact(scope, "q" + i);
            cache.FindExact(scope, "  q" + i + "  ");
            cache.FindSimilar(scope, TestData.Axis);
            if (i % 10 == 0)
            {
                clock.Advance(TimeSpan.FromMinutes(2));
                cache.RemoveByTag(scope, "t1");
                cache.Compact();
            }
        }

        Assert.True(clock.Calls > 0);
        Assert.Equal(0, clock.CallsUnderLock);
    }

    // ---------------------------------------------------------------- NFC fast-path safety (perf-1)

    [Fact]
    public void Characters_Outside_The_Check_Set_Are_Always_NFC_Alone()
    {
        for (int i = 0; i <= char.MaxValue; i++)
        {
            char c = (char)i;
            if (QuestionKey.MayNeedComposition(c))
            {
                continue;
            }

            Assert.True(c.ToString().IsNormalized(NormalizationForm.FormC), $"U+{i:X4} is not NFC but skips the check.");
        }
    }

    [Fact]
    public void Pairs_Outside_The_Check_Set_Are_Always_NFC()
    {
        // Every pair below U+1000 (Latin, Greek, Cyrillic, Hebrew, Arabic, Indic, Thai...) plus a million
        // seeded random BMP pairs. Composition and reordering need a character from the check set.
        var outside = new List<char>();
        for (int i = 0; i <= char.MaxValue; i++)
        {
            if (!QuestionKey.MayNeedComposition((char)i))
            {
                outside.Add((char)i);
            }
        }

        Span<char> pair = stackalloc char[2];
        ReadOnlySpan<char> view = pair;
        foreach (char a in outside.Where(c => c < 0x1000))
        {
            foreach (char b in outside.Where(c => c < 0x1000))
            {
                pair[0] = a;
                pair[1] = b;
                Assert.True(view.IsNormalized(), $"U+{(int)a:X4} U+{(int)b:X4}");
            }
        }

        var random = new Random(20261216);
        for (int i = 0; i < 1_000_000; i++)
        {
            pair[0] = outside[random.Next(outside.Count)];
            pair[1] = outside[random.Next(outside.Count)];
            Assert.True(view.IsNormalized(), $"U+{(int)pair[0]:X4} U+{(int)pair[1]:X4}");
        }
    }

    [Fact]
    public void Text_That_Cannot_Be_Normalized_Is_Matched_As_Given()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        string loneSurrogate = "price \uD800 code";
        string nonCharacter = "price ￾ code";

        cache.Store(scope, loneSurrogate, TestData.Answer("s"), TestData.ReturnVector);
        cache.Store(scope, nonCharacter, TestData.Answer("n"), TestData.UnrelatedVector);

        Assert.Equal("s", cache.FindExact(scope, "  price \uD800   code ").Entry?.Response.Text);
        Assert.Equal("n", cache.FindExact(scope, nonCharacter).Entry?.Response.Text);
        Assert.Equal(2, cache.Count);
    }

    // ---------------------------------------------------------------- partitions (C1, perf-2)

    [Fact]
    public void Removals_On_Unknown_Scopes_Create_No_Partitions_And_Invalidate_Their_Own_Tokens()
    {
        // Stays below the record's cap: the overflow fallback is covered by AbsentScopeInvalidationTests.
        const int Ghosts = InMemoryConstants.Store.AbsentScopeVersionCap / 4;
        InMemoryStore cache = TestData.Cache();
        CacheScope never = TestData.Scope(tenant: "never-used");
        long neverToken = cache.GetScopeVersion(never);
        CacheScope[] byScope = [.. Enumerable.Range(0, Ghosts).Select(i => TestData.Scope(tenant: "ghost-" + i))];
        CacheScope[] byTag = [.. Enumerable.Range(0, Ghosts).Select(i => TestData.Scope(tenant: "ghost-tag-" + i))];
        long[] byScopeTokens = [.. byScope.Select(cache.GetScopeVersion)];
        long[] byTagTokens = [.. byTag.Select(cache.GetScopeVersion)];

        for (int i = 0; i < Ghosts; i++)
        {
            cache.RemoveScope(byScope[i]);
            cache.RemoveByTag(byTag[i], "t");
        }

        Assert.Equal(0, cache.PartitionCount);
        for (int i = 0; i < Ghosts; i++)
        {
            Assert.Equal(StoreStatus.RejectedStaleScope, Late(cache, byScope[i], byScopeTokens[i]).Status);
            Assert.Equal(StoreStatus.RejectedStaleScope, Late(cache, byTag[i], byTagTokens[i]).Status);
        }

        Assert.Equal(0, cache.PartitionCount);
        Assert.Equal(StoreStatus.Stored, Late(cache, never, neverToken).Status);
        cache.ValidateInvariants();
    }

    private static StoreResult Late(InMemoryStore cache, CacheScope scope, long token) =>
        cache.TryStore(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector, new CacheEntryOptions { ExpectedScopeVersion = token });

    [Fact]
    public void Empty_Partitions_Left_By_Eviction_Are_Swept_Automatically()
    {
        var cache = new InMemoryStore(new InMemoryStoreOptions { SimilarityThreshold = 0.9f, MaxEntries = 10 });

        // Each store uses a new scope; eviction empties older scopes. Without sweeping, partitions grow unbounded.
        for (int i = 0; i < 5000; i++)
        {
            cache.Store(TestData.Scope(revision: "rev-" + i), TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector);
        }

        Assert.Equal(10, cache.Count);
        Assert.InRange(cache.PartitionCount, 10, 10 + InMemoryConstants.Store.EmptyPartitionSlack + 1);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Token_From_A_Swept_Partition_Is_Rejected_After_Invalidation()
    {
        var cache = new InMemoryStore(new InMemoryStoreOptions { SimilarityThreshold = 0.9f, MaxEntries = 10 });
        CacheScope target = TestData.Scope(tenant: "target");
        cache.Store(target, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector);
        long token = cache.GetScopeVersion(target);
        cache.RemoveScope(target);

        // Churn other scopes until the emptied partition is swept and the floor carries the version forward.
        for (int i = 0; i < 3000; i++)
        {
            cache.Store(TestData.Scope(revision: "churn-" + i), TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector);
        }

        StoreResult late = cache.TryStore(target, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector, new CacheEntryOptions { ExpectedScopeVersion = token });
        Assert.Equal(StoreStatus.RejectedStaleScope, late.Status);
    }

    // ---------------------------------------------------------------- eviction of the new entry (A2)

    [Fact]
    public void A_Store_Never_Evicts_Its_Own_Entry_When_Older_Entries_Hold_Reprieves()
    {
        var cache = new InMemoryStore(new InMemoryStoreOptions { SimilarityThreshold = 0.9f, MaxEntries = 1 });
        CacheScope scope = TestData.Scope();
        cache.Store(scope, "A", TestData.Answer("A"), TestData.ReturnVector);
        Assert.True(cache.FindExact(scope, "A").IsHit); // A now holds a reprieve

        StoreResult b = cache.TryStore(scope, "B", TestData.Answer("B"), TestData.UnrelatedVector);

        Assert.True(b.IsStored);
        Assert.True(cache.FindExact(scope, "B").IsHit);
        Assert.False(cache.FindExact(scope, "A").IsHit);
        Assert.Equal(1, cache.Count);
    }

    /// <summary>A fake clock that records whether it is ever called while the cache holds a lock.</summary>
    private sealed class LockCheckingTimeProvider : FakeTimeProvider
    {
        public InMemoryStore? Cache { get; set; }

        public int Calls { get; private set; }

        public int CallsUnderLock { get; private set; }

        public override long GetTimestamp()
        {
            Check();
            return base.GetTimestamp();
        }

        public override DateTimeOffset GetUtcNow()
        {
            Check();
            return base.GetUtcNow();
        }

        private void Check()
        {
            Calls++;
            if (Cache?.IsAnyLockHeldByCurrentThread() == true)
            {
                CallsUnderLock++;
            }
        }
    }
}
