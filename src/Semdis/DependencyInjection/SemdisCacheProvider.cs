using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Semdis.Abstractions.Interfaces;
using Semdis.Interfaces;

namespace Semdis.DependencyInjection;

/// <summary>The default <see cref="ISemdisCacheProvider"/>: looks registered caches up by name.</summary>
/// <param name="services">The container.</param>
/// <param name="registrations">The shared registration state.</param>
public class SemdisCacheProvider(IServiceProvider services, ISemdisRegistrations registrations) : ISemdisCacheProvider
{
    /// <inheritdoc/>
    public IReadOnlyCollection<string> Names => registrations.Names;

    /// <inheritdoc/>
    public virtual ISemdisCache GetCache(string name) =>
        TryGetCache(name, out ISemdisCache? cache) ? cache : throw new KeyNotFoundException($"No Semdis cache named '{name}'. Registered: {string.Join(", ", Names)}.");

    /// <inheritdoc/>
    public virtual bool TryGetCache(string name, [NotNullWhen(true)] out ISemdisCache? cache)
    {
        cache = registrations.TryGet(name, out _) ? services.GetRequiredKeyedService<ISemdisCache>(name) : null;
        return cache is not null;
    }
}
