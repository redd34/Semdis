using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.Abstractions.Stores;
using Semdis.Testing.Constants;

namespace Semdis.Testing.Conformance;

public abstract partial class SemdisStoreConformanceTests
{
    private static StoreSettings WithTimeToLive() => DefaultSettings with { TimeToLive = SemdisTestingConstants.Limits.TimeToLive };

    /// <summary>An entry is live one tick before its deadline and gone at the deadline, for exact and semantic lookups.</summary>
    [Fact]
    public void EntryExpiresAtItsDeadline()
    {
        RequireCapability(StoreCapabilities.TimeToLive, SemdisTestingConstants.Skips.NoTimeToLive);
        ISemdisStore store = CreateStore(WithTimeToLive());
        CacheScope scope = ScopeFor();
        Put(store, scope, SemdisTestingConstants.Texts.Question, Axis());

        Clock.Advance(SemdisTestingConstants.Limits.TimeToLive - SemdisTestingConstants.Limits.OneTick);
        Assert.True(store.FindExact(scope, SemdisTestingConstants.Texts.Question).IsHit);
        Assert.True(store.FindSimilar(scope, Axis()).IsHit);

        Clock.Advance(SemdisTestingConstants.Limits.OneTick);
        AssertMiss(store.FindExact(scope, SemdisTestingConstants.Texts.Question));
        AssertMiss(store.FindSimilar(scope, Axis()));
    }

    /// <summary>A time to live set on one entry replaces the cache default for that entry.</summary>
    [Fact]
    public void PerEntryTimeToLiveReplacesDefault()
    {
        RequireCapability(StoreCapabilities.TimeToLive, SemdisTestingConstants.Skips.NoTimeToLive);
        ISemdisStore store = CreateStore(WithTimeToLive());
        CacheScope scope = ScopeFor();
        Put(store, scope, SemdisTestingConstants.Texts.Question, Axis(), new CacheEntryOptions { TimeToLive = SemdisTestingConstants.Limits.LongTimeToLive });
        Put(store, scope, SemdisTestingConstants.Texts.SecondQuestion, VectorAt(SemdisTestingConstants.Cosines.Close));

        Clock.Advance(SemdisTestingConstants.Limits.TimeToLive);

        Assert.True(store.FindExact(scope, SemdisTestingConstants.Texts.Question).IsHit);
        AssertMiss(store.FindExact(scope, SemdisTestingConstants.Texts.SecondQuestion));
    }

    /// <summary>An infinite time to live on an entry means it never expires, even when the cache has a default.</summary>
    [Fact]
    public void InfiniteTimeToLiveNeverExpires()
    {
        RequireCapability(StoreCapabilities.TimeToLive, SemdisTestingConstants.Skips.NoTimeToLive);
        ISemdisStore store = CreateStore(WithTimeToLive());
        CacheScope scope = ScopeFor();
        Put(store, scope, SemdisTestingConstants.Texts.Question, Axis(), new CacheEntryOptions { TimeToLive = Timeout.InfiniteTimeSpan });

        Clock.Advance(SemdisTestingConstants.Limits.Forever);

        Assert.True(store.FindExact(scope, SemdisTestingConstants.Texts.Question).IsHit);
    }

    /// <summary>A time to live of zero is rejected.</summary>
    [Fact]
    public void ZeroTimeToLiveIsRejected()
    {
        RequireCapability(StoreCapabilities.TimeToLive, SemdisTestingConstants.Skips.NoTimeToLive);
        ISemdisStore store = CreateStore();

        Assert.ThrowsAny<ArgumentException>(() => Put(store, ScopeFor(), SemdisTestingConstants.Texts.Question, Axis(), new CacheEntryOptions { TimeToLive = SemdisTestingConstants.Limits.NoTime }));
    }

    /// <summary>Compact removes the expired entries and reports how many.</summary>
    [Fact]
    public void CompactRemovesExpiredEntries()
    {
        RequireCapability(StoreCapabilities.TimeToLive, SemdisTestingConstants.Skips.NoTimeToLive);
        ISemdisStore store = CreateStore(WithTimeToLive());
        CacheScope scope = ScopeFor();
        Put(store, scope, SemdisTestingConstants.Texts.Question, Axis());
        Put(store, scope, SemdisTestingConstants.Texts.SecondQuestion, VectorAt(SemdisTestingConstants.Cosines.Close));
        Clock.Advance(SemdisTestingConstants.Limits.TimeToLive);

        Assert.Equal(2, store.Compact());
        Assert.Equal(0, store.Count);
    }

    /// <summary>With an entry-count limit the store evicts older entries and keeps the newest.</summary>
    [Fact]
    public void EntryLimitEvictsOlderEntries()
    {
        RequireCapability(StoreCapabilities.SizeLimits, SemdisTestingConstants.Skips.NoSizeLimits);
        ISemdisStore store = CreateStore(DefaultSettings with { MaxEntries = SemdisTestingConstants.Limits.MaxEntries });
        CacheScope scope = ScopeFor();
        string last = string.Empty;
        for (int i = 0; i < SemdisTestingConstants.Limits.EntriesToStore; i++)
        {
            last = SemdisTestingConstants.Texts.Question + i;
            Put(store, scope, last, Axis());
        }

        Assert.True(store.Count <= SemdisTestingConstants.Limits.MaxEntries);
        Assert.True(store.FindExact(scope, last).IsHit);
    }

    /// <summary>An entry larger than the per-entry limit is rejected by <c>TryStore</c> and throws from <c>Store</c>.</summary>
    [Fact]
    public void OversizedEntryIsRejected()
    {
        RequireCapability(StoreCapabilities.SizeLimits, SemdisTestingConstants.Skips.NoSizeLimits);
        ISemdisStore store = CreateStore(DefaultSettings with { MaxEntryBytes = SemdisTestingConstants.Limits.MaxEntryBytes });
        CacheScope scope = ScopeFor();

        StoreResult result = store.TryStore(scope, SemdisTestingConstants.Texts.Question, new CachedResponse(SemdisTestingConstants.Texts.Answer), Axis());

        Assert.Equal(StoreStatus.RejectedTooLarge, result.Status);
        Assert.Throws<CacheEntryTooLargeException>(() => Put(store, scope, SemdisTestingConstants.Texts.Question, Axis()));
        Assert.Equal(0, store.Count);
    }

    /// <summary>A store that does not report tags refuses an entry with tags instead of ignoring them.</summary>
    [Fact]
    public void StoreWithoutTagsRefusesTags()
    {
        RequireMissingCapability(StoreCapabilities.Tags, SemdisTestingConstants.Skips.HasTags);
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();

        Assert.Throws<NotSupportedException>(() => Put(store, scope, SemdisTestingConstants.Texts.Question, Axis(), new CacheEntryOptions { Tags = [SemdisTestingConstants.Texts.TagRefunds] }));
        Assert.Throws<NotSupportedException>(() => store.RemoveByTag(scope, SemdisTestingConstants.Texts.TagRefunds));
    }

    /// <summary>A store that does not report time to live refuses a per-entry time to live instead of ignoring it.</summary>
    [Fact]
    public void StoreWithoutTimeToLiveRefusesTimeToLive()
    {
        RequireMissingCapability(StoreCapabilities.TimeToLive, SemdisTestingConstants.Skips.HasTimeToLive);
        ISemdisStore store = CreateStore();

        Assert.Throws<NotSupportedException>(() => Put(store, ScopeFor(), SemdisTestingConstants.Texts.Question, Axis(), new CacheEntryOptions { TimeToLive = SemdisTestingConstants.Limits.TimeToLive }));
    }
}
