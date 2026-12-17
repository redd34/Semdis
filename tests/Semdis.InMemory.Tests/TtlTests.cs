using Microsoft.Extensions.Time.Testing;

namespace Semdis.InMemory.Tests;

public sealed class TtlTests
{
    private static readonly TimeSpan s_ten = TimeSpan.FromSeconds(10);

    private static InMemoryStore NewCache(FakeTimeProvider time, TimeSpan? ttl = null, float threshold = 0.5f) =>
        new(new InMemoryStoreOptions { SimilarityThreshold = threshold, TimeToLive = ttl, TimeProvider = time });

    [Fact]
    public void Entry_Expires_After_TimeToLive_FindExact_And_FindSimilar()
    {
        FakeTimeProvider time = new();
        InMemoryStore cache = NewCache(time, s_ten, 0.9f);
        CacheScope scope = TestData.Scope();
        cache.Store(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector);

        time.Advance(s_ten - TimeSpan.FromTicks(1));
        Assert.True(cache.FindExact(scope, TestData.ReturnQuestion).IsHit);
        Assert.True(cache.FindSimilar(scope, TestData.ReturnVector).IsHit);

        time.Advance(TimeSpan.FromTicks(1));
        ExactLookupTests.AssertMiss(cache.FindExact(scope, TestData.ReturnQuestion));
        ExactLookupTests.AssertMiss(cache.FindSimilar(scope, TestData.ReturnVector));

        time.Advance(TimeSpan.FromDays(1));
        ExactLookupTests.AssertMiss(cache.FindExact(scope, TestData.ReturnQuestion));
        ExactLookupTests.AssertMiss(cache.FindSimilar(scope, TestData.ReturnVector));
        cache.ValidateInvariants();
    }

    [Fact]
    public void PerEntryTtl_Overrides_CacheDefault()
    {
        FakeTimeProvider time = new();
        InMemoryStore cache = NewCache(time, s_ten);
        CacheScope scope = TestData.Scope();
        cache.Store(scope, "short", TestData.Answer("s"), TestData.Axis, new CacheEntryOptions { TimeToLive = TimeSpan.FromSeconds(2) });
        cache.Store(scope, "long", TestData.Answer("l"), TestData.AtCosine(0.0f), new CacheEntryOptions { TimeToLive = TimeSpan.FromSeconds(60) });

        time.Advance(TimeSpan.FromSeconds(2));
        ExactLookupTests.AssertMiss(cache.FindExact(scope, "short"));
        Assert.True(cache.FindExact(scope, "long").IsHit);

        time.Advance(TimeSpan.FromSeconds(30));
        Assert.True(cache.FindExact(scope, "long").IsHit);

        time.Advance(TimeSpan.FromSeconds(28));
        ExactLookupTests.AssertMiss(cache.FindExact(scope, "long"));
    }

    [Fact]
    public void InfiniteTtl_Overrides_CacheDefault()
    {
        FakeTimeProvider time = new();
        InMemoryStore cache = NewCache(time, s_ten);
        CacheScope scope = TestData.Scope();
        CacheEntry entry = cache.Store(scope, "forever", TestData.Answer("f"), TestData.Axis, new CacheEntryOptions { TimeToLive = Timeout.InfiniteTimeSpan });
        Assert.Null(entry.ExpiresAt);

        time.Advance(TimeSpan.FromDays(3650));
        Assert.True(cache.FindExact(scope, "forever").IsHit);
        Assert.True(cache.FindSimilar(scope, TestData.Axis).IsHit);
    }

    [Fact]
    public void InfiniteCacheDefault_Means_Never_Expires()
    {
        FakeTimeProvider time = new();
        InMemoryStore cache = NewCache(time, Timeout.InfiniteTimeSpan);
        CacheScope scope = TestData.Scope();
        CacheEntry entry = cache.Store(scope, "q", TestData.Answer("a"), TestData.Axis);
        Assert.Null(entry.ExpiresAt);

        time.Advance(TimeSpan.FromDays(3650));
        Assert.True(cache.FindExact(scope, "q").IsHit);
    }

    [Fact]
    public void NoTtl_Never_Expires()
    {
        FakeTimeProvider time = new();
        InMemoryStore cache = NewCache(time);
        CacheScope scope = TestData.Scope();
        CacheEntry entry = cache.Store(scope, "q", TestData.Answer("a"), TestData.Axis);
        Assert.Null(entry.ExpiresAt);

        time.Advance(TimeSpan.FromDays(36500));
        Assert.True(cache.FindExact(scope, "q").IsHit);
        Assert.True(cache.FindSimilar(scope, TestData.Axis).IsHit);
        Assert.Equal(0, cache.Compact());
        Assert.Equal(1, cache.Count);
    }

    [Fact]
    public void Century_Ttl_Does_Not_Expire_Early()
    {
        FakeTimeProvider time = new();
        InMemoryStore cache = NewCache(time);
        CacheScope scope = TestData.Scope();
        cache.Store(scope, "q", TestData.Answer("a"), TestData.Axis, new CacheEntryOptions { TimeToLive = TimeSpan.FromDays(36500) });

        time.Advance(TimeSpan.FromDays(3650));
        Assert.True(cache.FindExact(scope, "q").IsHit);
    }

    [Fact]
    public void Very_Large_Ttl_Does_Not_Overflow_Or_Expire_Early()
    {
        FakeTimeProvider time = new();
        InMemoryStore cache = NewCache(time);
        CacheScope scope = TestData.Scope();
        cache.Store(scope, "q", TestData.Answer("a"), TestData.Axis, new CacheEntryOptions { TimeToLive = TimeSpan.MaxValue });

        time.Advance(TimeSpan.FromDays(3650));
        Assert.True(cache.FindExact(scope, "q").IsHit);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-10_000_000)]
    public void Invalid_Ttl_Throws_ArgumentOutOfRange(long ticks)
    {
        TimeSpan bad = TimeSpan.FromTicks(ticks);
        FakeTimeProvider time = new();

        Assert.Throws<ArgumentOutOfRangeException>(() => new InMemoryStoreOptions { SimilarityThreshold = 0.5f, TimeToLive = bad });

        InMemoryStore cache = NewCache(time);
        CacheScope scope = TestData.Scope();
        CacheEntryOptions perEntry = new() { TimeToLive = bad };
        Assert.Throws<ArgumentOutOfRangeException>(() => cache.Store(scope, "q", TestData.Answer("a"), TestData.Axis, perEntry));
        Assert.Throws<ArgumentOutOfRangeException>(() => cache.TryStore(scope, "q", TestData.Answer("a"), TestData.Axis, perEntry));
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public void Expired_Better_Match_Is_Skipped_For_Next_Best_Live_Entry()
    {
        FakeTimeProvider time = new();
        InMemoryStore cache = NewCache(time);
        CacheScope scope = TestData.Scope();
        cache.Store(scope, "best", TestData.Answer("best"), TestData.AtCosine(0.99f), new CacheEntryOptions { TimeToLive = TimeSpan.FromSeconds(5) });
        cache.Store(scope, "next", TestData.Answer("next"), TestData.AtCosine(0.80f));

        CacheLookupResult before = cache.FindSimilar(scope, TestData.Axis);
        Assert.Equal("best", before.Entry!.Question);

        time.Advance(TimeSpan.FromSeconds(5));
        CacheLookupResult after = cache.FindSimilar(scope, TestData.Axis);
        Assert.True(after.IsHit);
        Assert.Equal("next", after.Entry.Question);
        Assert.Equal(CacheMatchKind.Semantic, after.MatchKind);
        Assert.InRange(after.Similarity, 0.79f, 0.81f);
    }

    [Fact]
    public void Expired_Only_Candidate_Yields_Miss()
    {
        FakeTimeProvider time = new();
        InMemoryStore cache = NewCache(time, s_ten);
        CacheScope scope = TestData.Scope();
        cache.Store(scope, "q", TestData.Answer("a"), TestData.AtCosine(0.99f));

        time.Advance(s_ten);
        ExactLookupTests.AssertMiss(cache.FindSimilar(scope, TestData.Axis));
        ExactLookupTests.AssertMiss(cache.FindSimilar(scope, TestData.Axis, 0.1f));
    }

    [Fact]
    public void Replace_Takes_New_Ttl_Not_Old()
    {
        FakeTimeProvider time = new();
        InMemoryStore cache = NewCache(time);
        CacheScope scope = TestData.Scope();
        cache.Store(scope, "q", TestData.Answer("old"), TestData.Axis, new CacheEntryOptions { TimeToLive = TimeSpan.FromSeconds(5) });

        time.Advance(TimeSpan.FromSeconds(3));
        StoreResult replaced = cache.TryStore(scope, "q", TestData.Answer("new"), TestData.Axis, new CacheEntryOptions { TimeToLive = TimeSpan.FromSeconds(100) });
        Assert.Equal(StoreStatus.Replaced, replaced.Status);

        time.Advance(TimeSpan.FromSeconds(50));
        CacheLookupResult hit = cache.FindExact(scope, "q");
        Assert.True(hit.IsHit);
        Assert.Equal("new", hit.Entry.Response.Text);

        time.Advance(TimeSpan.FromSeconds(50));
        ExactLookupTests.AssertMiss(cache.FindExact(scope, "q"));

        // Replacement without any TTL (no default) does not inherit the old TTL either.
        cache.Store(scope, "r", TestData.Answer("old"), TestData.Axis, new CacheEntryOptions { TimeToLive = TimeSpan.FromSeconds(5) });
        StoreResult noTtl = cache.TryStore(scope, "r", TestData.Answer("new"), TestData.Axis);
        Assert.Equal(StoreStatus.Replaced, noTtl.Status);
        Assert.Null(noTtl.Entry!.ExpiresAt);
        time.Advance(TimeSpan.FromDays(1));
        Assert.True(cache.FindExact(scope, "r").IsHit);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Store_Replaces_Expired_Entry_Same_Question()
    {
        FakeTimeProvider time = new();
        InMemoryStore cache = NewCache(time, s_ten);
        CacheScope scope = TestData.Scope();
        cache.Store(scope, "q", TestData.Answer("old"), TestData.Axis);
        long bytesBefore = cache.EstimatedBytes;

        time.Advance(s_ten);
        Assert.Equal(1, cache.Count);

        StoreResult result = cache.TryStore(scope, "q", TestData.Answer("old"), TestData.Axis);
        Assert.Equal(StoreStatus.Replaced, result.Status);
        Assert.Equal(1, cache.Count);
        Assert.Equal(bytesBefore, cache.EstimatedBytes);
        Assert.Equal(1, cache.Count);

        CacheLookupResult hit = cache.FindExact(scope, "q");
        Assert.True(hit.IsHit);
        Assert.Equal(result.Entry!.Id, hit.Entry.Id);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Expired_Entries_Reclaimed_On_Store_Up_To_Drain_Cap()
    {
        FakeTimeProvider time = new();
        InMemoryStore cache = NewCache(time);
        CacheScope scope = TestData.Scope();
        const int Expired = 200;
        for (int i = 0; i < Expired; i++)
        {
            cache.Store(scope, $"expired {i}", TestData.Answer("a"), TestData.Axis, new CacheEntryOptions { TimeToLive = TimeSpan.FromSeconds(1) });
        }

        Assert.Equal(Expired, cache.Count);
        time.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(Expired, cache.Count);

        cache.Store(scope, "live", TestData.Answer("l"), TestData.Axis);
        Assert.Equal(Expired - InMemoryConstants.Store.DrainPerWrite + 1, cache.Count);
        cache.ValidateInvariants();

        cache.Store(scope, "live 2", TestData.Answer("l"), TestData.Axis);
        Assert.Equal(Expired - (2 * InMemoryConstants.Store.DrainPerWrite) + 2, cache.Count);

        int removed = cache.Compact();
        Assert.Equal(Expired - (2 * InMemoryConstants.Store.DrainPerWrite), removed);
        Assert.Equal(2, cache.Count);
        Assert.Equal(0, cache.Compact());
        Assert.True(cache.FindExact(scope, "live").IsHit);
        Assert.True(cache.FindExact(scope, "live 2").IsHit);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Compact_Removes_All_Expired_And_Returns_Count()
    {
        FakeTimeProvider time = new();
        InMemoryStore cache = NewCache(time);
        CacheScope scope = TestData.Scope();
        for (int i = 0; i < 100; i++)
        {
            cache.Store(scope, $"e{i}", TestData.Answer("a"), TestData.Axis, new CacheEntryOptions { TimeToLive = TimeSpan.FromSeconds(1) });
        }

        cache.Store(scope, "live", TestData.Answer("l"), TestData.Axis);
        time.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(100, cache.Compact());
        Assert.Equal(1, cache.Count);
        Assert.Equal(cache.EstimatedBytes, cache.FindExact(scope, "live").Entry!.EstimatedBytes);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Lookup_Does_Not_Mutate_Count_Or_Bytes_When_Expired()
    {
        FakeTimeProvider time = new();
        InMemoryStore cache = NewCache(time, s_ten);
        CacheScope scope = TestData.Scope();
        cache.Store(scope, "q", TestData.Answer("a"), TestData.Axis);
        time.Advance(s_ten);

        int count = cache.Count;
        long bytes = cache.EstimatedBytes;
        int queue = cache.EvictionQueueLength;
        for (int i = 0; i < 5; i++)
        {
            ExactLookupTests.AssertMiss(cache.FindExact(scope, "q"));
            ExactLookupTests.AssertMiss(cache.FindSimilar(scope, TestData.Axis));
        }

        Assert.Equal(count, cache.Count);
        Assert.Equal(bytes, cache.EstimatedBytes);
        Assert.Equal(queue, cache.EvictionQueueLength);
        Assert.Equal(1, cache.Count);
        cache.ValidateInvariants();
    }

    [Fact]
    public void ExpiresAt_Display_Value_Is_FakeUtcNow_Plus_Ttl()
    {
        DateTimeOffset start = new(2026, 12, 1, 8, 30, 0, TimeSpan.Zero);
        FakeTimeProvider time = new(start);
        InMemoryStore cache = NewCache(time, s_ten);
        CacheScope scope = TestData.Scope();

        CacheEntry byDefault = cache.Store(scope, "a", TestData.Answer("a"), TestData.Axis);
        Assert.Equal(start + s_ten, byDefault.ExpiresAt);

        time.Advance(TimeSpan.FromMinutes(5));
        CacheEntry perEntry = cache.Store(scope, "b", TestData.Answer("b"), TestData.Axis, new CacheEntryOptions { TimeToLive = TimeSpan.FromHours(2) });
        Assert.Equal(start + TimeSpan.FromMinutes(5) + TimeSpan.FromHours(2), perEntry.ExpiresAt);

        CacheEntry found = cache.FindExact(scope, "b").Entry!;
        Assert.Equal(perEntry.ExpiresAt, found.ExpiresAt);
    }

    [Fact]
    public void TimeProvider_Defaults_To_System_And_Rejects_Null()
    {
        InMemoryStoreOptions options = new() { SimilarityThreshold = 0.5f };
        Assert.Same(TimeProvider.System, options.TimeProvider);
        Assert.Throws<ArgumentNullException>(() => new InMemoryStoreOptions { SimilarityThreshold = 0.5f, TimeProvider = null! });

        // A cache with the default provider and a long TTL works without a fake clock.
        InMemoryStore cache = new(new InMemoryStoreOptions { SimilarityThreshold = 0.5f, TimeToLive = TimeSpan.FromHours(1) });
        CacheScope scope = TestData.Scope();
        cache.Store(scope, "q", TestData.Answer("a"), TestData.Axis);
        Assert.True(cache.FindExact(scope, "q").IsHit);
    }
}
