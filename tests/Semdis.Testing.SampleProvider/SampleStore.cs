using System.Runtime.CompilerServices;
using Semdis.Abstractions.Stores;

namespace Semdis.Testing.SampleProvider;

/// <summary>
/// A database provider built only on the public API of <c>Semdis.Abstractions</c>: a <see cref="SemdisStoreBase"/> over a
/// <see cref="SampleDatabase"/>. Every call to the database completes asynchronously, as a network call would.
/// </summary>
/// <param name="database">Where the data is.</param>
/// <param name="context">The cache the store is built for.</param>
public class SampleStore(SampleDatabase database, StoreCreationContext context) : SemdisStoreBase(context)
{
    // The stand-in for a table name: every cache of one database keeps its own rows.
    private readonly string _cache = context.CacheName;

    /// <inheritdoc/>
    protected override bool KeepsTenants => true;

    /// <inheritdoc/>
    protected override ValueTask InitializeAsync(CancellationToken cancellationToken) => database.InitializeAsync(cancellationToken);

    /// <inheritdoc/>
    protected override ValueTask<StoreScopeState?> ReadStateAsync(string scope, CancellationToken cancellationToken)
        => database.ReadStateAsync(_cache, scope, cancellationToken);

    /// <inheritdoc/>
    protected override ValueTask<bool> TryWriteStateAsync(string scope, StoreScopeState state, CancellationToken cancellationToken)
        => database.TryWriteStateAsync(_cache, scope, state, cancellationToken);

    /// <inheritdoc/>
    protected override ValueTask<StoreRecord?> ReadRecordAsync(string scope, string key, CancellationToken cancellationToken)
        => database.ReadRecordAsync(_cache, scope, key, cancellationToken);

    /// <inheritdoc/>
    protected override ValueTask<StoreWriteOutcome> WriteRecordAsync(StoreRecord record, CancellationToken cancellationToken)
        => database.WriteRecordAsync(_cache, record, cancellationToken);

    /// <inheritdoc/>
    protected override ValueTask DeleteRecordsAsync(IReadOnlyList<StoreRecord> records, CancellationToken cancellationToken)
        => database.DeleteRecordsAsync(_cache, records, cancellationToken);

    /// <inheritdoc/>
    protected override async IAsyncEnumerable<StoreRecord> ListRecordsAsync(string? scope, bool withContent, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        foreach (StoreRecord record in await database.ListRecordsAsync(_cache, scope, cancellationToken).ConfigureAwait(false))
        {
            // Leaves the content out when it is not asked for, as a query that selects only the other columns would.
            yield return withContent ? record : record with { Question = string.Empty, Response = string.Empty, Embedding = default };
        }
    }
}
