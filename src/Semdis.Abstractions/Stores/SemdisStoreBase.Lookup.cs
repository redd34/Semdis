using System.Numerics.Tensors;
using Semdis.Abstractions.Constants;
using Semdis.Abstractions.Embeddings;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

namespace Semdis.Abstractions.Stores;

public abstract partial class SemdisStoreBase
{
    /// <inheritdoc/>
    public async ValueTask<CacheLookupResult> FindExactAsync(CacheScope scope, string question, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(scope);
        string key = KeyOf(question);
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);

        StoreRecord? record = await ReadRecordAsync(scope.Fingerprint, key, cancellationToken).ConfigureAwait(false);
        if (record is null || record.ExpiresAt <= Now())
        {
            return CacheLookupResult.Miss;
        }

        // The states are read after the record, so they know of every invalidation that returned before this call began.
        (StoreScopeState? ofScope, StoreScopeState? ofTenant) = await ReadStatesAsync(scope, cancellationToken).ConfigureAwait(false);
        return Ledger.Read(ofScope).Shows(record) && ShowsTenant(Ledger.Read(ofTenant), record) && TryRestore(record, out CachedResponse? response)
            ? CacheLookupResult.ExactHit(EntryOf(scope, record, response))
            : CacheLookupResult.Miss;
    }

    /// <inheritdoc/>
    public async ValueTask<CacheLookupResult> FindSimilarAsync(CacheScope scope, ReadOnlyMemory<float> embedding, float? threshold = null, CancellationToken cancellationToken = default) =>
        await SearchAsync(scope, embedding, count: 1, threshold, cancellationToken).ConfigureAwait(false) is [CacheLookupResult best] ? best : CacheLookupResult.Miss;

    /// <inheritdoc/>
    public async ValueTask<IReadOnlyList<CacheLookupResult>> FindCandidatesAsync(CacheScope scope, ReadOnlyMemory<float> embedding, int count, float? threshold = null, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        return await SearchAsync(scope, embedding, count, threshold, cancellationToken).ConfigureAwait(false);
    }

    // The nearest entries that a lookup may return, best first and at most count of them.
    private async ValueTask<List<CacheLookupResult>> SearchAsync(CacheScope scope, ReadOnlyMemory<float> embedding, int count, float? threshold, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(scope);
        float minimum = threshold ?? SimilarityThreshold;
        if (!(minimum is > 0f and <= 1f))
        {
            throw new ArgumentOutOfRangeException(nameof(threshold), minimum, AbstractionsConstants.Messages.SimilarityThreshold);
        }

        float[] query = EmbeddingValidator.CreateNormalizedCopy(embedding.Span, scope.EmbeddingDimensions, nameof(embedding));
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        long now = Now();
        long floor = 0;

        // The nearest records may be hidden ones that are not deleted yet, so ask for more until enough can be read.
        int limit = Math.Min(count, AbstractionsConstants.Store.MaxFirstSearchLimit);
        while (true)
        {
            // A larger search returns the earlier records again, so every round starts a new list.
            var found = new List<CacheLookupResult>();
            IReadOnlyList<StoreRecord> records = await SearchRecordsAsync(scope.Fingerprint, query, floor, now, limit, cancellationToken).ConfigureAwait(false);
            float lowest = float.PositiveInfinity;
            var matches = new List<(StoreRecord Record, float Score)>();
            foreach (StoreRecord record in records)
            {
                float score = TensorPrimitives.Dot<float>(query, record.Embedding.Span);
                lowest = MathF.Min(lowest, score);
                if (record.ExpiresAt > now && Similarity(score) >= minimum)
                {
                    matches.Add((record, score));
                }
            }

            if (matches.Count > 0)
            {
                // The states are read after the records, as in an exact lookup: a record that was written late, after an invalidation of
                // it, is never judged by a state from before that invalidation.
                (StoreScopeState? ofScope, StoreScopeState? ofTenant) = await ReadStatesAsync(scope, cancellationToken).ConfigureAwait(false);
                Ledger ledger = Ledger.Read(ofScope);
                Ledger tenant = Ledger.Read(ofTenant);
                floor = ledger.Floor;
                foreach ((StoreRecord record, float score) in matches.OrderByDescending(match => match.Score))
                {
                    if (ledger.Shows(record) && ShowsTenant(tenant, record) && TryRestore(record, out CachedResponse? response))
                    {
                        found.Add(CacheLookupResult.SemanticHit(EntryOf(scope, record, response), Similarity(score)));
                        if (found.Count == count)
                        {
                            return found;
                        }
                    }
                }
            }

            // Fewer than asked for, or more, means that these were all there are.
            if (records.Count != limit || lowest < minimum - AbstractionsConstants.Store.SearchScoreSlack)
            {
                return found;
            }

            // The first search can ask for fewer than count, so go up to count before going past it: with nothing hidden that is enough.
            long larger = (long)limit * AbstractionsConstants.Store.SearchLimitGrowth;
            limit = (int)Math.Min(larger, limit < count ? count : int.MaxValue);
        }
    }

    /// <summary>
    /// Returns the records of a scope nearest to a vector, nearest first, among those with a
    /// <see cref="StoreRecord.ScopeVersion"/> of at least <paramref name="minScopeVersion"/> and an
    /// <see cref="StoreRecord.ExpiresAt"/> after <paramref name="now"/>. The search must be EXACT within the scope: an approximate
    /// one can miss a stored answer. The default lists the scope and scores every record here, which suits small scopes; it returns
    /// every qualifying record, so one listing serves a lookup however many of the nearest records are hidden.
    /// </summary>
    /// <param name="scope">The scope fingerprint.</param>
    /// <param name="embedding">The query vector, of unit length, so the dot product is the cosine similarity.</param>
    /// <param name="minScopeVersion">Records written under an older scope version are invalidated and left out.</param>
    /// <param name="now">The time now, in microseconds since 1970-01-01 UTC.</param>
    /// <param name="limit">
    /// The most records to return, unless all of the qualifying ones are returned. Any other number than this one means that
    /// there are no more.
    /// </param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The records, with their content.</returns>
    protected virtual async ValueTask<IReadOnlyList<StoreRecord>> SearchRecordsAsync(
        string scope, ReadOnlyMemory<float> embedding, long minScopeVersion, long now, int limit, CancellationToken cancellationToken)
    {
        var found = new List<StoreRecord>();
        await foreach (StoreRecord record in ListRecordsAsync(scope, withContent: true, cancellationToken).ConfigureAwait(false))
        {
            if (record.ScopeVersion >= minScopeVersion && record.ExpiresAt > now)
            {
                found.Add(record);
            }
        }

        return [.. found.OrderByDescending(record => TensorPrimitives.Dot(embedding.Span, record.Embedding.Span))];
    }

    // A score that rounding left just under 1 is 1. Candidates are ranked by the score before this, so the nearest one wins.
    private static float Similarity(float score) => score >= AbstractionsConstants.Store.RoundsToOne ? 1f : score;
}
