namespace Semdis;

/// <summary>Everything <see cref="CacheComposer"/> needs. The DI path fills it from the container, the non-DI path from the builder.</summary>
internal sealed record CacheBuildContext(string Name, SemdisCacheOptions Options, ComponentRegistry Registry, IServiceProvider? Services, TimeProvider TimeProvider);
