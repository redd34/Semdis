using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Time.Testing;

namespace Semdis.InMemory.Tests;

[SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Test doubles throw on purpose.")]
public sealed class EngineHardeningTests
{
    public enum Mode
    {
        None,
        ThrowAdd,
        ThrowReplace,
        ThrowRemoveAt,
        ThrowLastRemoveAt,
        ThrowClear,
        BadAddSlot,
        BadSlot,
        NegativeSlot,
        IgnoreExpiry,
        NaNScore,
        LowScore,
    }

    private sealed class FaultyFactory(Mode mode) : IVectorIndexFactory
    {
        public Mode Mode { get; set; } = mode;

        public IVectorIndex Create(int dimensions) => new FaultyIndex(new FlatVectorIndexFactory().Create(dimensions), this);
    }

    private sealed class FaultyIndex(IVectorIndex inner, FaultyFactory owner) : IVectorIndex
    {
        public int Dimensions => inner.Dimensions;

        public int Count => inner.Count;

        public int Add(float[] unitVector)
        {
            if (owner.Mode == Mode.ThrowAdd)
            {
                throw new IOException("add failed");
            }

            int slot = inner.Add(unitVector);
            return owner.Mode == Mode.BadAddSlot ? slot + 5 : slot;
        }

        public void Replace(int slot, float[] unitVector)
        {
            if (owner.Mode == Mode.ThrowReplace)
            {
                throw new IOException("replace failed");
            }

            inner.Replace(slot, unitVector);
        }

        public int RemoveAt(int slot) =>
            owner.Mode == Mode.ThrowRemoveAt || (owner.Mode == Mode.ThrowLastRemoveAt && inner.Count == 1)
                ? throw new IOException("remove failed")
                : inner.RemoveAt(slot);

        public void Clear()
        {
            if (owner.Mode == Mode.ThrowClear)
            {
                throw new IOException("clear failed");
            }

            inner.Clear();
        }

        public bool TryFindBest(ReadOnlySpan<float> query, float queryNorm, float minScore, ReadOnlySpan<long> expiresAtTimestamps, long now, out VectorMatch best)
        {
            switch (owner.Mode)
            {
                case Mode.BadSlot:
                    best = new VectorMatch(99, 1f);
                    return true;
                case Mode.NegativeSlot:
                    best = new VectorMatch(-1, 1f);
                    return true;
                case Mode.IgnoreExpiry:
                    best = new VectorMatch(0, 1f);
                    return inner.Count > 0;
                case Mode.NaNScore:
                    best = new VectorMatch(0, float.NaN);
                    return inner.Count > 0;
                case Mode.LowScore:
                    best = new VectorMatch(0, 0.1f);
                    return inner.Count > 0;
                default:
                    return inner.TryFindBest(query, queryNorm, minScore, expiresAtTimestamps, now, out best);
            }
        }
    }

    private static (InMemoryStore Cache, FaultyFactory Factory, FakeTimeProvider Time) Make(Mode mode, TimeSpan? ttl = null)
    {
        FaultyFactory factory = new(mode);
        FakeTimeProvider time = new();
        InMemoryStore cache = new(
            new InMemoryStoreOptions { SimilarityThreshold = TestData.Threshold, TimeProvider = time, TimeToLive = ttl },
            new InMemoryStoreComponents { VectorIndexFactory = factory });
        return (cache, factory, time);
    }

    private static CacheEntry Put(InMemoryStore cache, CacheScope scope, string q, params string[] tags) =>
        cache.Store(scope, q, TestData.Answer("a " + q), TestData.Axis, new CacheEntryOptions { Tags = tags });

    [Fact]
    public void Throwing_Add_Leaves_Store_Consistent_And_Retry_Works()
    {
        (InMemoryStore cache, FaultyFactory factory, _) = Make(Mode.None);
        CacheScope scope = TestData.Scope();
        Put(cache, scope, "one");

        factory.Mode = Mode.ThrowAdd;
        Assert.Throws<IOException>(() => Put(cache, scope, "two"));
        Assert.Equal(1, cache.Count);
        cache.ValidateInvariants();
        Assert.False(cache.FindExact(scope, "two").IsHit);

        factory.Mode = Mode.None;
        Put(cache, scope, "two");
        Assert.Equal(2, cache.Count);
        Assert.True(cache.FindExact(scope, "two").IsHit);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Throwing_Replace_Keeps_Old_Entry_And_Counters()
    {
        (InMemoryStore cache, FaultyFactory factory, _) = Make(Mode.None);
        CacheScope scope = TestData.Scope();
        CacheEntry old = Put(cache, scope, "one");
        long bytes = cache.EstimatedBytes;

        factory.Mode = Mode.ThrowReplace;
        Assert.Throws<IOException>(() => Put(cache, scope, "one"));
        Assert.Equal(1, cache.Count);
        Assert.Equal(bytes, cache.EstimatedBytes);
        Assert.Same(old, cache.FindExact(scope, "one").Entry);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Wrong_Slot_From_Add_Throws_Without_Corrupting_Store()
    {
        (InMemoryStore cache, FaultyFactory factory, _) = Make(Mode.BadAddSlot);
        CacheScope scope = TestData.Scope();
        Assert.Throws<InvalidOperationException>(() => Put(cache, scope, "one"));
        Assert.Equal(0, cache.Count);
        Assert.False(cache.FindExact(scope, "one").IsHit);
        Assert.Equal(0, cache.Count);
        factory.Mode = Mode.None;
    }

    [Fact]
    public void Throwing_RemoveAt_Does_Not_Adjust_Counters()
    {
        (InMemoryStore cache, FaultyFactory factory, _) = Make(Mode.None);
        CacheScope scope = TestData.Scope();
        CacheEntry a = Put(cache, scope, "a");
        Put(cache, scope, "b");

        factory.Mode = Mode.ThrowRemoveAt;
        Assert.Throws<IOException>(() => cache.Remove(a.Id));
        Assert.Equal(2, cache.Count);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Throwing_Add_Or_Replace_Leaves_The_Tags_As_They_Were()
    {
        (InMemoryStore cache, FaultyFactory factory, _) = Make(Mode.None);
        CacheScope scope = TestData.Scope();
        Put(cache, scope, "one", "old");

        factory.Mode = Mode.ThrowAdd;
        Assert.Throws<IOException>(() => Put(cache, scope, "two", "new"));
        factory.Mode = Mode.ThrowReplace;
        Assert.Throws<IOException>(() => Put(cache, scope, "one", "new"));
        cache.ValidateInvariants();

        factory.Mode = Mode.None;
        Assert.Equal(0, cache.RemoveByTag(scope, "new"));
        Assert.Equal(1, cache.RemoveByTag(scope, "old"));
        cache.ValidateInvariants();
    }

    [Theory]
    [InlineData(Mode.ThrowRemoveAt, 3)]
    [InlineData(Mode.ThrowLastRemoveAt, 1)]
    public void Throwing_RemoveAt_During_RemoveByTag_Keeps_The_Rest_And_A_Retry_Finishes(Mode mode, int left)
    {
        (InMemoryStore cache, FaultyFactory factory, _) = Make(Mode.None);
        CacheScope scope = TestData.Scope();
        for (int i = 0; i < 3; i++)
        {
            Put(cache, scope, "q" + i, "shared", "own-" + i);
        }

        factory.Mode = mode;
        Assert.Throws<IOException>(() => cache.RemoveByTag(scope, "shared"));
        Assert.Equal(left, cache.Count);
        cache.ValidateInvariants();

        factory.Mode = Mode.None;
        Assert.Equal(left, cache.RemoveByTag(scope, "shared"));
        Assert.Equal(0, cache.Count);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Throwing_Clear_Does_Not_Adjust_Counters()
    {
        (InMemoryStore cache, FaultyFactory factory, _) = Make(Mode.None);
        CacheScope scope = TestData.Scope();
        Put(cache, scope, "a");
        Put(cache, scope, "b", "tag");

        factory.Mode = Mode.ThrowClear;
        Assert.Throws<IOException>(() => cache.RemoveScope(scope));
        Assert.Equal(2, cache.Count);
        cache.ValidateInvariants();
    }

    [Theory]
    [InlineData(Mode.BadSlot)]
    [InlineData(Mode.NegativeSlot)]
    [InlineData(Mode.NaNScore)]
    [InlineData(Mode.LowScore)]
    public void Misbehaving_Index_Result_Is_A_Miss(Mode mode)
    {
        (InMemoryStore cache, FaultyFactory factory, _) = Make(Mode.None);
        CacheScope scope = TestData.Scope();
        Put(cache, scope, "a");

        factory.Mode = mode;
        Assert.False(cache.FindSimilar(scope, TestData.Axis).IsHit);
        Assert.Empty(cache.FindCandidates(scope, TestData.Axis, 3, TestData.Threshold));
        cache.ValidateInvariants();
    }

    [Fact]
    public void Index_Ignoring_Expiry_Never_Returns_Expired_Entry()
    {
        (InMemoryStore cache, FaultyFactory factory, FakeTimeProvider time) = Make(Mode.None, TimeSpan.FromMinutes(1));
        CacheScope scope = TestData.Scope();
        Put(cache, scope, "a");
        Put(cache, scope, "b");
        factory.Mode = Mode.IgnoreExpiry;
        Assert.True(cache.FindSimilar(scope, TestData.Axis).IsHit);
        Assert.Single(cache.FindCandidates(scope, TestData.Axis, 2, TestData.Threshold)); // the index returns the first slot every time

        time.Advance(TimeSpan.FromMinutes(2));
        Assert.False(cache.FindSimilar(scope, TestData.Axis).IsHit);
        Assert.Empty(cache.FindCandidates(scope, TestData.Axis, 2, TestData.Threshold));
    }

    private sealed class NeverYieldingPolicy : IEvictionPolicy
    {
        private CacheEntry? _entry;

        public int Takes { get; private set; }

        public bool ObservesAccess => false;

        public int Length => 1;

        public void OnAdded(CacheEntry entry, int liveCount) => _entry ??= entry;

        public void OnAccessed(CacheEntry entry)
        {
        }

        public bool TryTakeVictim(ref CacheEntry? justAdded, ref int reprieveBudget, [NotNullWhen(true)] out CacheEntry? victim)
        {
            Takes++;
            victim = _entry; // always the same entry, which is removed after the first take
            return victim is not null;
        }

        public void Compact()
        {
        }
    }

    [Fact]
    public void Eviction_Policy_That_Repeats_Victims_Cannot_Hang_Store()
    {
        NeverYieldingPolicy policy = new();
        InMemoryStore cache = new(
            new InMemoryStoreOptions { SimilarityThreshold = TestData.Threshold, MaxEntries = 1 },
            new InMemoryStoreComponents { EvictionPolicy = policy });
        CacheScope scope = TestData.Scope();

        Put(cache, scope, "a");
        Put(cache, scope, "b"); // evicts "a" (the policy's one victim), then repeats it until the bound is hit
        Put(cache, scope, "c"); // over budget again; the policy only offers the removed entry

        Assert.True(policy.Takes > 0);
        Assert.Equal(2, cache.Count);
        cache.ValidateInvariants();
    }
}
