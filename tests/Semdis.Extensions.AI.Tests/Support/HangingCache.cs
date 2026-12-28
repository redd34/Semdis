namespace Semdis.Extensions.AI.Tests.Support;

/// <summary>A cache without engine access (the degraded path) whose <c>SetAsync</c> a test controls; by default it never completes and ignores its token.</summary>
internal sealed class HangingCache(ISemdisCache inner) : ISemdisCache
{
    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public string Name => inner.Name;

    /// <summary>Gets or sets work that runs synchronously inside <c>SetAsync</c>, on the caller's thread, before it returns its never-ending task.</summary>
    public Action? BeforeSet { get; set; }

    /// <summary>Gets or sets the task <c>SetAsync</c> returns; by default one that never completes.</summary>
    public Task<CacheEntry?> SetResult { get; set; } = new TaskCompletionSource<CacheEntry?>().Task;

    /// <summary>Gets or sets a step that runs before the scope version is read, with the token the read received; by default none.</summary>
    public Func<CancellationToken, ValueTask>? BeforeVersion { get; set; }

    /// <summary>Gets the token the last <c>SetAsync</c> call received.</summary>
    public CancellationToken LastSetToken { get; set; }

    public ISemdisScopedCache ForScope(SemdisScope scope) => new HangingScoped(inner.ForScope(scope), this);

    public ValueTask<int> CompactAsync(CancellationToken cancellationToken = default) => inner.CompactAsync(cancellationToken);
}

internal sealed class HangingScoped(ISemdisScopedCache inner, HangingCache owner) : ISemdisScopedCache
{
    public ValueTask<long> GetScopeVersionAsync(CancellationToken cancellationToken = default) =>
        owner.BeforeVersion is { } before ? AfterAsync(before(cancellationToken), cancellationToken) : inner.GetScopeVersionAsync(cancellationToken);

    public ValueTask<CacheLookupResult> GetAsync(string question, CancellationToken cancellationToken = default) => inner.GetAsync(question, cancellationToken);

    public ValueTask<CacheEntry?> SetAsync(string question, CachedResponse response, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
    {
        owner.LastSetToken = cancellationToken;
        owner.Entered.TrySetResult();
        owner.BeforeSet?.Invoke();
        return new ValueTask<CacheEntry?>(owner.SetResult); // ignores the token; by default never completes
    }

    public ValueTask<CacheSeedResult> SetManyAsync(IReadOnlyCollection<CacheSeed> seeds, CancellationToken cancellationToken = default) => inner.SetManyAsync(seeds, cancellationToken);

    public ValueTask<CachedResponse> GetOrCreateAsync<TState>(string question, TState state, Func<TState, CancellationToken, ValueTask<CachedResponse>> factory, CacheEntryOptions? options = null, CancellationToken cancellationToken = default) =>
        inner.GetOrCreateAsync(question, state, factory, options, cancellationToken);

    public ValueTask<bool> RemoveAsync(Guid entryId, CancellationToken cancellationToken = default) => inner.RemoveAsync(entryId, cancellationToken);

    public ValueTask<int> RemoveByTagAsync(string tag, CancellationToken cancellationToken = default) => inner.RemoveByTagAsync(tag, cancellationToken);

    public ValueTask<int> RemoveBySourceAsync(string sourceId, CancellationToken cancellationToken = default) => inner.RemoveBySourceAsync(sourceId, cancellationToken);

    public ValueTask<int> InvalidateScopeAsync(CancellationToken cancellationToken = default) => inner.InvalidateScopeAsync(cancellationToken);

    private async ValueTask<long> AfterAsync(ValueTask step, CancellationToken cancellationToken)
    {
        await step.ConfigureAwait(false);
        return await inner.GetScopeVersionAsync(cancellationToken).ConfigureAwait(false);
    }
}
