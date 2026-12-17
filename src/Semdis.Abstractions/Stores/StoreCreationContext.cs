using System.Diagnostics.CodeAnalysis;
using Semdis.Abstractions.Constants;
using Semdis.Abstractions.Embeddings;

namespace Semdis.Abstractions.Stores;

/// <summary>Everything a store factory needs to build the store of one named cache.</summary>
/// <param name="CacheName">The cache name.</param>
/// <param name="Settings">The cache settings that concern the store.</param>
/// <param name="Embedder">The embedding model id and dimensions, so a database store can size its vector column.</param>
/// <param name="Services">The container, or <see langword="null"/> when built without dependency injection.</param>
/// <param name="TimeProvider">The clock for expiry.</param>
[Experimental(AbstractionsConstants.Diagnostics.ExperimentalId)]
public record StoreCreationContext(string CacheName, StoreSettings Settings, EmbedderIdentity Embedder, IServiceProvider? Services, TimeProvider TimeProvider);
