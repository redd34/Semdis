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

        // Removed for every reader from here on, so the call reports it whatever happens to the delete: a record left behind is
        // hidden until Compact deletes it. The delete names the entry id, so a record written since stays.
        try
        {
            await DeleteRecordsAsync([commit.Target!], cancellationToken).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Failed or cancelled. Reporting that would make the caller's retry answer that there was no such entry.
            return true;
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
                await CollectAsync(garbage, record, cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (!(await LedgerOfAsync(record.Scope).ConfigureAwait(false)).Shows(record)
                || (KeepsTenants && record.Tenant is not null && !ShowsTenant(await LedgerOfAsync(record.Tenant).ConfigureAwait(false), record)))
            {
                await CollectAsync(garbage, record, cancellationToken).ConfigureAwait(false);
            }
        }

        if (garbage.Count > 0)
        {
            await DeleteRecordsAsync(garbage, cancellationToken).ConfigureAwait(false);
        }

        return expired;

        // A state read once is enough: what it hides stays hidden, because floor and marks only rise. The fingerprints of scopes and
        // tenants are never equal, so one dictionary holds both.
        async ValueTask<Ledger> LedgerOfAsync(string fingerprint)
        {
            if (!ledgers.TryGetValue(fingerprint, out Ledger? ledger))
            {
                ledger = Ledger.Read(await ReadStateAsync(fingerprint, cancellationToken).ConfigureAwait(false));
                ledgers.Add(fingerprint, ledger);
            }

            return ledger;
        }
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

            long current = state?.Version ?? 0;
            StoreRecord? target = null;
            if (entryId is { } id)
            {
                target = await FindByIdAsync(scope, id, cancellationToken).ConfigureAwait(false);
                if (target is null || !ledger.Shows(target))
                {
                    // A write of this call that the state no longer remembers may be what removed it: then "not there" is unknown.
                    return tried.Values.Any(earlier => current - earlier.Version >= AbstractionsConstants.Store.RecentWrites)
                        ? throw new InvalidOperationException(AbstractionsConstants.Messages.InvalidationNotCommitted)
                        : null;
                }
            }

            long version = current + 1;
            string write = Guid.NewGuid().ToString(AbstractionsConstants.Store.WriteIdFormat);
            var commit = new Commit(version, target, ledger);
            var next = new StoreScopeState(version, ledger.Invalidate(version, write, tag, target?.Key).Write());
            if (await TryWriteStateAsync(scope, next, cancellationToken).ConfigureAwait(false))
            {
                return commit;
            }

            tried.Add(write, commit);
            await SpreadOutAsync(attempt, cancellationToken).ConfigureAwait(false);
        }

        throw new InvalidOperationException(AbstractionsConstants.Messages.InvalidationNotCommitted);
    }

    // Every round of compare-and-swap has one winner, so after a few lost rounds many writers of one state wait a random time,
    // longer each round, or some would run out of attempts. The time is real time, not the injected clock of expiry.
    private static Task SpreadOutAsync(int attempt, CancellationToken cancellationToken)
    {
        int lost = attempt - AbstractionsConstants.Store.ImmediateInvalidationAttempts;
        return lost < 0
            ? Task.CompletedTask
            : Task.Delay(Random.Shared.Next(Math.Min(1 << Math.Min(lost, AbstractionsConstants.Store.MaxDelayDoublings), AbstractionsConstants.Store.MaxInvalidationDelayMilliseconds) + 1), cancellationToken);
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
                removed += commit.Previous.Shows(record) ? 1 : 0;
                await CollectAsync(targeted, record, cancellationToken).ConfigureAwait(false);
            }
        }

        if (targeted.Count > 0)
        {
            await DeleteRecordsAsync(targeted, cancellationToken).ConfigureAwait(false);
        }

        return removed;
    }

    // Adds a record to the batch to delete, and deletes a full batch while the listing goes on, so that a large cache is never held in
    // memory and a cleanup that is interrupted has still done part of its work.
    private async ValueTask CollectAsync(List<StoreRecord> batch, StoreRecord record, CancellationToken cancellationToken)
    {
        batch.Add(record);
        if (batch.Count == AbstractionsConstants.Store.DeleteBatch)
        {
            await DeleteRecordsAsync([.. batch], cancellationToken).ConfigureAwait(false);
            batch.Clear();
        }
    }

    // A committed state write: its version, the record it removed by id, and the ledger before it.
    private sealed record Commit(long Version, StoreRecord? Target, Ledger Previous);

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

            RequireKnownFormat(root);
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

        // The version of a state that this version of the library knows how to read; 0 without a state.
        public static long VersionOf(StoreScopeState? state)
        {
            if (state is null)
            {
                return 0;
            }

            using JsonDocument document = JsonDocument.Parse(state.Data);
            RequireKnownFormat(document.RootElement);
            return state.Version;
        }

        public string Write()
        {
            var buffer = new ArrayBufferWriter<byte>();
            using (var json = new Utf8JsonWriter(buffer))
            {
                json.WriteStartObject();
                json.WriteNumber(AbstractionsConstants.Store.FormatProperty, AbstractionsConstants.Store.StateFormat);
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

        // A state of another format can hide answers in ways that are not known here, so it is refused, never read in part.
        private static void RequireKnownFormat(JsonElement root)
        {
            if (!root.TryGetProperty(AbstractionsConstants.Store.FormatProperty, out JsonElement format) || format.GetInt32() != AbstractionsConstants.Store.StateFormat)
            {
                throw new InvalidOperationException(AbstractionsConstants.Messages.UnknownStateFormat);
            }
        }

        private static string KeyMark(string key) => AbstractionsConstants.Store.KeyMarkPrefix + key;

        private static string TagMark(string tag) => AbstractionsConstants.Store.TagMarkPrefix + Hash(tag);

        private long MarkOf(string name) => Marks.GetValueOrDefault(name);
    }
}
