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

    private static readonly StoreCreationContext s_context = new(
        "cache",
        new StoreSettings(0.9f, ExactMatchMode.Normalized, TimeToLive: null, MaxEntries: null, MaxBytes: null, MaxEntryBytes: null),
        new EmbedderIdentity("model", 4),
        Services: null,
        new FakeTimeProvider());

    private readonly SampleDatabase _database = new();
    private readonly SampleStore _store;

    public SemdisStoreBaseTests() => _store = new SampleStore(_database, s_context);

    public enum Invalidation
    {
        Scope,
        Tag,
        Entry,
        Tenant,
    }

    public enum CallerText
    {
        Question,
        Answer,
        Tag,
        RemovedTag,
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(Invalidation.Scope)]
    [InlineData(Invalidation.Tag)]
    [InlineData(Invalidation.Entry)]
    [InlineData(Invalidation.Tenant)]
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
    [InlineData(false, StoreStatus.Stored, "new")]
    public async Task AStaleWriterDoesNotDestroyANewerWrite(bool versioned, StoreStatus status, string kept)
    {
        long version = await _store.GetScopeVersionAsync(s_scope, Ct);
        SamplePause pause = _database.Pause(SampleOperation.WriteRecord);
        Task<StoreResult> stale = TryPut(Question, "stale", versioned ? version : null);
        await Reached(pause);
        await _store.RemoveScopeAsync(s_scope, Ct);
        await Put(Question, "new");

        pause.Release();

        // With a token the late write is refused. Without one it is ordered before the newer write. Neither is written again.
        Assert.Equal(status, (await stale).Status);
        Assert.Equal(kept, await ExactAnswer(Question));
    }

    [Fact]
    public async Task AWriteReportedSupersededAfterItLandedDoesNotComeBack()
    {
        // The write lands, and before the reply a removal targets it and a newer answer replaces it. The database then reports it
        // superseded, as a read-back after a filtered upsert, or a driver that retries a conditional put, does.
        var ambiguous = new AmbiguousStore(_database, s_context)
        {
            BeforeReply = async () =>
            {
                Assert.Equal("removed", await ExactAnswer(Question));
                await _store.RemoveByTagAsync(s_scope, Tag, Ct);
                await Put(Question, "new");
            },
        };

        StoreResult result = await ambiguous.TryStoreAsync(s_scope, Question, new CachedResponse("removed"), Axis(), new CacheEntryOptions { Tags = [Tag] }, Ct);

        Assert.Equal("new", await ExactAnswer(Question));
        Assert.Equal(StoreStatus.Stored, result.Status);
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
    [InlineData(Invalidation.Tenant, SampleOperation.ListRecords, 0, 0)]
    [InlineData(Invalidation.Tenant, SampleOperation.DeleteRecords, 1, 0)]
    [InlineData(Invalidation.Tag, SampleOperation.ListRecords, 0, 1)]
    [InlineData(Invalidation.Tag, SampleOperation.DeleteRecords, 1, 1)]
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

        for (int i = 0; i < ManyEntries; i++)
        {
            Assert.Null(await ExactAnswer(Question + i));
        }

        Assert.Equal(survivors > 0, (await _store.FindSimilarAsync(s_scope, Axis(), cancellationToken: Ct)).IsHit);

        // What the crash left behind is hidden, and Compact removes it. Nothing had expired.
        Assert.Equal(0, await _store.CompactAsync(Ct));
        Assert.Equal(survivors, (await _store.GetStatsAsync(Ct)).EntryCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACommittedEntryRemovalIsReportedThoughItsDeleteDoesNotFinish(bool cancelled)
    {
        CacheEntry entry = await Put(Question, "old");
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        _database.Schedule = async operation =>
        {
            await Task.Yield();
            if (operation != SampleOperation.DeleteRecords)
            {
                return;
            }

            if (!cancelled)
            {
                throw new IOException("The connection was lost.");
            }

            await caller.CancelAsync();
        };

        Assert.True(await _store.RemoveAsync(s_scope, entry.Id, caller.Token));

        // What is left behind is hidden, and Compact removes it.
        _database.Schedule = null;
        await AssertMisses(Question);
        Assert.Equal(1, (await _store.GetStatsAsync(Ct)).EntryCount);
        await _store.CompactAsync(Ct);
        Assert.Equal(0, (await _store.GetStatsAsync(Ct)).EntryCount);
    }

    // A scope state remembers its latest 16 writes.
    [Theory]
    [InlineData(15, true)]
    [InlineData(16, false)]
    public async Task ARemovalWithALostReplyNeverReportsThatNothingWasRemoved(int others, bool confirmed)
    {
        CacheEntry entry = await Put(Question, "old");
        _database.LoseNextStateReply(async () =>
        {
            for (int i = 0; i < others; i++)
            {
                await _store.RemoveByTagAsync(s_scope, UnrelatedTag + i, Ct);
            }
        });
        Task<bool> Remove() => _store.RemoveAsync(s_scope, entry.Id, Ct).AsTask();

        if (confirmed)
        {
            Assert.True(await Remove());
        }
        else
        {
            await Assert.ThrowsAsync<InvalidOperationException>(Remove);
        }

        await AssertMisses(Question);
    }

    [Fact]
    public async Task ManyInvalidationsOfOneScopeAtOnceAllCommit()
    {
        const int invalidations = 300;

        await Task.WhenAll(Enumerable.Range(0, invalidations)
            .Select(i => Task.Run(async () => await _store.RemoveByTagAsync(s_scope, Tag + i, Ct), Ct)));

        Assert.Equal(invalidations, await _store.GetScopeVersionAsync(s_scope, Ct));
    }

    [Theory]
    [InlineData("""{"format":2,"floor":0,"marks":{},"prefixes":{"a":1},"writes":[]}""")]
    [InlineData("""{"floor":0,"marks":{},"writes":[]}""")]
    public async Task AStateOfAnotherFormatIsRefusedAndKept(string data)
    {
        await Put(Question, "answer");
        var state = new StoreScopeState(1, data);
        Assert.True(await _database.TryWriteStateAsync(s_context.CacheName, s_scope.Fingerprint, state, Ct));

        // A later release wrote it: what it hides is not known here, so nothing is served and nothing is written over it.
        await Assert.ThrowsAsync<InvalidOperationException>(() => ExactAnswer(Question));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await _store.GetScopeVersionAsync(s_scope, Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => TryPut(Question, "new", version: 1));
        Assert.Equal(1, _database.CallsOf(SampleOperation.WriteRecord));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await _store.RemoveByTagAsync(s_scope, Tag, Ct));
        Assert.Equal(state, await _database.ReadStateAsync(s_context.CacheName, s_scope.Fingerprint, Ct));
    }

    [Fact]
    public async Task AnEntryTooLargeForTheDatabaseIsRejectedAndChangesNothing()
    {
        await Put(Question, "old");
        _database.Schedule = operation => operation == SampleOperation.WriteRecord
            ? Task.FromException(new CacheEntryTooLargeException(500_000, 400_000))
            : Task.CompletedTask;

        StoreResult rejected = await TryPut(Question, "large", version: null);
        await Assert.ThrowsAsync<CacheEntryTooLargeException>(async () => await Put(Question, "large"));

        Assert.Equal(StoreStatus.RejectedTooLarge, rejected.Status);
        Assert.Equal(500_000, rejected.EstimatedBytes);
        Assert.Equal("old", await ExactAnswer(Question));
    }

    [Theory]
    [InlineData(CallerText.Question)]
    [InlineData(CallerText.Answer)]
    [InlineData(CallerText.Tag)]
    [InlineData(CallerText.RemovedTag)]
    public async Task AnUnpairedSurrogateIsRefusedAndNothingIsWritten(CallerText part)
    {
        const string bad = "before\uD800after";
        Func<Task> call = part switch
        {
            CallerText.Question => async () => await Put(bad, "answer"),
            CallerText.Answer => async () => await Put(Question, bad),
            CallerText.Tag => async () => await Put(Question, "answer", tag: bad),
            _ => async () => await _store.RemoveByTagAsync(s_scope, bad, Ct),
        };

        await Assert.ThrowsAsync<ArgumentException>(call);

        Assert.Equal(0, _database.CallsOf(SampleOperation.WriteRecord));
        Assert.Equal(0, _database.CallsOf(SampleOperation.WriteState));
    }

    [Theory]
    [InlineData(Invalidation.Scope, false)]
    [InlineData(Invalidation.Tag, false)]
    [InlineData(Invalidation.Entry, false)]
    [InlineData(Invalidation.Tenant, false)]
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

    // The removal that overflows the marks must keep its own mark: the late write is newer than the floor that the others are folded into.
    [Fact]
    public async Task MarkTrimmingKeepsTheNewestMarks()
    {
        const int maxMarks = 128;
        for (int i = 0; i < maxMarks; i++)
        {
            await _store.RemoveByTagAsync(s_scope, UnrelatedTag + i, Ct);
        }

        SamplePause pause = _database.Pause(SampleOperation.WriteRecord);
        Task<StoreResult> late = TryPut(Question, "late", maxMarks, Tag);
        await Reached(pause);
        await _store.RemoveByTagAsync(s_scope, Tag, Ct);
        pause.Release();

        Assert.True((await late).IsStored);
        await AssertMisses(Question);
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

        int listings = _database.CallsOf(SampleOperation.ListRecords);

        Assert.Equal(live.Id, (await _store.FindSimilarAsync(s_scope, Axis(), cancellationToken: Ct)).Entry?.Id);

        // The default search reads the whole scope, so it must do that once however many records are hidden.
        Assert.Equal(1, _database.CallsOf(SampleOperation.ListRecords) - listings);
        Assert.Equal(live.Id, Assert.Single(await _store.FindCandidatesAsync(s_scope, Axis(), 3, cancellationToken: Ct)).Entry?.Id);
    }

    [Fact]
    public async Task ACountAboveTheFirstSearchIsAskedForBeforeMoreThanThat()
    {
        var limited = new LimitedStore(_database, s_context);
        for (int i = 0; i < 70; i++)
        {
            await Put(Question + i, "live");
        }

        Assert.Equal(65, (await limited.FindCandidatesAsync(s_scope, Axis(), 65, cancellationToken: Ct)).Count);

        Assert.Equal([64, 65], limited.Limits);
    }

    // The lookup begins before the invalidation, and finds a targeted write that landed only after it.
    [Theory]
    [InlineData(Invalidation.Scope)]
    [InlineData(Invalidation.Tag)]
    [InlineData(Invalidation.Tenant)]
    public async Task ASemanticLookupJudgesALateWriteByTheStateAfterIt(Invalidation kind)
    {
        CacheEntry nearest = await Put(Question, "nearest", tag: Tag);
        SamplePause write = _database.Pause(SampleOperation.WriteRecord);
        Task<CacheEntry> late = Put(Other, "late", Near(), Tag).AsTask();
        await Reached(write);
        SamplePause search = _database.Pause(SampleOperation.ListRecords);
        Task<CacheLookupResult> lookup = _store.FindSimilarAsync(s_scope, Axis(), cancellationToken: Ct).AsTask();
        await Reached(search);

        await Invalidate(kind, nearest.Id);
        write.Release();
        await late;
        search.Release();

        Assert.False((await lookup).IsHit);
    }

    // Both score within rounding of 1 and are reported as 1, but only one is the nearest.
    [Fact]
    public async Task TheNearestOfTwoAlmostIdenticalEntriesIsFound()
    {
        await Put(Other, "almost", [1f, 0.003f, 0f, 0f]);
        CacheEntry same = await Put(Question, "same");

        CacheLookupResult found = await _store.FindSimilarAsync(s_scope, Axis(), cancellationToken: Ct);

        Assert.Equal(same.Id, found.Entry?.Id);
        Assert.Equal(1f, found.Similarity);
    }

    // Marks are stored, so every version of the library, on every kind of machine, must give a tag the same name.
    [Fact]
    public async Task TheNameOfATagMarkIsFixed()
    {
        await _store.RemoveByTagAsync(s_scope, Tag, Ct);

        StoreScopeState? state = await _database.ReadStateAsync(s_context.CacheName, s_scope.Fingerprint, Ct);

        // SHA-256 of "refunds" in UTF-16, little-endian.
        Assert.Contains("t:b8999de962cefdc2e022cc8f4efb869f3f72d042b3c128a4da1a9189e8d9a8e6", state?.Data, StringComparison.Ordinal);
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

    [Fact]
    public async Task RemovingATenantAlsoDeletesARecordWithoutAnOwner()
    {
        var other = new CacheScope
        {
            TenantId = "other",
            AuthorizationScope = s_scope.AuthorizationScope,
            KnowledgeRevision = s_scope.KnowledgeRevision,
            RequestContext = s_scope.RequestContext,
            EmbeddingModel = s_scope.EmbeddingModel,
            EmbeddingDimensions = s_scope.EmbeddingDimensions,
        };
        await new OwnerlessStore(_database, s_context).StoreAsync(other, Question, new CachedResponse("whose"), Axis(), cancellationToken: Ct);
        await _store.StoreAsync(other, Other, new CachedResponse("theirs"), Axis(), cancellationToken: Ct);
        Assert.Equal("whose", (await _store.FindExactAsync(other, Question, Ct)).Entry?.Response.Text);

        Assert.Equal(1, await _store.RemoveTenantAsync(s_scope.TenantId, Ct));

        Assert.False((await _store.FindExactAsync(other, Question, Ct)).IsHit);
        Assert.True((await _store.FindExactAsync(other, Other, Ct)).IsHit);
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
        Invalidation.Tenant => await _store.RemoveTenantAsync(s_scope.TenantId, Ct),
        _ => await _store.RemoveAsync(s_scope, entryId, Ct) ? 1 : 0,
    };

    private async Task<string?> ExactAnswer(string question) => (await _store.FindExactAsync(s_scope, question, Ct)).Entry?.Response.Text;

    private async Task AssertMisses(string question)
    {
        Assert.Null(await ExactAnswer(question));
        Assert.False((await _store.FindSimilarAsync(s_scope, Axis(), cancellationToken: Ct)).IsHit);
        Assert.Empty(await _store.FindCandidatesAsync(s_scope, Axis(), 3, cancellationToken: Ct));
    }

    // Writes records as a version of the provider did that kept no tenant.
    private sealed class OwnerlessStore(SampleDatabase database, StoreCreationContext context) : SampleStore(database, context)
    {
        protected override bool KeepsTenants => false;
    }

    // Returns no more records than the search asks for, as a database that ranks them does.
    private sealed class LimitedStore(SampleDatabase database, StoreCreationContext context) : SampleStore(database, context)
    {
        public List<int> Limits { get; } = [];

        protected override async ValueTask<IReadOnlyList<StoreRecord>> SearchRecordsAsync(
            string scope, ReadOnlyMemory<float> embedding, long minScopeVersion, long now, int limit, CancellationToken cancellationToken)
        {
            Limits.Add(limit);
            return [.. (await base.SearchRecordsAsync(scope, embedding, minScopeVersion, now, limit, cancellationToken)).Take(limit)];
        }
    }

    // Applies the first write, lets the test act, and then reports that a newer record was there.
    private sealed class AmbiguousStore(SampleDatabase database, StoreCreationContext context) : SampleStore(database, context)
    {
        public Func<Task>? BeforeReply { get; set; }

        protected override async ValueTask<StoreWriteOutcome> WriteRecordAsync(StoreRecord record, CancellationToken cancellationToken)
        {
            StoreWriteOutcome outcome = await base.WriteRecordAsync(record, cancellationToken);
            if (BeforeReply is not { } act)
            {
                return outcome;
            }

            BeforeReply = null;
            await act();
            return StoreWriteOutcome.Superseded;
        }
    }
}
