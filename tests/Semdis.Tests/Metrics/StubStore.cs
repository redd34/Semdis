namespace Semdis.Tests.Metrics;

/// <summary>A store whose every call runs <see cref="Behaviour"/> first, so a test can make it fail, wait or count.</summary>
internal sealed class StubStore : ISemdisStore
{
    public static readonly CacheEntry Entry = new(Guid.NewGuid(), CoverageHelpers.Scope.Bind(new EmbedderIdentity("stub", 2)), "question", new CachedResponse("answer"), tags: null, expiresAt: null);

    public Func<ValueTask> Behaviour { get; set; } = static () => ValueTask.CompletedTask;

    public StoreResult WriteResult { get; set; } = StoreResult.Stored(Entry);

    public CacheLookupResult LookupResult { get; set; }

    public int Removed { get; set; }

    public StoreStats Stats { get; set; } = new(3, 300);

    public int StatsReads { get; private set; }

    public CancellationToken StatsToken { get; private set; }

    public float SimilarityThreshold => 0.9f;

    public ValueTask<StoreStats> GetStatsAsync(CancellationToken cancellationToken = default)
    {
        StatsReads++;
        StatsToken = cancellationToken;
        return After(Stats);
    }

    public ValueTask<CacheEntry> StoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default) => After(Entry);

    public ValueTask<StoreResult> TryStoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default) => After(WriteResult);

    public ValueTask<CacheLookupResult> FindExactAsync(CacheScope scope, string question, CancellationToken cancellationToken = default) => After(LookupResult);

    public ValueTask<CacheLookupResult> FindSimilarAsync(CacheScope scope, ReadOnlyMemory<float> embedding, float? threshold = null, CancellationToken cancellationToken = default) => After(LookupResult);

    public ValueTask<long> GetScopeVersionAsync(CacheScope scope, CancellationToken cancellationToken = default) => After(7L);

    public ValueTask<bool> RemoveAsync(CacheScope scope, Guid entryId, CancellationToken cancellationToken = default) => After(Removed > 0);

    public ValueTask<int> RemoveScopeAsync(CacheScope scope, CancellationToken cancellationToken = default) => After(Removed);

    public ValueTask<int> RemoveTenantAsync(string tenantId, CancellationToken cancellationToken = default) => After(Removed);

    public ValueTask<int> RemoveByTagAsync(CacheScope scope, string tag, CancellationToken cancellationToken = default) => After(Removed);

    public ValueTask<int> CompactAsync(CancellationToken cancellationToken = default) => After(Removed);

    private ValueTask<T> After<T>(T value)
    {
        ValueTask pending = Behaviour();
        return pending.IsCompletedSuccessfully ? new ValueTask<T>(value) : WaitAsync(pending, value);
    }

    private static async ValueTask<T> WaitAsync<T>(ValueTask pending, T value)
    {
        await pending;
        return value;
    }
}
