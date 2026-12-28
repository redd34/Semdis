using System.Globalization;
using System.Runtime.CompilerServices;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Scoping;
using Semdis.Abstractions.Stores;
using Semdis.Testing.Constants;

namespace Semdis.Testing.Conformance;

// The rules of a SemdisStoreBase provider's own operations. A race or an interrupted removal is where breaking them does harm, and
// calls through ISemdisStore hit those only by chance, so these tests call the protected members. They skip for any other store.
public abstract partial class SemdisStoreConformanceTests
{
    /// <summary>
    /// A record write replaces the record of its scope and key unless that one has a greater scope version: then it reports
    /// <see cref="StoreWriteOutcome.Superseded"/> and changes nothing. Every member is returned as it was written. Runs only for a
    /// <see cref="SemdisStoreBase"/> store.
    /// </summary>
    [Fact]
    public async Task RecordWritesNeverReplaceANewerVersion()
    {
        SemdisStoreBase store = await OpenStoreBaseAsync();
        StoreRecord old = NewRecord(ScopeFor().Fingerprint, key: 1, version: 1);
        StoreRecord newer = old with { EntryId = Guid.CreateVersion7(), ScopeVersion = 2, Response = SemdisTestingConstants.Texts.SecondAnswer };

        Assert.Equal(StoreWriteOutcome.Inserted, await WriteRecordAsync(store, old, Token));
        Assert.Equal(StoreWriteOutcome.Replaced, await WriteRecordAsync(store, newer, Token));
        Assert.Equal(StoreWriteOutcome.Superseded, await WriteRecordAsync(store, old with { EntryId = Guid.CreateVersion7() }, Token));
        AssertSame(newer, await ReadRecordAsync(store, old.Scope, old.Key, Token));

        StoreRecord sameVersion = newer with { EntryId = Guid.CreateVersion7(), Tags = [], Embedding = VectorAt(SemdisTestingConstants.Cosines.Close) };
        Assert.Equal(StoreWriteOutcome.Replaced, await WriteRecordAsync(store, sameVersion, Token));
        AssertSame(sameVersion, await ReadRecordAsync(store, old.Scope, old.Key, Token));
    }

    /// <summary>
    /// A state is written only when its version is one more than the stored one, where no state counts as 0, and its text is returned
    /// unchanged. Runs only for a <see cref="SemdisStoreBase"/> store.
    /// </summary>
    [Fact]
    public async Task StateWritesNeedTheNextVersion()
    {
        SemdisStoreBase store = await OpenStoreBaseAsync();
        string scope = ScopeFor().Fingerprint;
        var first = new StoreScopeState(1, SemdisTestingConstants.Records.StateData);
        var second = new StoreScopeState(2, SemdisTestingConstants.Records.NextStateData);
        Task<bool> Write(long version) => TryWriteStateAsync(store, scope, new StoreScopeState(version, SemdisTestingConstants.Records.RefusedStateData), Token).AsTask();

        Assert.Null(await ReadStateAsync(store, scope, Token));
        Assert.False(await Write(second.Version));
        Assert.True(await TryWriteStateAsync(store, scope, first, Token));
        Assert.Equal(first, await ReadStateAsync(store, scope, Token));
        Assert.False(await Write(first.Version));
        Assert.False(await Write(second.Version + 1));
        Assert.True(await TryWriteStateAsync(store, scope, second, Token));
        Assert.False(await Write(second.Version));
        Assert.Equal(second, await ReadStateAsync(store, scope, Token));
    }

    /// <summary>
    /// One delete call takes records of several scopes and deletes each only if the stored one still has its entry id. Runs only for
    /// a <see cref="SemdisStoreBase"/> store.
    /// </summary>
    [Fact]
    public async Task DeletesNeedTheSameEntryId()
    {
        SemdisStoreBase store = await OpenStoreBaseAsync();
        StoreRecord first = NewRecord(ScopeFor().Fingerprint, key: 1, version: 1);
        StoreRecord replaced = NewRecord(ScopeFor(SemdisTestingConstants.Scopes.TenantB).Fingerprint, key: 1, version: 1);
        StoreRecord last = NewRecord(ScopeFor(SemdisTestingConstants.Scopes.UnknownTenant).Fingerprint, key: 2, version: 1);
        foreach (StoreRecord record in new[] { first, replaced, last })
        {
            await WriteRecordAsync(store, record, Token);
        }

        // As the base may pass them: nothing but the scope, the key and the entry id. One names an older entry, one no entry at all.
        static StoreRecord Named(StoreRecord record) => record with { ScopeVersion = 0, Question = string.Empty, Response = string.Empty, Tags = [], Embedding = default, ExpiresAt = 0 };
        await DeleteRecordsAsync(
            store,
            [Named(first), Named(replaced) with { EntryId = Guid.CreateVersion7() }, Named(last), Named(NewRecord(first.Scope, key: 3, version: 1))],
            Token);

        Assert.Null(await ReadRecordAsync(store, first.Scope, first.Key, Token));
        Assert.Null(await ReadRecordAsync(store, last.Scope, last.Key, Token));
        AssertSame(replaced, await ReadRecordAsync(store, replaced.Scope, replaced.Key, Token));
    }

    /// <summary>
    /// A search returns every record of the scope that is new enough and not expired, when the limit allows them all, nearest first,
    /// and the nearest one when the limit is 1. Runs only for a <see cref="SemdisStoreBase"/> store.
    /// </summary>
    [Fact]
    public async Task SearchReturnsTheNearestQualifyingRecords()
    {
        const long now = SemdisTestingConstants.Records.Now;
        SemdisStoreBase store = await OpenStoreBaseAsync();
        string scope = ScopeFor().Fingerprint;
        StoreRecord far = NewRecord(scope, key: 1, version: 2, SemdisTestingConstants.Cosines.Far);
        StoreRecord tooOld = NewRecord(scope, key: 2, version: 1);
        StoreRecord nearest = NewRecord(scope, key: 3, version: 2, SemdisTestingConstants.Cosines.Closest);
        StoreRecord expired = NewRecord(scope, key: 4, version: 2) with { ExpiresAt = now };
        StoreRecord middle = NewRecord(scope, key: 5, version: 3, SemdisTestingConstants.Cosines.Close) with { ExpiresAt = now + 1 };
        foreach (StoreRecord record in new[] { far, tooOld, nearest, expired, middle })
        {
            await WriteRecordAsync(store, record, Token);
        }

        IReadOnlyList<StoreRecord> all = await SearchRecordsAsync(store, scope, Axis(), minScopeVersion: 2, now, limit: 8, Token);
        IReadOnlyList<StoreRecord> top = await SearchRecordsAsync(store, scope, Axis(), minScopeVersion: 2, now, limit: 1, Token);

        Assert.Equal([nearest.EntryId, middle.EntryId, far.EntryId], all.Select(record => record.EntryId));
        AssertSame(nearest, all[0]);
        Assert.NotEmpty(top);
        Assert.Equal(nearest.EntryId, top[0].EntryId);
    }

    private StoreRecord NewRecord(string scope, int key, long version, float cosine = 1f) => new(
        scope,
        key.ToString(SemdisTestingConstants.Records.KeyFormat, CultureInfo.InvariantCulture),
        Guid.CreateVersion7(),
        version,
        SemdisTestingConstants.Texts.Question,
        SemdisTestingConstants.Texts.Answer,
        [SemdisTestingConstants.Texts.TagRefunds, SemdisTestingConstants.Texts.TagShipping],
        VectorAt(cosine),
        StoreRecord.NeverExpires)
    {
        // Only a store that can remove a tenant has to keep these.
        Tenant = KeepsTenants ? CacheScope.FingerprintOfTenant(SemdisTestingConstants.Scopes.TenantA) : null,
        Details = KeepsTenants ? SemdisTestingConstants.Records.Details : null,
    };

    private static void AssertSame(StoreRecord expected, StoreRecord? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(expected.Tags, actual.Tags);
        Assert.Equal(expected.Embedding.ToArray(), actual.Embedding.ToArray());
        Assert.Equal(expected with { Tags = actual.Tags, Embedding = actual.Embedding }, actual);
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = SemdisTestingConstants.Records.ReadState)]
    private static extern ValueTask<StoreScopeState?> ReadStateAsync(SemdisStoreBase store, string scope, CancellationToken cancellationToken);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = SemdisTestingConstants.Records.TryWriteState)]
    private static extern ValueTask<bool> TryWriteStateAsync(SemdisStoreBase store, string scope, StoreScopeState state, CancellationToken cancellationToken);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = SemdisTestingConstants.Records.ReadRecord)]
    private static extern ValueTask<StoreRecord?> ReadRecordAsync(SemdisStoreBase store, string scope, string key, CancellationToken cancellationToken);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = SemdisTestingConstants.Records.WriteRecord)]
    private static extern ValueTask<StoreWriteOutcome> WriteRecordAsync(SemdisStoreBase store, StoreRecord record, CancellationToken cancellationToken);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = SemdisTestingConstants.Records.DeleteRecords)]
    private static extern ValueTask DeleteRecordsAsync(SemdisStoreBase store, IReadOnlyList<StoreRecord> records, CancellationToken cancellationToken);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = SemdisTestingConstants.Records.SearchRecords)]
    private static extern ValueTask<IReadOnlyList<StoreRecord>> SearchRecordsAsync(
        SemdisStoreBase store, string scope, ReadOnlyMemory<float> embedding, long minScopeVersion, long now, int limit, CancellationToken cancellationToken);

    private bool KeepsTenants => Factory.Capabilities.HasFlag(StoreCapabilities.TenantRemoval);

    private async Task<SemdisStoreBase> OpenStoreBaseAsync()
    {
        ISemdisStore store = CreateStore();
        Assert.SkipUnless(store is SemdisStoreBase, SemdisTestingConstants.Skips.NotAStoreBase);

        // A call through the contract first, so that the store has checked and created its schema.
        await store.GetScopeVersionAsync(ScopeFor(), Token);
        return (SemdisStoreBase)store;
    }
}
