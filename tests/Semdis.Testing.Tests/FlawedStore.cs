using System.Collections.Concurrent;
using Semdis.Abstractions.Stores;
using Semdis.Testing.SampleProvider;

namespace Semdis.Testing.Tests;

/// <summary>What a <see cref="FlawedStore"/> does wrong.</summary>
public enum Flaw
{
    /// <summary>A record write replaces a newer record.</summary>
    UnguardedRecordWrite,

    /// <summary>A state write checks the version, then writes in a second step.</summary>
    CheckThenWriteState,

    /// <summary>A delete takes the record of the key, whatever its entry id.</summary>
    DeleteIgnoresEntryId,

    /// <summary>One delete call deletes only in the scope of its first record.</summary>
    DeleteKeepsOtherScopes,

    /// <summary>A search returns one record, whatever the limit.</summary>
    SearchReturnsOne,

    /// <summary>Every cache reads and writes the same data.</summary>
    SharedByEveryCache,
}

/// <summary>Deliberately broken: the reference provider with one rule of a <see cref="SemdisStoreBase"/> provider not kept.</summary>
public class FlawedStore(SampleDatabase database, StoreCreationContext context, Flaw flaw)
    : SampleStore(database, flaw == Flaw.SharedByEveryCache ? context with { CacheName = "shared" } : context)
{
    // Long enough that every writer of one round has checked the version before the first one writes.
    private static readonly TimeSpan s_gap = TimeSpan.FromMilliseconds(20);

    private readonly ConcurrentDictionary<string, StoreScopeState> _states = new();

    protected override async ValueTask<StoreScopeState?> ReadStateAsync(string scope, CancellationToken cancellationToken)
    {
        if (flaw != Flaw.CheckThenWriteState)
        {
            return await base.ReadStateAsync(scope, cancellationToken);
        }

        await Task.Yield();
        return _states.GetValueOrDefault(scope);
    }

    protected override async ValueTask<bool> TryWriteStateAsync(string scope, StoreScopeState state, CancellationToken cancellationToken)
    {
        if (flaw != Flaw.CheckThenWriteState)
        {
            return await base.TryWriteStateAsync(scope, state, cancellationToken);
        }

        if ((_states.GetValueOrDefault(scope)?.Version ?? 0) != state.Version - 1)
        {
            return false;
        }

        await Task.Delay(s_gap, cancellationToken);
        _states[scope] = state;
        return true;
    }

    protected override async ValueTask<StoreWriteOutcome> WriteRecordAsync(StoreRecord record, CancellationToken cancellationToken)
    {
        if (flaw != Flaw.UnguardedRecordWrite)
        {
            return await base.WriteRecordAsync(record, cancellationToken);
        }

        StoreRecord? stored = await ReadRecordAsync(record.Scope, record.Key, cancellationToken);
        if (stored is not null)
        {
            await base.DeleteRecordsAsync([stored], cancellationToken);
        }

        await base.WriteRecordAsync(record, cancellationToken);
        return stored is null ? StoreWriteOutcome.Inserted : StoreWriteOutcome.Replaced;
    }

    protected override async ValueTask DeleteRecordsAsync(IReadOnlyList<StoreRecord> records, CancellationToken cancellationToken)
    {
        if (flaw == Flaw.DeleteKeepsOtherScopes)
        {
            await base.DeleteRecordsAsync([.. records.Where(record => record.Scope == records[0].Scope)], cancellationToken);
            return;
        }

        if (flaw == Flaw.DeleteIgnoresEntryId)
        {
            foreach (StoreRecord record in records)
            {
                if (await ReadRecordAsync(record.Scope, record.Key, cancellationToken) is { } stored)
                {
                    await base.DeleteRecordsAsync([stored], cancellationToken);
                }
            }

            return;
        }

        await base.DeleteRecordsAsync(records, cancellationToken);
    }

    protected override async ValueTask<IReadOnlyList<StoreRecord>> SearchRecordsAsync(
        string scope, ReadOnlyMemory<float> embedding, long minScopeVersion, long now, int limit, CancellationToken cancellationToken)
    {
        IReadOnlyList<StoreRecord> found = await base.SearchRecordsAsync(scope, embedding, minScopeVersion, now, limit, cancellationToken);
        return flaw == Flaw.SearchReturnsOne ? [.. found.Take(1)] : found;
    }
}
