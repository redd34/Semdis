using Semdis.Abstractions.Embeddings;
using Semdis.Abstractions.Stores;
using Semdis.Composition;

namespace Semdis.Stores;

/// <summary>
/// The context <see cref="CacheComposer"/> passes to the store factory. It adds the component registrations, which only the in-memory store reads,
/// so the provider-neutral <see cref="StoreCreationContext"/> stays small.
/// </summary>
/// <param name="CacheName">The cache name.</param>
/// <param name="Settings">The cache settings that concern the store.</param>
/// <param name="Embedder">The embedding model id and dimensions.</param>
/// <param name="Services">The container, or <see langword="null"/> when built without dependency injection.</param>
/// <param name="TimeProvider">The clock for expiry.</param>
/// <param name="Component">What component factories see: options, services and registrations.</param>
public sealed record ComposedStoreCreationContext(
    string CacheName,
    StoreSettings Settings,
    EmbedderIdentity Embedder,
    IServiceProvider? Services,
    TimeProvider TimeProvider,
    ComponentContext Component) : StoreCreationContext(CacheName, Settings, Embedder, Services, TimeProvider);
