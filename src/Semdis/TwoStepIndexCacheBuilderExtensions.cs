using Semdis.Constants;
using Semdis.InMemory.Indexing;
using Semdis.Interfaces;

namespace Semdis;

/// <summary>Turns on the two-step vector index for a cache.</summary>
public static class TwoStepIndexCacheBuilderExtensions
{
    /// <summary>
    /// Uses the two-step vector index for this cache's semantic lookups: the same answers and scores as the default scan, found faster, for
    /// about a quarter more vector memory. That memory counts against <see cref="SemdisLimitsOptions.MaxBytes"/>. In-memory store only.
    /// </summary>
    /// <remarks>
    /// Settings bind from <c>Semdis:Caches:{name}:Components:TwoStepIndex</c>, and <paramref name="configure"/> runs after that. Leave
    /// <see cref="TwoStepIndexOptions.Enabled"/> out of the code, so configuration can still switch the index off on one server.
    /// </remarks>
    /// <param name="builder">The cache builder.</param>
    /// <param name="configure">Optional code configuration.</param>
    /// <returns>The builder.</returns>
    public static ISemdisCacheBuilder UseTwoStepIndex(this ISemdisCacheBuilder builder, Action<TwoStepIndexOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder
            .ConfigureComponent(SemdisConstants.Configuration.TwoStepIndexSection, configure)
            .UseVectorIndex(context => new TwoStepVectorIndexFactory(context.GetComponentOptions<TwoStepIndexOptions>()));
    }
}
