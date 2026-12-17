using Semdis.Abstractions.Interfaces;

namespace Semdis.Interfaces;

/// <summary>Checks, before a store is created, that the store supports what the cache settings need.</summary>
public interface IStoreCapabilityValidator
{
    /// <summary>Throws a plain <see cref="InvalidOperationException"/> that names the cache, the setting and the missing capability.</summary>
    /// <param name="cacheName">The cache name.</param>
    /// <param name="options">The validated cache options.</param>
    /// <param name="registry">The per-cache registrations, including component overrides.</param>
    /// <param name="factory">The store factory that will build the store.</param>
    void Validate(string cacheName, SemdisCacheOptions options, IComponentRegistry registry, ISemdisStoreFactory factory);
}
