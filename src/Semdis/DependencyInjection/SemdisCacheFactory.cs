using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Semdis.Abstractions.Interfaces;
using Semdis.Composition;
using Semdis.Constants;
using Semdis.Interfaces;

namespace Semdis.DependencyInjection;

/// <summary>The default <see cref="ISemdisCacheFactory"/>: builds the registered caches through the <see cref="ICacheComposer"/>.</summary>
/// <param name="composer">The composition root.</param>
/// <param name="registrations">The shared registration state.</param>
public class SemdisCacheFactory(ICacheComposer composer, ISemdisRegistrations registrations) : ISemdisCacheFactory
{
    /// <inheritdoc/>
    public virtual ISemdisCache Create(IServiceProvider services, string name)
    {
        ArgumentNullException.ThrowIfNull(services);
        registrations.TryGet(name, out IRegisteredCacheBuilder? builder);
        SemdisCacheOptions options = services.GetRequiredService<IOptionsMonitor<SemdisCacheOptions>>().Get(name);
        return composer.Compose(new CacheBuildContext(name, options, builder!.Registry, services, services.GetService<TimeProvider>() ?? TimeProvider.System));
    }

    /// <inheritdoc/>
    public virtual ISemdisCache ResolveUnkeyed(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        string? name;
        if (registrations.Names.Count == 1)
        {
            name = registrations.Names.First();
        }
        else
        {
            name = registrations.TryGet(SemdisConstants.Defaults.CacheName, out _) ? SemdisConstants.Defaults.CacheName : null;
        }

        return name is null
            ? throw new InvalidOperationException($"Several Semdis caches are registered ({string.Join(", ", registrations.Names)}) and none is named 'default'. Resolve one with [FromKeyedServices(\"name\")] or ISemdisCacheProvider.")
            : services.GetRequiredKeyedService<ISemdisCache>(name);
    }
}
