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
    public async Task EntryExpiresAtItsDeadline()
    {
        RequireCapability(StoreCapabilities.TimeToLive, SemdisTestingConstants.Skips.NoTimeToLive);
        ISemdisStore store = CreateStore(WithTimeToLive());
        CacheScope scope = ScopeFor();
        await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, Axis());

        Clock.Advance(SemdisTestingConstants.Limits.TimeToLive - SemdisTestingConstants.Limits.OneTick);
        Assert.True((await store.FindExactAsync(scope, SemdisTestingConstants.Texts.Question, Token)).IsHit);
        Assert.True((await store.FindSimilarAsync(scope, Axis(), cancellationToken: Token)).IsHit);

        Clock.Advance(SemdisTestingConstants.Limits.OneTick);
        AssertMiss(await store.FindExactAsync(scope, SemdisTestingConstants.Texts.Question, Token));
        AssertMiss(await store.FindSimilarAsync(scope, Axis(), cancellationToken: Token));
    }

    /// <summary>A time to live set on one entry replaces the cache default for that entry.</summary>
    [Fact]
    public async Task PerEntryTimeToLiveReplacesDefault()
    {
        RequireCapability(StoreCapabilities.TimeToLive, SemdisTestingConstants.Skips.NoTimeToLive);
        ISemdisStore store = CreateStore(WithTimeToLive());
        CacheScope scope = ScopeFor();
        await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, Axis(), new CacheEntryOptions { TimeToLive = SemdisTestingConstants.Limits.LongTimeToLive });
        await PutAsync(store, scope, SemdisTestingConstants.Texts.SecondQuestion, VectorAt(SemdisTestingConstants.Cosines.Close));

        Clock.Advance(SemdisTestingConstants.Limits.TimeToLive);

        Assert.True((await store.FindExactAsync(scope, SemdisTestingConstants.Texts.Question, Token)).IsHit);
        AssertMiss(await store.FindExactAsync(scope, SemdisTestingConstants.Texts.SecondQuestion, Token));
    }

    /// <summary>Storing the same question again replaces its time to live, also with none.</summary>
    [Fact]
    public async Task ReplacingAnEntryReplacesItsTimeToLive()
    {
        RequireCapability(StoreCapabilities.TimeToLive, SemdisTestingConstants.Skips.NoTimeToLive);
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, Axis(), new CacheEntryOptions { TimeToLive = SemdisTestingConstants.Limits.LongTimeToLive });
        await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, Axis(), new CacheEntryOptions { TimeToLive = SemdisTestingConstants.Limits.TimeToLive });
        await PutAsync(store, scope, SemdisTestingConstants.Texts.SecondQuestion, Axis(), new CacheEntryOptions { TimeToLive = SemdisTestingConstants.Limits.TimeToLive });
        await PutAsync(store, scope, SemdisTestingConstants.Texts.SecondQuestion, Axis());

        Clock.Advance(SemdisTestingConstants.Limits.TimeToLive);

        AssertMiss(await store.FindExactAsync(scope, SemdisTestingConstants.Texts.Question, Token));
        Assert.True((await store.FindExactAsync(scope, SemdisTestingConstants.Texts.SecondQuestion, Token)).IsHit);
    }

    /// <summary>An expired entry that is closer to the query does not hide a live entry that also reaches the threshold.</summary>
    [Fact]
    public async Task ExpiredCloserEntryDoesNotHideLiveEntry()
    {
        RequireCapability(StoreCapabilities.TimeToLive, SemdisTestingConstants.Skips.NoTimeToLive);
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        CacheEntry live = await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, VectorAt(SemdisTestingConstants.Cosines.Close));
        await PutAsync(store, scope, SemdisTestingConstants.Texts.SecondQuestion, Axis(), new CacheEntryOptions { TimeToLive = SemdisTestingConstants.Limits.TimeToLive });

        Clock.Advance(SemdisTestingConstants.Limits.TimeToLive);

        Assert.Equal(live.Id, (await store.FindSimilarAsync(scope, Axis(), cancellationToken: Token)).Entry?.Id);
    }

    /// <summary>An infinite time to live on an entry means it never expires, even when the cache has a default.</summary>
    [Fact]
    public async Task InfiniteTimeToLiveNeverExpires()
    {
        RequireCapability(StoreCapabilities.TimeToLive, SemdisTestingConstants.Skips.NoTimeToLive);
        ISemdisStore store = CreateStore(WithTimeToLive());
        CacheScope scope = ScopeFor();
        await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, Axis(), new CacheEntryOptions { TimeToLive = Timeout.InfiniteTimeSpan });

        Clock.Advance(SemdisTestingConstants.Limits.Forever);

        Assert.True((await store.FindExactAsync(scope, SemdisTestingConstants.Texts.Question, Token)).IsHit);
    }

    /// <summary>A time to live of zero is rejected.</summary>
    [Fact]
    public async Task ZeroTimeToLiveIsRejected()
    {
        RequireCapability(StoreCapabilities.TimeToLive, SemdisTestingConstants.Skips.NoTimeToLive);
        ISemdisStore store = CreateStore();

        await Assert.ThrowsAnyAsync<ArgumentException>(async () => await PutAsync(store, ScopeFor(), SemdisTestingConstants.Texts.Question, Axis(), new CacheEntryOptions { TimeToLive = SemdisTestingConstants.Limits.NoTime }));
    }

    /// <summary>Compact removes the expired entries and reports how many.</summary>
    [Fact]
    public async Task CompactRemovesExpiredEntries()
    {
        RequireCapability(StoreCapabilities.TimeToLive, SemdisTestingConstants.Skips.NoTimeToLive);
        ISemdisStore store = CreateStore(WithTimeToLive());
        CacheScope scope = ScopeFor();
        await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, Axis());
        await PutAsync(store, scope, SemdisTestingConstants.Texts.SecondQuestion, VectorAt(SemdisTestingConstants.Cosines.Close));
        Clock.Advance(SemdisTestingConstants.Limits.TimeToLive);

        Assert.Equal(2, await store.CompactAsync(Token));
        Assert.Equal(0, (await store.GetStatsAsync(Token)).EntryCount);
    }

    /// <summary>With an entry-count limit the store evicts older entries and keeps the newest.</summary>
    [Fact]
    public async Task EntryLimitEvictsOlderEntries()
    {
        RequireCapability(StoreCapabilities.SizeLimits, SemdisTestingConstants.Skips.NoSizeLimits);
        ISemdisStore store = CreateStore(DefaultSettings with { MaxEntries = SemdisTestingConstants.Limits.MaxEntries });
        CacheScope scope = ScopeFor();
        string last = string.Empty;
        for (int i = 0; i < SemdisTestingConstants.Limits.EntriesToStore; i++)
        {
            last = SemdisTestingConstants.Texts.Question + i;
            await PutAsync(store, scope, last, Axis());
        }

        Assert.True((await store.GetStatsAsync(Token)).EntryCount <= SemdisTestingConstants.Limits.MaxEntries);
        Assert.True((await store.FindExactAsync(scope, last, Token)).IsHit);
    }

    /// <summary>An entry larger than the per-entry limit is rejected by <c>TryStore</c> and throws from <c>Store</c>.</summary>
    [Fact]
    public async Task OversizedEntryIsRejected()
    {
        RequireCapability(StoreCapabilities.SizeLimits, SemdisTestingConstants.Skips.NoSizeLimits);
        ISemdisStore store = CreateStore(DefaultSettings with { MaxEntryBytes = SemdisTestingConstants.Limits.MaxEntryBytes });
        CacheScope scope = ScopeFor();

        StoreResult result = await store.TryStoreAsync(scope, SemdisTestingConstants.Texts.Question, new CachedResponse(SemdisTestingConstants.Texts.Answer), Axis(), cancellationToken: Token);

        Assert.Equal(StoreStatus.RejectedTooLarge, result.Status);
        await Assert.ThrowsAsync<CacheEntryTooLargeException>(async () => await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, Axis()));
        Assert.Equal(0, (await store.GetStatsAsync(Token)).EntryCount);
    }

    /// <summary>A store that does not report tags refuses an entry with tags instead of ignoring them.</summary>
    [Fact]
    public async Task StoreWithoutTagsRefusesTags()
    {
        RequireMissingCapability(StoreCapabilities.Tags, SemdisTestingConstants.Skips.HasTags);
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();

        await Assert.ThrowsAsync<NotSupportedException>(async () => await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, Axis(), new CacheEntryOptions { Tags = [SemdisTestingConstants.Texts.TagRefunds] }));
        await Assert.ThrowsAsync<NotSupportedException>(async () => await store.RemoveByTagAsync(scope, SemdisTestingConstants.Texts.TagRefunds, Token));
    }

    /// <summary>A store that does not report time to live refuses a per-entry time to live instead of ignoring it.</summary>
    [Fact]
    public async Task StoreWithoutTimeToLiveRefusesTimeToLive()
    {
        RequireMissingCapability(StoreCapabilities.TimeToLive, SemdisTestingConstants.Skips.HasTimeToLive);
        ISemdisStore store = CreateStore();

        await Assert.ThrowsAsync<NotSupportedException>(async () => await PutAsync(store, ScopeFor(), SemdisTestingConstants.Texts.Question, Axis(), new CacheEntryOptions { TimeToLive = SemdisTestingConstants.Limits.TimeToLive }));
    }
}
