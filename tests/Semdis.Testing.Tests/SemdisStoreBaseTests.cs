using Microsoft.Extensions.Time.Testing;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Embeddings;
using Semdis.Abstractions.Matching;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.Abstractions.Stores;
using Semdis.Testing.SampleProvider;

namespace Semdis.Testing.Tests;

/// <summary>
/// The protocol of <see cref="SemdisStoreBase"/>, case by case. Each test holds or fails a chosen call of the sample database, so the
/// race or the crash happens at the same point on every run.
/// </summary>
public sealed class SemdisStoreBaseTests
{
    private const string Question = "how do I return an item";
    private const string Other = "where is my order";
    private const string Tag = "refunds";
    private const string UnrelatedTag = "shipping";

    // More entries than one delete call takes, so that a sweep has a middle to crash in.
    private const int ManyEntries = 150;

    private static readonly TimeSpan s_patience = TimeSpan.FromSeconds(10);

    private static readonly CacheScope s_scope = new()
    {
        TenantId = "tenant",
        AuthorizationScope = "public",
        KnowledgeRevision = "1",
        RequestContext = "faq",
        EmbeddingModel = "model",
        EmbeddingDimensions = 4,
    };

    private readonly SampleDatabase _database = new();
    private readonly SampleStore _store;

    public SemdisStoreBaseTests() => _store = new SampleStore(
        _database,
        new StoreCreationContext(
            "cache",
            new StoreSettings(0.9f, ExactMatchMode.Normalized, TimeToLive: null, MaxEntries: null, MaxBytes: null, MaxEntryBytes: null),
            new EmbedderIdentity("model", 4),
            Services: null,
            new FakeTimeProvider()));

    public enum Invalidation
    {
        Scope,
        Tag,
        Entry,
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(Invalidation.Scope)]
    [InlineData(Invalidation.Tag)]
    [InlineData(Invalidation.Entry)]
    public async Task ALateUpsertAfterAnInvalidationIsHidden(Invalidation kind)
    {
        CacheEntry old = await Put(Question, "old", tag: Tag);
        long version = await _store.GetScopeVersionAsync(s_scope, Ct);
        SamplePause pause = _database.Pause(SampleOperation.WriteRecord);
        Task<StoreResult> late = TryPut(Question, "late", version, Tag);
        await Reached(pause);

        await Invalidate(kind, old.Id);
        pause.Release();

        // The write is ordered at its version check, so it reports success, and nothing can read what it wrote.
        Assert.True((await late).IsStored);
        await AssertMisses(Question);
    }

    [Theory]
    [InlineData(true, StoreStatus.RejectedStaleScope, "new")]
    [InlineData(false, StoreStatus.Replaced, "stale")]
    public async Task AStaleWriterDoesNotDestroyANewerWrite(bool versioned, StoreStatus status, string kept)
    {
        long version = await _store.GetScopeVersionAsync(s_scope, Ct);
        SamplePause pause = _database.Pause(SampleOperation.WriteRecord);
        Task<StoreResult> stale = TryPut(Question, "stale", versioned ? version : null);
        await Reached(pause);
        await _store.RemoveScopeAsync(s_scope, Ct);
        await Put(Question, "new");

        pause.Release();

        // With a token the late write is refused. Without one it is the last writer, and is written again under the new version.
        Assert.Equal(status, (await stale).Status);
        Assert.Equal(kept, await ExactAnswer(Question));
    }

    [Theory]
    [InlineData(SampleOperation.ReadState, StoreStatus.RejectedStaleScope, "old")]
    [InlineData(SampleOperation.WriteRecord, StoreStatus.Replaced, "new")]
    public async Task AReplaceRacingAnUnrelatedInvalidationKeepsTheOldEntryOrReplacesIt(SampleOperation heldAt, StoreStatus status, string kept)
    {
        await Put(Question, "old");
        long version = await _store.GetScopeVersionAsync(s_scope, Ct);
        SamplePause pause = _database.Pause(heldAt);
        Task<StoreResult> replace = TryPut(Question, "new", version);
        await Reached(pause);

        await _store.RemoveByTagAsync(s_scope, UnrelatedTag, Ct);
        pause.Release();

        // Rejected before the version check means nothing changed. After it, the write was ordered first and stands.
        Assert.Equal(status, (await replace).Status);
        Assert.Equal(kept, await ExactAnswer(Question));
    }

    [Theory]
    [InlineData(Invalidation.Scope, SampleOperation.ListRecords, 0, 0)]
    [InlineData(Invalidation.Scope, SampleOperation.DeleteRecords, 1, 0)]
    [InlineData(Invalidation.Tag, SampleOperation.ListRecords, 0, 1)]
    [InlineData(Invalidation.Tag, SampleOperation.DeleteRecords, 1, 1)]
    [InlineData(Invalidation.Entry, SampleOperation.ReadRecord, 0, ManyEntries)]
    [InlineData(Invalidation.Entry, SampleOperation.DeleteRecords, 0, ManyEntries)]
    public async Task ACrashAfterTheCommitLeavesNothingTargetedReadable(Invalidation kind, SampleOperation failing, int skip, int survivors)
    {
        var entries = new List<CacheEntry>();
        for (int i = 0; i < ManyEntries; i++)
        {
            entries.Add(await Put(Question + i, "tagged", tag: Tag));
        }

        await Put(Other, "untagged", Near());
        _database.Fail(failing, skip);

        await Assert.ThrowsAsync<IOException>(() => Invalidate(kind, entries[0].Id));

        IEnumerable<int> targeted = Enumerable.Range(0, kind == Invalidation.Entry ? 1 : ManyEntries);
        foreach (int i in targeted)
        {
            Assert.Null(await ExactAnswer(Question + i));
        }

        Assert.Equal(survivors > 0, (await _store.FindSimilarAsync(s_scope, Axis(), cancellationToken: Ct)).IsHit);

        // What the crash left behind is hidden, and Compact removes it. Nothing had expired.
        Assert.Equal(0, await _store.CompactAsync(Ct));
        Assert.Equal(survivors, (await _store.GetStatsAsync(Ct)).EntryCount);
    }

    [Theory]
    [InlineData(Invalidation.Scope, false)]
    [InlineData(Invalidation.Tag, false)]
    [InlineData(Invalidation.Entry, false)]
    [InlineData(Invalidation.Scope, true)]
    [InlineData(Invalidation.Tag, true)]
    [InlineData(Invalidation.Entry, true)]
    public async Task ALostOrOvertakenStateReplyStillReportsTheRemoval(Invalidation kind, bool overtaken)
    {
        CacheEntry entry = await Put(Question, "old", tag: Tag);
        _database.LoseNextStateReply(overtaken ? () => _store.RemoveByTagAsync(s_scope, UnrelatedTag, Ct).AsTask() : null);

        Assert.Equal(1, await Invalidate(kind, entry.Id));
        await AssertMisses(Question);
    }

    [Fact]
    public async Task MarkTrimmingNeverRevivesAnEntry()
    {
        await Put("untouched", "older", Near());
        long version = await _store.GetScopeVersionAsync(s_scope, Ct);
        SamplePause pause = _database.Pause(SampleOperation.WriteRecord);
        Task<StoreResult> late = TryPut(Question, "late", version, Tag);
        await Reached(pause);
        await _store.RemoveByTagAsync(s_scope, Tag, Ct);

        // More removals than a state holds marks for, so the oldest, the one that hides the late write, is folded into the floor.
        for (int i = 0; i < 130; i++)
        {
            await _store.RemoveByTagAsync(s_scope, UnrelatedTag + i, Ct);
        }

        await Put("newer", "newer", Near());
        pause.Release();
        await late;

        Assert.Null(await ExactAnswer(Question));
        Assert.Equal("newer", (await _store.FindSimilarAsync(s_scope, Axis(), cancellationToken: Ct)).Entry?.Response.Text);

        // The price of folding: an older entry that no removal targeted is a miss too.
        Assert.Null(await ExactAnswer("untouched"));
    }

    [Fact]
    public async Task HiddenCloserCandidatesDoNotMaskALiveMatch()
    {
        CacheEntry live = await Put(Other, "live", Near());
        for (int i = 0; i < 20; i++)
        {
            await Put(Question + i, "hidden", tag: Tag);
        }

        // The sweep crashes, so the closer entries stay in the database, hidden by a tag mark that a search cannot filter on.
        _database.Fail(SampleOperation.DeleteRecords);
        await Assert.ThrowsAsync<IOException>(async () => await _store.RemoveByTagAsync(s_scope, Tag, Ct));

        Assert.Equal(live.Id, (await _store.FindSimilarAsync(s_scope, Axis(), cancellationToken: Ct)).Entry?.Id);
    }

    [Fact]
    public async Task AFailedInitializationIsRetried()
    {
        _database.Fail(SampleOperation.Initialize);

        await Assert.ThrowsAsync<IOException>(async () => await _store.FindExactAsync(s_scope, Question, Ct));
        await Put(Question, "answer");

        Assert.Equal("answer", await ExactAnswer(Question));
        Assert.Equal(2, _database.CallsOf(SampleOperation.Initialize));
    }

    [Fact]
    public async Task ACallerThatGivesUpDoesNotCancelTheInitialization()
    {
        SamplePause pause = _database.Pause(SampleOperation.Initialize);
        using var impatient = new CancellationTokenSource();
        Task<CacheLookupResult> first = Find(impatient.Token);
        await Reached(pause);

        await impatient.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Task<CacheLookupResult> second = Find(Ct);
        pause.Release();

        Assert.False((await second).IsHit);
        Assert.Equal(1, _database.CallsOf(SampleOperation.Initialize));
    }

    private static float[] Axis() => [1f, 0f, 0f, 0f];

    private async Task<CacheLookupResult> Find(CancellationToken cancellationToken) => await _store.FindExactAsync(s_scope, Question, cancellationToken);

    // Above the threshold against Axis, and farther from it than Axis itself.
    private static float[] Near() => [0.95f, MathF.Sqrt(1f - (0.95f * 0.95f)), 0f, 0f];

    private static Task Reached(SamplePause pause) => pause.Reached.WaitAsync(s_patience, Ct);

    private ValueTask<CacheEntry> Put(string question, string answer, float[]? vector = null, string? tag = null)
        => _store.StoreAsync(s_scope, question, new CachedResponse(answer), vector ?? Axis(), new CacheEntryOptions { Tags = tag is null ? null : [tag] }, Ct);

    private Task<StoreResult> TryPut(string question, string answer, long? version, string? tag = null)
        => _store.TryStoreAsync(s_scope, question, new CachedResponse(answer), Axis(), new CacheEntryOptions { ExpectedScopeVersion = version, Tags = tag is null ? null : [tag] }, Ct).AsTask();

    // Returns how many entries the call reports as removed.
    private async Task<int> Invalidate(Invalidation kind, Guid entryId) => kind switch
    {
        Invalidation.Scope => await _store.RemoveScopeAsync(s_scope, Ct),
        Invalidation.Tag => await _store.RemoveByTagAsync(s_scope, Tag, Ct),
        _ => await _store.RemoveAsync(s_scope, entryId, Ct) ? 1 : 0,
    };

    private async Task<string?> ExactAnswer(string question) => (await _store.FindExactAsync(s_scope, question, Ct)).Entry?.Response.Text;

    private async Task AssertMisses(string question)
    {
        Assert.Null(await ExactAnswer(question));
        Assert.False((await _store.FindSimilarAsync(s_scope, Axis(), cancellationToken: Ct)).IsHit);
    }
}
