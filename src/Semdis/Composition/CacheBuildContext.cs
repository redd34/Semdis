using Semdis.Interfaces;

namespace Semdis.Composition;

/// <summary>Everything <see cref="CacheComposer"/> needs. The DI path fills it from the container, the non-DI path from the builder.</summary>
/// <param name="Name">The cache name.</param>
/// <param name="Options">The validated cache options.</param>
/// <param name="Registry">The per-cache registrations.</param>
/// <param name="Services">The container, or <see langword="null"/> when built without dependency injection.</param>
/// <param name="TimeProvider">The clock.</param>
public sealed record CacheBuildContext(string Name, SemdisCacheOptions Options, IComponentRegistry Registry, IServiceProvider? Services, TimeProvider TimeProvider);
