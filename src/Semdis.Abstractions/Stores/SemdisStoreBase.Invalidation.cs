using System.Buffers;
using System.Text;
using System.Text.Json;
using Semdis.Abstractions.Constants;
using Semdis.Abstractions.Scoping;

namespace Semdis.Abstractions.Stores;

public abstract partial class SemdisStoreBase
{
    /// <inheritdoc/>
    public async ValueTask<bool> RemoveAsync(CacheScope scope, Guid entryId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(scope);
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        if (await CommitAsync(scope.Fingerprint, tag: null, entryId, cancellationToken).ConfigureAwait(false) is not { } commit)
        {
            return false;
        }

        // Removed for every reader from here on. A record written since under the new version stays.
        StoreRecord? record = await ReadRecordAsync(scope.Fingerprint, commit.Key!, cancellationToken).ConfigureAwait(false);
        if (record is not null && record.ScopeVersion < commit.Version)
        {
            await DeleteRecordsAsync([record], cancellationToken).ConfigureAwait(false);
        }

        return true;
    }

    /// <inheritdoc/>
    public async ValueTask<int> RemoveScopeAsync(CacheScope scope, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(scope);
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        Commit? commit = await CommitAsync(scope.Fingerprint, tag: null, entryId: null, cancellationToken).ConfigureAwait(false);
        return await SweepAsync(scope.Fingerprint, commit!, tag: null, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async ValueTask<int> RemoveByTagAsync(CacheScope scope, string tag, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentException.ThrowIfNullOrEmpty(tag);
        RequireWellFormed(tag, nameof(tag));
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);

        // The version moves even when nothing matches: a late write may still carry the tag.
        Commit? commit = await CommitAsync(scope.Fingerprint, tag, entryId: null, cancellationToken).ConfigureAwait(false);
        return await SweepAsync(scope.Fingerprint, commit!, tag, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async ValueTask<int> CompactAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        long now = Now();
        int expired = 0;
        var ledgers = new Dictionary<string, Ledger>(StringComparer.Ordinal);
        var garbage = new List<StoreRecord>();
        await foreach (StoreRecord record in ListRecordsAsync(scope: null, withContent: false, cancellationToken).ConfigureAwait(false))
        {
            if (record.ExpiresAt <= now)
            {
                expired++;
                garbage.Add(record);
                continue;
            }

            // A state read once is enough: what it hides stays hidden, because floor and marks only rise.
            if (!ledgers.TryGetValue(record.Scope, out Ledger? ledger))
            {
                ledger = Ledger.Read(await ReadStateAsync(record.Scope, cancellationToken).ConfigureAwait(false));
                ledgers.Add(record.Scope, ledger);
            }

            if (!ledger.Shows(record))
            {
                garbage.Add(record);
            }
        }

        await DeleteInBatchesAsync(garbage, cancellationToken).ConfigureAwait(false);
        return expired;
    }

    // Writes the new state of an invalidation: of one tag, of one entry, or of the whole scope when both are null. Returns null,
    // with nothing changed, when the entry to remove is not there.
    private async ValueTask<Commit?> CommitAsync(string scope, string? tag, Guid? entryId, CancellationToken cancellationToken)
    {
        var tried = new Dictionary<string, Commit>(StringComparer.Ordinal);

        // One more read than there are writes, so that the last write is checked too.
        for (int attempt = 0; attempt <= AbstractionsConstants.Store.MaxInvalidationAttempts; attempt++)
        {
            StoreScopeState? state = await ReadStateAsync(scope, cancellationToken).ConfigureAwait(false);
            Ledger ledger = Ledger.Read(state);
            foreach (string applied in ledger.Writes)
            {
                // An earlier write of this call was applied, although its reply was lost or overtaken.
                if (tried.TryGetValue(applied, out Commit? earlier))
                {
                    return earlier;
                }
            }

            if (attempt == AbstractionsConstants.Store.MaxInvalidationAttempts)
            {
                break;
            }

            string? key = null;
            if (entryId is { } id)
            {
                StoreRecord? target = await FindByIdAsync(scope, id, cancellationToken).ConfigureAwait(false);
                if (target is null || !ledger.Shows(target))
                {
                    return null;
                }

                key = target.Key;
            }

            long version = (state?.Version ?? 0) + 1;
            string write = Guid.NewGuid().ToString(AbstractionsConstants.Store.WriteIdFormat);
            var commit = new Commit(version, key, ledger);
            var next = new StoreScopeState(version, ledger.Invalidate(version, write, tag, key).Write());
            if (await TryWriteStateAsync(scope, next, cancellationToken).ConfigureAwait(false))
            {
                return commit;
            }

            tried.Add(write, commit);
        }

        throw new InvalidOperationException(AbstractionsConstants.Messages.InvalidationNotCommitted);
    }

    private async ValueTask<StoreRecord?> FindByIdAsync(string scope, Guid entryId, CancellationToken cancellationToken)
    {
        await foreach (StoreRecord record in ListRecordsAsync(scope, withContent: false, cancellationToken).ConfigureAwait(false))
        {
            if (record.EntryId == entryId)
            {
                return record;
            }
        }

        return null;
    }

    // Deletes what a committed invalidation hid. Counts what could be read before it.
    private async ValueTask<int> SweepAsync(string scope, Commit commit, string? tag, CancellationToken cancellationToken)
    {
        int removed = 0;
        var targeted = new List<StoreRecord>();
        await foreach (StoreRecord record in ListRecordsAsync(scope, withContent: false, cancellationToken).ConfigureAwait(false))
        {
            if (record.ScopeVersion < commit.Version && (tag is null || record.Tags.Contains(tag, StringComparer.Ordinal)))
            {
                targeted.Add(record);
                removed += commit.Previous.Shows(record) ? 1 : 0;
            }
        }

        await DeleteInBatchesAsync(targeted, cancellationToken).ConfigureAwait(false);
        return removed;
    }

    private async ValueTask DeleteInBatchesAsync(List<StoreRecord> records, CancellationToken cancellationToken)
    {
        foreach (StoreRecord[] batch in records.Chunk(AbstractionsConstants.Store.DeleteBatch))
        {
            await DeleteRecordsAsync(batch, cancellationToken).ConfigureAwait(false);
        }
    }

    // A committed state write: its version, the key it removed, and the ledger before it.
    private sealed record Commit(long Version, string? Key, Ledger Previous);

    // What a scope state says is invalidated. Every record written under a version below the floor is, and so is every record
    // written under a version below the mark of its key or of one of its tags. Floor and marks only rise, because a state is only
    // ever replaced by one made from it.
    private sealed record Ledger(long Floor, IReadOnlyDictionary<string, long> Marks, IReadOnlyList<string> Writes)
    {
        public static Ledger Read(StoreScopeState? state)
        {
            var marks = new Dictionary<string, long>(StringComparer.Ordinal);
            var writes = new List<string>();
            if (state is null)
            {
                return new Ledger(0, marks, writes);
            }

            using JsonDocument document = JsonDocument.Parse(state.Data);
            JsonElement root = document.RootElement;
            foreach (JsonProperty mark in root.GetProperty(AbstractionsConstants.Store.MarksProperty).EnumerateObject())
            {
                marks.Add(mark.Name, mark.Value.GetInt64());
            }

            foreach (JsonElement write in root.GetProperty(AbstractionsConstants.Store.WritesProperty).EnumerateArray())
            {
                writes.Add(write.GetString()!);
            }

            return new Ledger(root.GetProperty(AbstractionsConstants.Store.FloorProperty).GetInt64(), marks, writes);
        }

        public string Write()
        {
            var buffer = new ArrayBufferWriter<byte>();
            using (var json = new Utf8JsonWriter(buffer))
            {
                json.WriteStartObject();
                json.WriteNumber(AbstractionsConstants.Store.FloorProperty, Floor);
                json.WriteStartObject(AbstractionsConstants.Store.MarksProperty);
                foreach ((string name, long version) in Marks)
                {
                    json.WriteNumber(name, version);
                }

                json.WriteEndObject();
                json.WriteStartArray(AbstractionsConstants.Store.WritesProperty);
                foreach (string write in Writes)
                {
                    json.WriteStringValue(write);
                }

                json.WriteEndArray();
                json.WriteEndObject();
            }

            return Encoding.UTF8.GetString(buffer.WrittenSpan);
        }

        public bool Shows(StoreRecord record) =>
            record.ScopeVersion >= Floor
            && (Marks.Count == 0
                || (record.ScopeVersion >= MarkOf(KeyMark(record.Key))
                    && record.Tags.All(tag => record.ScopeVersion >= MarkOf(TagMark(tag)))));

        public Ledger Invalidate(long version, string write, string? tag, string? key)
        {
            string[] writes = [.. Writes.Append(write).TakeLast(AbstractionsConstants.Store.RecentWrites)];
            if (tag is null && key is null)
            {
                return new Ledger(version, new Dictionary<string, long>(StringComparer.Ordinal), writes);
            }

            var marks = new Dictionary<string, long>(Marks, StringComparer.Ordinal)
            {
                [tag is null ? KeyMark(key!) : TagMark(tag)] = version,
            };
            if (marks.Count <= AbstractionsConstants.Store.MaxMarks)
            {
                return new Ledger(Floor, marks, writes);
            }

            // Too many marks: keep the newest and raise the floor over the rest. That can only hide more.
            KeyValuePair<string, long>[] newestFirst = [.. marks.OrderByDescending(mark => mark.Value)];
            return new Ledger(
                Math.Max(Floor, newestFirst[AbstractionsConstants.Store.KeptMarks].Value),
                newestFirst.Take(AbstractionsConstants.Store.KeptMarks).ToDictionary(StringComparer.Ordinal),
                writes);
        }

        private static string KeyMark(string key) => AbstractionsConstants.Store.KeyMarkPrefix + key;

        private static string TagMark(string tag) => AbstractionsConstants.Store.TagMarkPrefix + Hash(tag);

        private long MarkOf(string name) => Marks.GetValueOrDefault(name);
    }
}
