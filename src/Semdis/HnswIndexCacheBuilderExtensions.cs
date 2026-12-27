using Semdis.Constants;
using Semdis.InMemory.Indexing;
using Semdis.Interfaces;

namespace Semdis;

/// <summary>Turns on the HNSW vector index for a cache.</summary>
public static class HnswIndexCacheBuilderExtensions
{
    /// <summary>
    /// Uses the approximate HNSW vector index for this cache's semantic lookups. It is meant for very large scopes: a lookup takes nearly the same time
    /// however many entries there are, but it can miss a match that a scan would find, and every write is slower. A missed match costs a model call; a
    /// match below the threshold is never returned. Its memory counts against <see cref="SemdisLimitsOptions.MaxBytes"/>. In-memory store only.
    /// </summary>
    /// <remarks>
    /// Settings bind from <c>Semdis:Caches:{name}:Components:HnswIndex</c>, and <paramref name="configure"/> runs after that. Leave
    /// <see cref="HnswIndexOptions.Enabled"/> out of the code, so configuration can still switch the index off on one server.
    /// </remarks>
    /// <param name="builder">The cache builder.</param>
    /// <param name="configure">Optional code configuration.</param>
    /// <returns>The builder.</returns>
    public static ISemdisCacheBuilder UseHnswIndex(this ISemdisCacheBuilder builder, Action<HnswIndexOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder
            .ConfigureComponent(SemdisConstants.Configuration.HnswIndexSection, configure)
            .UseVectorIndex(context => new HnswVectorIndexFactory(context.GetComponentOptions<HnswIndexOptions>()));
    }
}
