using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Semdis;

internal sealed class SemdisCacheProvider(IServiceProvider services, SemdisRegistrations registrations) : ISemdisCacheProvider
{
    public IReadOnlyCollection<string> Names => registrations.Names;

    public ISemdisCache GetCache(string name) =>
        TryGetCache(name, out ISemdisCache? cache) ? cache : throw new KeyNotFoundException($"No Semdis cache named '{name}'. Registered: {string.Join(", ", Names)}.");

    public bool TryGetCache(string name, [NotNullWhen(true)] out ISemdisCache? cache)
    {
        cache = registrations.TryGet(name, out _) ? services.GetRequiredKeyedService<ISemdisCache>(name) : null;
        return cache is not null;
    }

    public static ISemdisCache Create(IServiceProvider services, SemdisRegistrations registrations, string name)
    {
        registrations.TryGet(name, out SemdisCacheBuilder? builder);
        SemdisCacheOptions options = services.GetRequiredService<IOptionsMonitor<SemdisCacheOptions>>().Get(name);
        return CacheComposer.Compose(new CacheBuildContext(name, options, builder!.Registry, services, services.GetService<TimeProvider>() ?? TimeProvider.System));
    }

    public static ISemdisCache ResolveUnkeyed(IServiceProvider services, SemdisRegistrations registrations)
    {
        string? name = registrations.Names.Count == 1 ? registrations.Names.First() : (registrations.TryGet("default", out _) ? "default" : null);
        return name is null
            ? throw new InvalidOperationException($"Several Semdis caches are registered ({string.Join(", ", registrations.Names)}) and none is named 'default'. Resolve one with [FromKeyedServices(\"name\")] or ISemdisCacheProvider.")
            : services.GetRequiredKeyedService<ISemdisCache>(name);
    }
}
