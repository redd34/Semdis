using Semdis.Abstractions.Stores;

namespace Semdis.Testing.SampleProvider;

/// <summary>
/// The database behind <see cref="SampleStore"/>: scope states and records in memory, where each method is one atomic operation and
/// one lock stands in for the database's own guarantees. Stores given the same instance and cache name share their data. A test can
/// pause or fail any call, so that a race or a crash happens at exactly the chosen point.
/// </summary>
public class SampleDatabase
{
    private readonly Lock _transaction = new();
    private readonly Dictionary<(string Cache, string Scope), StoreScopeState> _states = [];
    private readonly Dictionary<(string Cache, string Scope, string Key), StoreRecord> _records = [];
    private readonly List<Hook> _hooks = [];
    private readonly Dictionary<SampleOperation, int> _calls = [];
    private Func<Task>? _beforeLostReply;
    private bool _loseStateReply;

    /// <summary>Gets or sets what every call awaits in place of the network, so that a test can choose the order of calls.</summary>
    public Func<SampleOperation, Task>? Schedule { get; set; }

    /// <summary>Holds one call of an operation before it reaches the data, until the returned pause is released.</summary>
    /// <param name="operation">The operation.</param>
    /// <param name="skip">How many calls of the operation go through first.</param>
    /// <returns>The pause.</returns>
    public SamplePause Pause(SampleOperation operation, int skip = 0)
    {
        var pause = new SamplePause();
        AddHook(new Hook(operation, pause.HoldAsync) { Skip = skip });
        return pause;
    }

    /// <summary>Makes one call of an operation throw <see cref="IOException"/> before it reaches the data, as a lost connection would.</summary>
    /// <param name="operation">The operation.</param>
    /// <param name="skip">How many calls of the operation go through first.</param>
    public void Fail(SampleOperation operation, int skip = 0)
        => AddHook(new Hook(operation, () => Task.FromException(new IOException("The sample database was told to fail this call."))) { Skip = skip });

    /// <summary>Applies the next successful state write but reports that it did not happen, as when the reply is lost.</summary>
    /// <param name="beforeReply">What happens between the write and the reply, or <see langword="null"/>.</param>
    public void LoseNextStateReply(Func<Task>? beforeReply = null)
    {
        lock (_transaction)
        {
            (_loseStateReply, _beforeLostReply) = (true, beforeReply);
        }
    }

    /// <summary>Gets how many calls of an operation the database has received.</summary>
    /// <param name="operation">The operation.</param>
    /// <returns>The number of calls.</returns>
    public int CallsOf(SampleOperation operation)
    {
        lock (_transaction)
        {
            return _calls.GetValueOrDefault(operation);
        }
    }

    /// <summary>Checks the schema, of which there is none.</summary>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task.</returns>
    public ValueTask InitializeAsync(CancellationToken cancellationToken) => RoundTripAsync(SampleOperation.Initialize, cancellationToken);

    /// <summary>Reads the state of a scope.</summary>
    /// <param name="cache">The cache name.</param>
    /// <param name="scope">The scope.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The state, or <see langword="null"/> when none was written.</returns>
    public async ValueTask<StoreScopeState?> ReadStateAsync(string cache, string scope, CancellationToken cancellationToken)
    {
        await RoundTripAsync(SampleOperation.ReadState, cancellationToken).ConfigureAwait(false);
        lock (_transaction)
        {
            return _states.GetValueOrDefault((cache, scope));
        }
    }

    /// <summary>Writes the state of a scope if the stored version is one less than the new one.</summary>
    /// <param name="cache">The cache name.</param>
    /// <param name="scope">The scope.</param>
    /// <param name="state">The new state.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns><see langword="true"/> when written and the reply arrived.</returns>
    public async ValueTask<bool> TryWriteStateAsync(string cache, string scope, StoreScopeState state, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(state);
        await RoundTripAsync(SampleOperation.WriteState, cancellationToken).ConfigureAwait(false);
        bool lost;
        Func<Task>? beforeReply;
        lock (_transaction)
        {
            if ((_states.GetValueOrDefault((cache, scope))?.Version ?? 0) != state.Version - 1)
            {
                return false;
            }

            _states[(cache, scope)] = state;
            (lost, beforeReply) = (_loseStateReply, _beforeLostReply);
            (_loseStateReply, _beforeLostReply) = (false, null);
        }

        if (beforeReply is not null)
        {
            await beforeReply().ConfigureAwait(false);
        }

        return !lost;
    }

    /// <summary>Reads one record.</summary>
    /// <param name="cache">The cache name.</param>
    /// <param name="scope">The scope.</param>
    /// <param name="key">The key.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The record, or <see langword="null"/>.</returns>
    public async ValueTask<StoreRecord?> ReadRecordAsync(string cache, string scope, string key, CancellationToken cancellationToken)
    {
        await RoundTripAsync(SampleOperation.ReadRecord, cancellationToken).ConfigureAwait(false);
        lock (_transaction)
        {
            return _records.GetValueOrDefault((cache, scope, key));
        }
    }

    /// <summary>Upserts a record unless the stored one was written under a newer scope version.</summary>
    /// <param name="cache">The cache name.</param>
    /// <param name="record">The record.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>What happened.</returns>
    public async ValueTask<StoreWriteOutcome> WriteRecordAsync(string cache, StoreRecord record, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        await RoundTripAsync(SampleOperation.WriteRecord, cancellationToken).ConfigureAwait(false);
        lock (_transaction)
        {
            bool exists = _records.TryGetValue((cache, record.Scope, record.Key), out StoreRecord? stored);
            if (exists && stored!.ScopeVersion > record.ScopeVersion)
            {
                return StoreWriteOutcome.Superseded;
            }

            // The database keeps its own copy of the vector, as a column would.
            _records[(cache, record.Scope, record.Key)] = record with { Embedding = record.Embedding.ToArray() };
            return exists ? StoreWriteOutcome.Replaced : StoreWriteOutcome.Inserted;
        }
    }

    /// <summary>Deletes each record only if the stored one still has the same entry id.</summary>
    /// <param name="cache">The cache name.</param>
    /// <param name="records">The records.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task.</returns>
    public async ValueTask DeleteRecordsAsync(string cache, IReadOnlyList<StoreRecord> records, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(records);
        await RoundTripAsync(SampleOperation.DeleteRecords, cancellationToken).ConfigureAwait(false);
        lock (_transaction)
        {
            foreach (StoreRecord record in records)
            {
                if (_records.TryGetValue((cache, record.Scope, record.Key), out StoreRecord? stored) && stored.EntryId == record.EntryId)
                {
                    _records.Remove((cache, record.Scope, record.Key));
                }
            }
        }
    }

    /// <summary>Reads the records of one scope, or of the whole cache.</summary>
    /// <param name="cache">The cache name.</param>
    /// <param name="scope">The scope, or <see langword="null"/> for every scope.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A copy of the records.</returns>
    public async ValueTask<IReadOnlyList<StoreRecord>> ListRecordsAsync(string cache, string? scope, CancellationToken cancellationToken)
    {
        await RoundTripAsync(SampleOperation.ListRecords, cancellationToken).ConfigureAwait(false);
        lock (_transaction)
        {
            return [.. _records.Where(row => row.Key.Cache == cache && (scope is null || row.Key.Scope == scope)).Select(row => row.Value)];
        }
    }

    private void AddHook(Hook hook)
    {
        lock (_transaction)
        {
            _hooks.Add(hook);
        }
    }

    // Stands in for the network: the call completes asynchronously, a test can hold or fail it, and a cancelled token stops it before it reaches the data.
    private async ValueTask RoundTripAsync(SampleOperation operation, CancellationToken cancellationToken)
    {
        if (Schedule is { } schedule)
        {
            await schedule(operation).ConfigureAwait(false);
        }
        else
        {
            await Task.Yield();
        }

        Hook? due = null;
        lock (_transaction)
        {
            _calls[operation] = _calls.GetValueOrDefault(operation) + 1;
            int index = _hooks.FindIndex(hook => hook.Operation == operation);
            if (index >= 0 && _hooks[index].Skip-- == 0)
            {
                due = _hooks[index];
                _hooks.RemoveAt(index);
            }
        }

        if (due is not null)
        {
            await due.Run().ConfigureAwait(false);
        }

        cancellationToken.ThrowIfCancellationRequested();
    }

    private sealed record Hook(SampleOperation Operation, Func<Task> Run)
    {
        public int Skip { get; set; }
    }
}
