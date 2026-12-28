using System.Collections.Concurrent;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Scoping;
using Semdis.Concurrency;
using Semdis.Constants;

namespace Semdis;

/// <summary>The async, embedding-aware facade over an <see cref="ISemdisStore"/>.</summary>
public partial class SemdisCache : ISemdisCache, ISemdisCacheEngine
{
    private readonly ConcurrentDictionary<SemdisScope, SemdisScopedCache> _handles = new();

    /// <summary>Initializes a new instance of the <see cref="SemdisCache"/> class.</summary>
    /// <param name="name">The cache name.</param>
    /// <param name="store">The engine behind the cache.</param>
    /// <param name="embedder">The embedder.</param>
    public SemdisCache(string name, ISemdisStore store, IEmbedder embedder)
    {
        Name = name;
        Store = store;
        Embedder = embedder;
    }

    /// <summary>Gets the name of this cache.</summary>
    public string Name { get; }

    /// <summary>Gets the engine behind this cache, for callers that already have vectors.</summary>
    public ISemdisStore Store { get; }

    /// <summary>Gets the embedder.</summary>
    public IEmbedder Embedder { get; }

    /// <summary>Gets the running misses that identical ones join, or <see langword="null"/> when misses are not shared. One table for every handle, because handles are not unique for a scope.</summary>
    internal SharedCalls? SharedCalls { get; init; }

    /// <summary>Gets a value indicating whether the cache saves the sources of answers. When it does not, they are dropped before the store sees them.</summary>
    public bool KeepsSources { get; init; }

    /// <summary>Gets a value indicating whether entries can be removed by the id of a source.</summary>
    public bool RemovesBySource { get; init; }

    /// <summary>Gets a value indicating whether <c>GetOrCreateAsync</c> throws when a lookup or the embedder fails. See <see cref="SemdisCacheOptions.ThrowOnCacheFailure"/>.</summary>
    public bool ThrowOnCacheFailure { get; init; }

    /// <summary>Gets what to call when <c>GetOrCreateAsync</c> goes on without the cache. See <see cref="SemdisCacheOptions.OnCacheFailure"/>.</summary>
    public Action<string, Exception>? OnCacheFailure { get; init; }

    /// <inheritdoc/>
    public ISemdisScopedCache ForScope(SemdisScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);

        // Bounded memoization: scopes that vary per user or revision must not grow this map without limit. Past the cap a cheap handle is allocated per call.
        if (_handles.TryGetValue(scope, out SemdisScopedCache? handle))
        {
            return handle;
        }

        var created = new SemdisScopedCache(this, scope.Bind(Embedder.Identity));
        return _handles.Count < SemdisConstants.Limits.MaxMemoizedHandles ? _handles.GetOrAdd(scope, created) : created;
    }

    /// <inheritdoc/>
    public ValueTask<int> RemoveTenantAsync(string tenantId, CancellationToken cancellationToken = default) => Store.RemoveTenantAsync(tenantId, cancellationToken);

    /// <inheritdoc/>
    public ValueTask<int> CompactAsync(CancellationToken cancellationToken = default) => Store.CompactAsync(cancellationToken);
}
