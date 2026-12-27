using Microsoft.Extensions.Time.Testing;

namespace Semdis.InMemory.Tests;

/// <summary>With <see cref="InMemoryStoreOptions.MaxTenantShare"/> a busy tenant evicts its own entries, and the accounting behind it stays right.</summary>
public sealed class TenantShareTests
{
    private const string Tag = "t";

    private static readonly CacheScope s_noisy = TestData.Scope("noisy");
    private static readonly CacheScope s_quiet = TestData.Scope("quiet");

    private static InMemoryStore Cache(double? share, int? maxEntries = null, long? maxBytes = null, TimeProvider? time = null, long? maxEntryBytes = null, IEvictionPolicy? policy = null) =>
        new(
            new InMemoryStoreOptions
            {
                SimilarityThreshold = TestData.Threshold,
                MaxEntries = maxEntries,
                MaxBytes = maxBytes,
                MaxEntryBytes = maxEntryBytes,
                MaxTenantShare = share,
                TimeProvider = time ?? TimeProvider.System,
            },
            new InMemoryStoreComponents { EvictionPolicy = policy });

    private static CacheEntry Put(InMemoryStore cache, CacheScope scope, string question, CacheEntryOptions? options = null, string answer = "answer") =>
        cache.Store(scope, question, TestData.Answer(answer), TestData.ReturnVector, options);

    // The names of the entries that are left, without marking any as hit.
    private static string Left(InMemoryStore cache, CacheScope scope, params CacheEntry[] entries)
    {
        cache.ValidateInvariants();
        return string.Join(' ', entries.Where(entry => entry.Scope.Equals(scope) && !entry.IsRemoved).Select(entry => entry.Question));
    }

    [Fact]
    public void A_Noisy_Tenant_Evicts_Only_Its_Own_Entries()
    {
        InMemoryStore cache = Cache(0.5, maxEntries: 10);
        CacheEntry[] quiet = [.. Enumerable.Range(0, 5).Select(i => Put(cache, s_quiet, "q" + i))];

        for (int i = 0; i < 1000; i++)
        {
            Put(cache, s_noisy, "n" + i);
        }

        Assert.Equal("q0 q1 q2 q3 q4", Left(cache, s_quiet, quiet));
        Assert.Equal(10, cache.Count);
        Assert.True(cache.FindExact(s_noisy, "n999").IsHit);
        Assert.False(cache.FindExact(s_noisy, "n994").IsHit);
    }

    [Fact]
    public void Without_A_Share_A_Noisy_Tenant_Evicts_The_Oldest_Entries_Of_Everyone()
    {
        InMemoryStore cache = Cache(share: null, maxEntries: 3);
        CacheEntry quiet = Put(cache, s_quiet, "q");

        for (int i = 0; i < 3; i++)
        {
            Put(cache, s_noisy, "n" + i);
        }

        Assert.True(quiet.IsRemoved);
        Assert.Equal(3, cache.Count);
        Assert.Equal(0, cache.TrackedTenantCount);
    }

    [Fact]
    public void A_Byte_Share_Evicts_Only_The_Tenants_Own_Entries()
    {
        long size = Put(TestData.Cache(), s_noisy, "n0").EstimatedBytes;
        InMemoryStore cache = Cache(0.25, maxBytes: size * 12);
        CacheEntry[] quiet = [.. Enumerable.Range(0, 3).Select(i => Put(cache, s_quiet, "q" + i))];
        CacheEntry[] noisy = [.. Enumerable.Range(0, 5).Select(i => Put(cache, s_noisy, "n" + i))];

        Assert.Equal("q0 q1 q2", Left(cache, s_quiet, quiet));
        Assert.Equal("n2 n3 n4", Left(cache, s_noisy, noisy));
    }

    [Fact]
    public void With_Both_Limits_The_Share_Of_Each_Holds()
    {
        long size = Put(TestData.Cache(), s_noisy, "n0").EstimatedBytes;

        InMemoryStore fewEntries = Cache(0.5, maxEntries: 4, maxBytes: size * 100);
        Assert.Equal("n3 n4", Left(fewEntries, s_noisy, [.. Enumerable.Range(0, 5).Select(i => Put(fewEntries, s_noisy, "n" + i))]));

        InMemoryStore fewBytes = Cache(0.5, maxEntries: 100, maxBytes: size * 4);
        Assert.Equal("n3 n4", Left(fewBytes, s_noisy, [.. Enumerable.Range(0, 5).Select(i => Put(fewBytes, s_noisy, "n" + i))]));
    }

    [Fact]
    public void All_Scopes_Of_A_Tenant_Count_Together()
    {
        InMemoryStore cache = Cache(0.5, maxEntries: 6);
        CacheScope other = TestData.Scope("noisy", revision: "kb-2");
        CacheEntry[] entries = [Put(cache, s_noisy, "a"), Put(cache, other, "b"), Put(cache, s_noisy, "c"), Put(cache, other, "d"), Put(cache, other, "e")];

        Assert.Equal("c", Left(cache, s_noisy, entries));
        Assert.Equal("d e", Left(cache, other, entries));
        Assert.Equal(1, cache.TrackedTenantCount);
    }

    [Fact]
    public void An_Entry_That_Was_Hit_Gets_A_Second_Chance_Within_Its_Tenant()
    {
        InMemoryStore cache = Cache(0.5, maxEntries: 4);
        CacheEntry a = Put(cache, s_noisy, "a");
        CacheEntry b = Put(cache, s_noisy, "b");
        Assert.True(cache.FindExact(s_noisy, "a").IsHit);

        CacheEntry c = Put(cache, s_noisy, "c");
        Assert.Equal("a c", Left(cache, s_noisy, a, b, c));

        CacheEntry d = Put(cache, s_noisy, "d");
        Assert.Equal(2, cache.Count);
        Assert.False(d.IsRemoved);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Shares_That_Add_Up_To_More_Than_One_Still_Fill_The_Cache_And_Then_Everyone_Is_Evicted()
    {
        InMemoryStore cache = Cache(0.5, maxEntries: 4);
        CacheEntry quiet = Put(cache, s_quiet, "q");
        CacheEntry[] others = [.. Enumerable.Range(0, 4).Select(i => Put(cache, TestData.Scope("tenant" + (i / 2)), "e" + i))];

        Assert.True(quiet.IsRemoved);
        Assert.DoesNotContain(others, entry => entry.IsRemoved);
        Assert.Equal(4, cache.Count);
        Assert.Equal(2, cache.TrackedTenantCount);
        cache.ValidateInvariants();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_Tenant_Over_Its_Share_For_A_Moment_Does_Not_Make_Another_Write_Evict_Other_Tenants(bool limitBytes)
    {
        long size = Put(TestData.Cache(), s_noisy, "n0").EstimatedBytes;
        var policy = new PausingPolicy("n2");
        InMemoryStore cache = Cache(0.5, maxEntries: limitBytes ? null : 4, maxBytes: limitBytes ? size * 4 : null, policy: policy);
        CacheEntry first = Put(cache, s_quiet, "q0");
        Put(cache, s_noisy, "n0");
        Put(cache, s_noisy, "n1");

        // "n2" is counted, and its tenant has not evicted for it yet, when the quiet tenant fills its own share.
        CacheEntry? second = null;
        policy.WhilePaused = () => second = Put(cache, s_quiet, "q1");
        Put(cache, s_noisy, "n2");

        Assert.Equal("q0 q1", Left(cache, s_quiet, first, second!));
        Assert.Equal(4, cache.Count);
    }

    [Fact]
    public void The_Configured_Policy_Still_Decides_The_Evictions_Of_The_Whole_Cache()
    {
        var policy = new ClockEvictionPolicy();
        InMemoryStore cache = Cache(0.5, maxEntries: 4, policy: policy);
        for (int i = 0; i < 20; i++)
        {
            Put(cache, TestData.Scope("tenant" + (i % 5)), "e" + i);
        }

        Assert.Equal(4, cache.Count);
        cache.ValidateInvariants();
        cache.Compact();
        Assert.Equal(4, policy.Length);
    }

    [Fact]
    public void An_Expired_Entry_Leaves_Before_A_Live_One()
    {
        var time = new FakeTimeProvider();
        InMemoryStore cache = Cache(0.5, maxEntries: 4, time: time);
        CacheEntry live = Put(cache, s_noisy, "live");
        CacheEntry expiring = Put(cache, s_noisy, "expiring", new CacheEntryOptions { TimeToLive = TimeSpan.FromMinutes(1) });
        time.Advance(TimeSpan.FromMinutes(2));

        CacheEntry added = Put(cache, s_noisy, "added");

        Assert.Equal("live added", Left(cache, s_noisy, live, expiring, added));
    }

    [Fact]
    public void An_Entry_Larger_Than_The_Byte_Share_Is_Rejected_And_Evicts_Nothing()
    {
        long size = Put(TestData.Cache(), s_noisy, "n0").EstimatedBytes;
        InMemoryStore cache = Cache(0.5, maxBytes: size * 4, maxEntryBytes: size * 4);
        CacheEntry kept = Put(cache, s_noisy, "n0");
        CachedResponse large = TestData.Answer(new string('x', (int)size));

        Assert.Equal(StoreStatus.RejectedTooLarge, cache.TryStore(s_noisy, "large", large, TestData.ReturnVector).Status);
        Assert.Throws<CacheEntryTooLargeException>(() => cache.Store(s_quiet, "large", large, TestData.ReturnVector));

        Assert.False(kept.IsRemoved);
        Assert.Equal(1, cache.Count);
        Assert.Equal(1, cache.TrackedTenantCount);
        cache.ValidateInvariants();
    }

    [Fact]
    public void A_Smaller_MaxEntryBytes_Still_Rejects()
    {
        long size = Put(TestData.Cache(), s_noisy, "n0").EstimatedBytes;
        InMemoryStore cache = Cache(0.5, maxBytes: size * 100, maxEntryBytes: size - 1);

        Assert.Equal(StoreStatus.RejectedTooLarge, cache.TryStore(s_noisy, "n0", TestData.Answer("answer"), TestData.ReturnVector).Status);
    }

    [Fact]
    public void Replacing_An_Entry_Counts_It_Once_With_Its_New_Size()
    {
        InMemoryStore cache = Cache(0.5, maxEntries: 4, maxBytes: 100_000);
        CacheEntry other = Put(cache, s_noisy, "other");
        for (int i = 0; i < 50; i++)
        {
            Put(cache, s_noisy, "same", answer: new string('x', i));
            cache.ValidateInvariants();
        }

        Assert.False(other.IsRemoved);
        Assert.Equal(2, cache.Count);
    }

    [Theory]
    [InlineData("remove")]
    [InlineData("tag")]
    [InlineData("scope")]
    [InlineData("expiry on write")]
    [InlineData("compact")]
    [InlineData("global eviction")]
    public void No_Accounting_Is_Left_For_A_Tenant_Without_Entries(string way)
    {
        var time = new FakeTimeProvider();
        InMemoryStore cache = Cache(0.5, maxEntries: 4, time: time);
        CacheEntry entry = Put(cache, s_noisy, "n", new CacheEntryOptions { Tags = [Tag], TimeToLive = TimeSpan.FromMinutes(1) });
        int expected = 0;
        switch (way)
        {
            case "remove":
                Assert.True(cache.Remove(entry.Id));
                break;
            case "tag":
                Assert.Equal(1, cache.RemoveByTag(s_noisy, Tag));
                break;
            case "scope":
                Assert.Equal(1, cache.RemoveScope(s_noisy));
                break;
            case "expiry on write":
                time.Advance(TimeSpan.FromMinutes(2));
                Put(cache, s_quiet, "q");
                expected = 1;
                break;
            case "compact":
                time.Advance(TimeSpan.FromMinutes(2));
                Assert.Equal(1, cache.Compact());
                break;
            default:
                for (int i = 0; i < 4; i++)
                {
                    Put(cache, TestData.Scope("tenant" + i), "e");
                }

                expected = 4;
                break;
        }

        Assert.True(entry.IsRemoved);
        Assert.Equal(expected, cache.TrackedTenantCount);
        cache.ValidateInvariants();

        Put(cache, s_noisy, "back");
        Assert.True(cache.FindExact(s_noisy, "back").IsHit);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Random_Changes_Keep_The_Accounting_Right_And_Every_Tenant_Within_Its_Share()
    {
        const int perTenant = 6;
        var random = new Random(27);
        var time = new FakeTimeProvider();
        InMemoryStore cache = Cache(0.3, maxEntries: 20, maxBytes: 20 * 400, time: time);
        CacheScope[] scopes = [.. Enumerable.Range(0, 12).Select(i => TestData.Scope("tenant" + (i % 6), revision: "kb" + (i / 6)))];
        for (int i = 0; i < 5000; i++)
        {
            CacheScope scope = scopes[random.Next(scopes.Length)];
            string question = "q" + random.Next(10);
            switch (random.Next(20))
            {
                case 0:
                    cache.RemoveScope(scope);
                    break;
                case 1:
                    cache.RemoveByTag(scope, Tag);
                    break;
                case 2:
                    time.Advance(TimeSpan.FromSeconds(20));
                    break;
                case 3:
                    cache.Compact();
                    break;
                case 4 or 5 when cache.FindExact(scope, question).Entry is { } entry:
                    Assert.True(cache.Remove(scope, entry.Id));
                    break;
                default:
                    Put(cache, scope, question, new CacheEntryOptions { Tags = i % 3 == 0 ? [Tag] : null, TimeToLive = i % 2 == 0 ? TimeSpan.FromMinutes(1) : null }, new string('x', random.Next(100)));
                    break;
            }

            cache.ValidateInvariants();
            Assert.True(cache.Count <= 20);
        }

        cache.Compact();
        foreach (IGrouping<string, CacheScope> tenant in scopes.GroupBy(scope => scope.TenantId, StringComparer.Ordinal))
        {
            Assert.InRange(tenant.Sum(cache.RemoveScope), 0, perTenant);
        }

        Assert.Equal(0, cache.TrackedTenantCount);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Lookups_Allocate_Nothing()
    {
        InMemoryStore cache = Cache(0.5, maxEntries: 4);
        Put(cache, s_noisy, TestData.ReturnQuestion);
        float[] query = TestData.ReturnParaphraseVector;
        long allocated = 0;
        int hits = 0;
        for (int i = 0; i < 3; i++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            hits += cache.FindExact(s_noisy, TestData.ReturnQuestion).IsHit ? 1 : 0;
            hits += cache.FindSimilar(s_noisy, query).IsHit ? 1 : 0;
            hits += cache.FindExact(s_noisy, "nothing like it").IsHit ? 1 : 0;
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.Equal(6, hits);
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void The_Queue_Of_A_Tenant_Stays_Short_While_Its_Entries_Are_Replaced()
    {
        TenantShares shares = TenantShares.Create(new InMemoryStoreOptions { SimilarityThreshold = TestData.Threshold, MaxEntries = 10, MaxTenantShare = 1 })!;
        shares.Add(NewEntry());
        for (int i = 0; i < 1000; i++)
        {
            CacheEntry replaced = NewEntry();
            shares.Add(replaced);
            replaced.ReleaseTracking();
            shares.Remove(replaced);
        }

        TenantUsage usage = shares.Find(s_noisy.TenantId)!;
        Assert.Equal(1, usage.Count);
        Assert.InRange(usage.Clock.Length, 1, 20);

        shares.Compact();
        Assert.Equal(1, usage.Clock.Length);

        static CacheEntry NewEntry() => new(Guid.CreateVersion7(), s_noisy, "q", TestData.Answer("a"));
    }

    [Theory]
    [InlineData(100, 0.29, 29)]
    [InlineData(10, 0.25, 2)]
    [InlineData(3, 1, 3)]
    [InlineData(10, 0.1, 1)]
    [InlineData(30, 1.0 / 3, 10)]
    [InlineData(49, 1.0 / 49, 1)]
    public void The_Share_Of_Entries_Is_Rounded_Down_And_Not_Hurt_By_Binary_Fractions(int maxEntries, double share, int expected)
    {
        InMemoryStore cache = Cache(share, maxEntries);
        for (int i = 0; i < 100; i++)
        {
            Put(cache, s_noisy, "n" + i);
        }

        Assert.Equal(expected, cache.Count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-0.1)]
    [InlineData(1.01)]
    [InlineData(double.NaN)]
    public void A_Share_Out_Of_Range_Throws(double share) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new InMemoryStoreOptions { SimilarityThreshold = TestData.Threshold, MaxTenantShare = share });

    [Fact]
    public void A_Share_Without_A_Limit_Throws_At_Construction() =>
        Assert.Contains("Set at least one of them", Assert.Throws<ArgumentException>(() => Cache(0.5)).Message, StringComparison.Ordinal);

    [Fact]
    public void A_Share_Of_Less_Than_One_Entry_Throws_At_Construction() =>
        Assert.Contains("at least one entry", Assert.Throws<ArgumentException>(() => Cache(0.3, maxEntries: 3)).Message, StringComparison.Ordinal);

    /// <summary>Runs an action on another thread while the store adds one given entry, which is between counting it and evicting for it.</summary>
    private sealed class PausingPolicy(string question) : ClockEvictionPolicy
    {
        public Action WhilePaused { get; set; } = () => { };

        public override void OnAdded(CacheEntry entry, int liveCount)
        {
            base.OnAdded(entry, liveCount);
            if (entry.Question == question)
            {
                var other = new Thread(() => WhilePaused()) { IsBackground = true };
                other.Start();
                Assert.True(other.Join(TimeSpan.FromSeconds(30)), "The other write did not finish in time.");
            }
        }
    }
}
