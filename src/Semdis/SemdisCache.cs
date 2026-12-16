using System.Collections.Concurrent;

namespace Semdis;

/// <summary>The async, embedding-aware facade over an <see cref="ISemdisStore"/>.</summary>
public sealed partial class SemdisCache : ISemdisCache, ISemdisCacheEngine
{
    private const int MaxMemoizedHandles = 1024;

    private readonly ConcurrentDictionary<SemdisScope, SemdisScopedCache> _handles = new();

    internal SemdisCache(string name, ISemdisStore store, IEmbedder embedder)
    {
        Name = name;
        Store = store;
        Embedder = embedder;
    }

    /// <inheritdoc/>
    public string Name { get; }

    /// <summary>Gets the engine behind this cache, for callers that already have vectors.</summary>
    public ISemdisStore Store { get; }

    /// <summary>Gets the embedder.</summary>
    public IEmbedder Embedder { get; }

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
        return _handles.Count < MaxMemoizedHandles ? _handles.GetOrAdd(scope, created) : created;
    }

    /// <inheritdoc/>
    public ValueTask<int> CompactAsync(CancellationToken cancellationToken = default) => new(Store.Compact());
}
