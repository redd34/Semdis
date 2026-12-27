using System.Diagnostics;
using Microsoft.Extensions.Time.Testing;

namespace Semdis.InMemory.Tests;

public sealed class LimitsTests(ITestOutputHelper output)
{
    private static readonly float[] s_vector = TestData.ReturnVector;

    private static InMemoryStore NewCache(
        int? maxEntries = null,
        long? maxBytes = null,
        long? maxEntryBytes = null,
        TimeProvider? time = null,
        ExactMatchMode exactMatch = ExactMatchMode.Ordinal) =>
        new(new InMemoryStoreOptions
        {
            SimilarityThreshold = TestData.Threshold,
            ExactMatch = exactMatch,
            MaxEntries = maxEntries,
            MaxBytes = maxBytes,
            MaxEntryBytes = maxEntryBytes,
            TimeProvider = time ?? TimeProvider.System,
        });

    private static CacheEntry Put(InMemoryStore cache, CacheScope scope, string question, string response, CacheEntryOptions? options = null) =>
        cache.Store(scope, question, TestData.Answer(response), s_vector, options);

    // ---------------------------------------------------------------- B5

    [Fact]
    public void B5_OneMillionWrites_RespectEntryBudget_FinishesQuickly()
    {
        const int limit = 10_000;
        InMemoryStore cache = NewCache(maxEntries: limit);
        CacheScope[] scopes = [TestData.Scope("t1"), TestData.Scope("t2"), TestData.Scope("t3"), TestData.Scope("t4")];

        var stopwatch = Stopwatch.StartNew();
        for (int i = 0; i < 1_000_000; i++)
        {
            cache.Store(scopes[i & 3], "question " + i, TestData.Answer("answer"), s_vector);
        }

        stopwatch.Stop();
        output.WriteLine($"1,000,000 writes with MaxEntries={limit}: {stopwatch.Elapsed.TotalMilliseconds:F0} ms, Count={cache.Count}, Bytes={cache.EstimatedBytes}");

        Assert.True(cache.Count <= limit, $"Count {cache.Count} exceeds {limit}.");
        Assert.True(cache.Count > 0);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(15), $"Took {stopwatch.Elapsed}.");
        cache.ValidateInvariants();
    }

    [Fact]
    public void B5_OneMillionWrites_RespectByteBudget()
    {
        const long limit = 1_000_000;
        InMemoryStore cache = NewCache(maxBytes: limit);
        CacheScope[] scopes = [TestData.Scope("t1"), TestData.Scope("t2")];

        var stopwatch = Stopwatch.StartNew();
        for (int i = 0; i < 1_000_000; i++)
        {
            cache.Store(scopes[i & 1], "question " + i, TestData.Answer("answer"), s_vector);
        }

        stopwatch.Stop();
        output.WriteLine($"1,000,000 writes with MaxBytes={limit}: {stopwatch.Elapsed.TotalMilliseconds:F0} ms, Count={cache.Count}, Bytes={cache.EstimatedBytes}");

        Assert.True(cache.EstimatedBytes <= limit, $"Bytes {cache.EstimatedBytes} exceeds {limit}.");
        Assert.True(cache.Count > 1_000);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(15), $"Took {stopwatch.Elapsed}.");
        cache.ValidateInvariants();
    }

    [Fact]
    public void B5_Parallel_Writers_Converge_Under_Limits()
    {
        const int writers = 8;
        const int perWriter = 40_000;
        const int maxEntries = 1_000;
        const long maxBytes = 300_000;
        InMemoryStore cache = NewCache(maxEntries: maxEntries, maxBytes: maxBytes);
        CacheScope[] scopes = [TestData.Scope("t1"), TestData.Scope("t2"), TestData.Scope("t3")];
        using var barrier = new Barrier(writers);
        var failures = new System.Collections.Concurrent.ConcurrentQueue<Exception>();

        Thread[] threads = new Thread[writers];
        for (int w = 0; w < writers; w++)
        {
            int writer = w;
            threads[w] = new Thread(() =>
            {
                try
                {
                    barrier.SignalAndWait();
                    for (int i = 0; i < perWriter; i++)
                    {
                        // Mix of unique keys and a small hot set, so replaces race with evictions.
                        string question = (i % 4 == 0) ? "hot " + (i % 50) : $"w{writer} q{i}";
                        cache.Store(scopes[(writer + i) % scopes.Length], question, TestData.Answer("answer"), s_vector);
                    }
                }
                catch (Exception ex)
                {
                    failures.Enqueue(ex);
                }
            });
            threads[w].Start();
        }

        foreach (Thread thread in threads)
        {
            Assert.True(thread.Join(TimeSpan.FromSeconds(60)));
        }

        Assert.Empty(failures);
        Assert.True(cache.Count <= maxEntries, $"Count {cache.Count}");
        Assert.True(cache.EstimatedBytes <= maxBytes, $"Bytes {cache.EstimatedBytes}");
        Assert.True(cache.Count > 0);
        cache.ValidateInvariants();
    }

    // ---------------------------------------------------------------- Oversized entries

    [Fact]
    public void Oversized_TryStore_Returns_RejectedTooLarge_And_Cache_Unchanged()
    {
        // A small entry is 352 bytes (see EstimateBytes test); the big one is far above the cap.
        InMemoryStore cache = NewCache(maxEntries: 1, maxEntryBytes: 500);
        CacheScope scope = TestData.Scope();
        CacheEntry existing = Put(cache, scope, "abc", "hello");
        long bytesBefore = cache.EstimatedBytes;
        long expectedBig = DefaultSizeEstimator.EstimateEntryBytes("big", "big", new string('x', 1000), 8, [], hasExpiry: false);

        StoreResult result = cache.TryStore(scope, "big", TestData.Answer(new string('x', 1000)), s_vector);

        Assert.Equal(StoreStatus.RejectedTooLarge, result.Status);
        Assert.False(result.IsStored);
        Assert.Null(result.Entry);
        Assert.Equal(expectedBig, result.EstimatedBytes);
        Assert.Equal(1, cache.Count);
        Assert.Equal(bytesBefore, cache.EstimatedBytes);
        Assert.Equal(existing.Id, cache.FindExact(scope, "abc").Entry?.Id);
        ExactLookupTests.AssertMiss(cache.FindExact(scope, "big"));
        Assert.Equal(0, cache.GetScopeVersion(scope));
        cache.ValidateInvariants();
    }

    [Fact]
    public void Oversized_Store_Throws_CacheEntryTooLargeException_With_Sizes()
    {
        InMemoryStore cache = NewCache(maxEntryBytes: 500, maxBytes: 10_000);
        CacheScope scope = TestData.Scope();
        string big = new('x', 1000);
        long expected = DefaultSizeEstimator.EstimateEntryBytes("big", "big", big, 8, [], hasExpiry: false);

        CacheEntryTooLargeException ex = Assert.Throws<CacheEntryTooLargeException>(
            () => cache.Store(scope, "big", TestData.Answer(big), s_vector));

        Assert.IsAssignableFrom<InvalidOperationException>(ex);
        Assert.Equal(expected, ex.EstimatedBytes);
        Assert.Equal(500, ex.LimitBytes);
        Assert.Equal(0, cache.Count);
        Assert.Equal(0, cache.EstimatedBytes);
    }

    [Fact]
    public void Entry_Larger_Than_MaxBytes_Is_Rejected_Even_If_MaxEntryBytes_Unset()
    {
        InMemoryStore cache = NewCache(maxBytes: 300);
        CacheScope scope = TestData.Scope();

        // Smallest realistic entry here is 352 bytes, above the 300 byte total.
        StoreResult result = cache.TryStore(scope, "abc", TestData.Answer("hello"), s_vector);
        Assert.Equal(StoreStatus.RejectedTooLarge, result.Status);
        Assert.Equal(352, result.EstimatedBytes);
        Assert.Equal(0, cache.Count);
        Assert.Equal(0, cache.EstimatedBytes);

        CacheEntryTooLargeException ex = Assert.Throws<CacheEntryTooLargeException>(
            () => cache.Store(scope, "abc", TestData.Answer("hello"), s_vector));
        Assert.Equal(352, ex.EstimatedBytes);
        Assert.Equal(300, ex.LimitBytes);
    }

    [Fact]
    public void Entry_Exactly_At_Limit_Is_Accepted_And_One_Byte_Over_Is_Rejected()
    {
        CacheScope scope = TestData.Scope();
        InMemoryStore atLimit = NewCache(maxBytes: 352);
        Assert.Equal(StoreStatus.Stored, atLimit.TryStore(scope, "abc", TestData.Answer("hello"), s_vector).Status);
        Assert.Equal(352, atLimit.EstimatedBytes);

        InMemoryStore over = NewCache(maxBytes: 351);
        Assert.Equal(StoreStatus.RejectedTooLarge, over.TryStore(scope, "abc", TestData.Answer("hello"), s_vector).Status);
    }

    [Fact]
    public void MaxEntryBytes_Without_MaxBytes_Limits_Single_Entries()
    {
        InMemoryStore cache = NewCache(maxEntryBytes: 400);
        CacheScope scope = TestData.Scope();

        Assert.True(cache.TryStore(scope, "abc", TestData.Answer("hello"), s_vector).IsStored);
        Assert.Equal(StoreStatus.RejectedTooLarge, cache.TryStore(scope, "abd", TestData.Answer(new string('x', 200)), s_vector).Status);
        Assert.Equal(1, cache.Count);
    }

    // ---------------------------------------------------------------- Estimator

    [Fact]
    public void EstimateBytes_Matches_Documented_Formula()
    {
        // Str(n) = Align8(22 + 2n); FloatArr(d) = Align8(24 + 4d); fixed overhead 232.
        // Expected sizes: strings of length 1, 2, 3, 5, 7, 10 and 100 take 24, 32, 32, 32, 40, 48 and 224 bytes; a float array of 8 takes 56.
        Assert.Equal(24, DefaultSizeEstimator.StringBytes(1));
        Assert.Equal(32, DefaultSizeEstimator.StringBytes(2));
        Assert.Equal(32, DefaultSizeEstimator.StringBytes(3));
        Assert.Equal(32, DefaultSizeEstimator.StringBytes(5));
        Assert.Equal(40, DefaultSizeEstimator.StringBytes(7));
        Assert.Equal(48, DefaultSizeEstimator.StringBytes(10));
        Assert.Equal(224, DefaultSizeEstimator.StringBytes(100));
        Assert.Equal(24, DefaultSizeEstimator.StringBytes(0));
        Assert.Equal(56, DefaultSizeEstimator.FloatArrayBytes(8));
        Assert.Equal(6168, DefaultSizeEstimator.FloatArrayBytes(1536));
        Assert.Equal(232, InMemoryConstants.SizeEstimator.FixedOverhead);

        // Same instance for question and canonical key: 232 + 32 + 0 + 32 + 56.
        string same = "abc";
        Assert.Equal(352, DefaultSizeEstimator.EstimateEntryBytes(same, same, "hello", 8, [], hasExpiry: false));

        // Distinct canonical key: 232 + Str(7)=40 + Str(3)=32 + Str(1)=24 + 56.
        Assert.Equal(384, DefaultSizeEstimator.EstimateEntryBytes("  a  b ", "a b", "r", 8, [], hasExpiry: false));

        // Tags and TTL: 352 + (48 + (24 + 8 + 80) + (32 + 8 + 80)) + 24.
        Assert.Equal(656, DefaultSizeEstimator.EstimateEntryBytes(same, same, "hello", 8, ["x", "yy"], hasExpiry: true));

        // TTL only: 352 + 24.
        Assert.Equal(376, DefaultSizeEstimator.EstimateEntryBytes(same, same, "hello", 8, [], hasExpiry: true));

        // Tags only: 352 + 48 + (24 + 8 + 80).
        Assert.Equal(512, DefaultSizeEstimator.EstimateEntryBytes(same, same, "hello", 8, ["x"], hasExpiry: false));

        // Minimal strings: 232 + 24 + 24 + 56.
        Assert.Equal(336, DefaultSizeEstimator.EstimateEntryBytes("q", "q", "r", 8, [], hasExpiry: false));

        // 1536 dimensions: 232 + 48 + 224 + 6168.
        string ten = new('q', 10);
        Assert.Equal(6672, DefaultSizeEstimator.EstimateEntryBytes(ten, ten, new string('r', 100), 1536, [], hasExpiry: false));
        // A distinct but equal-looking canonical key is charged separately: + Str(10) = 48.
        Assert.Equal(6720, DefaultSizeEstimator.EstimateEntryBytes(ten, new string('q', 10), new string('r', 100), 1536, [], hasExpiry: false));
    }

    [Fact]
    public void Stored_Entries_Report_Formula_Bytes()
    {
        CacheScope scope = TestData.Scope();
        InMemoryStore ordinal = NewCache();
        CacheEntry plain = Put(ordinal, scope, "abc", "hello");
        Assert.Equal(352, plain.EstimatedBytes);
        Assert.Equal(352, ordinal.EstimatedBytes);

        CacheEntry rich = Put(ordinal, scope, "abd", "hello", new CacheEntryOptions { Tags = ["x", "yy"], TimeToLive = TimeSpan.FromMinutes(1) });
        Assert.Equal(656, rich.EstimatedBytes);
        Assert.Equal(352 + 656, ordinal.EstimatedBytes);

        // Normalized mode: an already canonical question shares its instance; a messy one does not.
        InMemoryStore normalized = NewCache(exactMatch: ExactMatchMode.Normalized);
        Assert.Equal(352, Put(normalized, scope, "abc", "hello").EstimatedBytes);
        Assert.Equal(384, Put(normalized, scope, "  a  b ", "r").EstimatedBytes);

        // Entries that inherit the cache default TTL carry the expiry node too.
        var withDefault = new InMemoryStore(new InMemoryStoreOptions { SimilarityThreshold = 0.9f, ExactMatch = ExactMatchMode.Ordinal, TimeToLive = TimeSpan.FromHours(1) });
        Assert.Equal(376, Put(withDefault, scope, "abc", "hello").EstimatedBytes);
        Assert.Equal(352, Put(withDefault, scope, "abd", "hello", new CacheEntryOptions { TimeToLive = Timeout.InfiniteTimeSpan }).EstimatedBytes);

        // Larger embedding dimensions.
        CacheScope big = TestData.Scope(dimensions: 1536);
        float[] wide = new float[1536];
        wide[0] = 1f;
        CacheEntry wideEntry = ordinal.Store(big, new string('q', 10), TestData.Answer(new string('r', 100)), wide);
        Assert.Equal(6672, wideEntry.EstimatedBytes);
    }

    // ---------------------------------------------------------------- Reclaim

    [Fact]
    public void Capacity_Reclaimed_On_Replace()
    {
        InMemoryStore cache = NewCache();
        CacheScope scope = TestData.Scope();
        CacheEntry keep = Put(cache, scope, "keep", "short");
        CacheEntry first = Put(cache, scope, "same", "short");
        Assert.Equal(keep.EstimatedBytes + first.EstimatedBytes, cache.EstimatedBytes);

        CacheEntry second = Put(cache, scope, "same", new string('y', 500), new CacheEntryOptions { Tags = ["t"] });
        Assert.NotEqual(first.EstimatedBytes, second.EstimatedBytes);
        Assert.Equal(2, cache.Count);
        Assert.Equal(keep.EstimatedBytes + second.EstimatedBytes, cache.EstimatedBytes);

        CacheEntry third = Put(cache, scope, "same", "tiny");
        Assert.Equal(2, cache.Count);
        Assert.Equal(keep.EstimatedBytes + third.EstimatedBytes, cache.EstimatedBytes);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Capacity_Reclaimed_On_Remove()
    {
        InMemoryStore cache = NewCache();
        CacheScope scope = TestData.Scope();
        CacheEntry a = Put(cache, scope, "a", "one");
        CacheEntry b = Put(cache, scope, "b", new string('z', 300));
        CacheEntry c = Put(cache, scope, "c", "three");

        Assert.True(cache.Remove(b.Id));
        Assert.Equal(2, cache.Count);
        Assert.Equal(a.EstimatedBytes + c.EstimatedBytes, cache.EstimatedBytes);

        Assert.False(cache.Remove(b.Id));
        Assert.Equal(a.EstimatedBytes + c.EstimatedBytes, cache.EstimatedBytes);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Capacity_Reclaimed_On_Expiry()
    {
        var time = new FakeTimeProvider();
        InMemoryStore cache = NewCache(time: time);
        CacheScope scope = TestData.Scope();
        CacheEntry forever = Put(cache, scope, "forever", "x");
        CacheEntry shortLived = Put(cache, scope, "short", new string('s', 100), new CacheEntryOptions { TimeToLive = TimeSpan.FromSeconds(10) });
        CacheEntry longer = Put(cache, scope, "longer", "l", new CacheEntryOptions { TimeToLive = TimeSpan.FromMinutes(10) });
        Assert.Equal(forever.EstimatedBytes + shortLived.EstimatedBytes + longer.EstimatedBytes, cache.EstimatedBytes);

        time.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(1, cache.Compact());
        Assert.Equal(2, cache.Count);
        Assert.Equal(forever.EstimatedBytes + longer.EstimatedBytes, cache.EstimatedBytes);

        time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(1, cache.Compact());
        Assert.Equal(1, cache.Count);
        Assert.Equal(forever.EstimatedBytes, cache.EstimatedBytes);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Capacity_Reclaimed_On_Eviction()
    {
        InMemoryStore cache = NewCache(maxEntries: 3);
        CacheScope scope = TestData.Scope();
        var all = new List<CacheEntry>();
        for (int i = 0; i < 8; i++)
        {
            all.Add(Put(cache, scope, "q" + i, new string('a', i * 40)));
            long expected = all.Skip(Math.Max(0, all.Count - 3)).Sum(e => e.EstimatedBytes);
            Assert.Equal(Math.Min(all.Count, 3), cache.Count);
            Assert.Equal(expected, cache.EstimatedBytes);
        }

        cache.ValidateInvariants();
    }

    [Fact]
    public void Capacity_Reclaimed_On_Byte_Driven_Eviction()
    {
        InMemoryStore cache = NewCache(maxBytes: 1_200);
        CacheScope scope = TestData.Scope();
        var live = new List<CacheEntry>();
        for (int i = 0; i < 20; i++)
        {
            CacheEntry entry = Put(cache, scope, "q" + i, new string('a', 20 + (i * 10)));
            live.Add(entry);
            Assert.True(cache.EstimatedBytes <= 1_200);
            Assert.Equal(cache.EstimatedBytes, live.Where(e => cache.FindExact(scope, e.Question).IsHit).Sum(e => e.EstimatedBytes));
        }

        cache.ValidateInvariants();
    }

    [Fact]
    public void Capacity_Reclaimed_On_RemoveScope()
    {
        InMemoryStore cache = NewCache();
        CacheScope one = TestData.Scope("one");
        CacheScope two = TestData.Scope("two");
        Put(cache, one, "a", "1");
        Put(cache, one, "b", new string('b', 200));
        CacheEntry survivor = Put(cache, two, "a", "2");

        Assert.Equal(2, cache.RemoveScope(one));
        Assert.Equal(1, cache.Count);
        Assert.Equal(survivor.EstimatedBytes, cache.EstimatedBytes);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Capacity_Reclaimed_On_RemoveByTag()
    {
        InMemoryStore cache = NewCache();
        CacheScope scope = TestData.Scope();
        CacheScope other = TestData.Scope("other");
        Put(cache, scope, "a", "1", new CacheEntryOptions { Tags = ["red", "blue"] });
        Put(cache, scope, "b", new string('b', 99), new CacheEntryOptions { Tags = ["red"] });
        CacheEntry blueOnly = Put(cache, scope, "c", "3", new CacheEntryOptions { Tags = ["blue"] });
        CacheEntry otherScope = Put(cache, other, "a", "4", new CacheEntryOptions { Tags = ["red"] });
        CacheEntry untagged = Put(cache, scope, "d", "5");

        Assert.Equal(2, cache.RemoveByTag(scope, "red"));
        Assert.Equal(3, cache.Count);
        Assert.Equal(blueOnly.EstimatedBytes + otherScope.EstimatedBytes + untagged.EstimatedBytes, cache.EstimatedBytes);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Bytes_And_Count_Return_To_Zero_After_Removing_Everything()
    {
        var time = new FakeTimeProvider();
        InMemoryStore cache = NewCache(maxEntries: 50, time: time);
        CacheScope one = TestData.Scope("one");
        CacheScope two = TestData.Scope("two");
        CacheScope three = TestData.Scope("three");

        var ids = new List<Guid>();
        for (int i = 0; i < 100; i++)
        {
            CacheEntry e = Put(cache, one, "q" + (i % 40), new string('a', i), new CacheEntryOptions { Tags = ["t" + (i % 3)] });
            ids.Add(e.Id);
            Put(cache, two, "q" + i, "r", new CacheEntryOptions { TimeToLive = TimeSpan.FromSeconds(5) });
            Put(cache, three, "q" + i, "r");
        }

        Assert.True(cache.Count > 0);
        time.Advance(TimeSpan.FromSeconds(10));
        cache.Compact();
        foreach (Guid id in ids)
        {
            cache.Remove(id);
        }

        cache.RemoveByTag(one, "t0");
        cache.RemoveScope(one);
        cache.RemoveScope(two);
        cache.RemoveScope(three);

        Assert.Equal(0, cache.Count);
        Assert.Equal(0, cache.EstimatedBytes);
        cache.Compact();
        cache.ValidateInvariants();
        Assert.Equal(0, cache.Count);
        Assert.Equal(0, cache.EstimatedBytes);
    }

    // ---------------------------------------------------------------- Options validation

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void Options_MaxEntries_NotPositive_Throws(int value)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new InMemoryStoreOptions { SimilarityThreshold = 0.9f, MaxEntries = value });
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    [InlineData(long.MinValue)]
    public void Options_MaxBytes_NotPositive_Throws(long value)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new InMemoryStoreOptions { SimilarityThreshold = 0.9f, MaxBytes = value });
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    [InlineData(long.MinValue)]
    public void Options_MaxEntryBytes_NotPositive_Throws(long value)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new InMemoryStoreOptions { SimilarityThreshold = 0.9f, MaxEntryBytes = value });
    }

    [Fact]
    public void Options_MaxEntryBytes_Above_MaxBytes_Throws_At_Construction()
    {
        // Property setters accept it; the cross-check happens when the cache is built.
        var options = new InMemoryStoreOptions { SimilarityThreshold = 0.9f, MaxBytes = 1_000, MaxEntryBytes = 1_001 };
        ArgumentException ex = Assert.Throws<ArgumentException>(() => new InMemoryStore(options));
        Assert.IsNotType<ArgumentOutOfRangeException>(ex);
    }

    [Fact]
    public void Options_Valid_Combinations_Construct()
    {
        Assert.NotNull(new InMemoryStore(new InMemoryStoreOptions { SimilarityThreshold = 0.9f, MaxBytes = 1_000, MaxEntryBytes = 1_000 }));
        Assert.NotNull(new InMemoryStore(new InMemoryStoreOptions { SimilarityThreshold = 0.9f, MaxBytes = 1_000, MaxEntryBytes = 1 }));
        Assert.NotNull(new InMemoryStore(new InMemoryStoreOptions { SimilarityThreshold = 0.9f, MaxEntryBytes = long.MaxValue }));
        Assert.NotNull(new InMemoryStore(new InMemoryStoreOptions { SimilarityThreshold = 0.9f, MaxEntries = 1, MaxBytes = 1 }));
        Assert.NotNull(new InMemoryStore(new InMemoryStoreOptions { SimilarityThreshold = 0.9f, MaxEntries = null, MaxBytes = null, MaxEntryBytes = null }));
    }

    [Fact]
    public void Options_Null_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => new InMemoryStore(null!));
    }
}
