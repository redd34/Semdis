using Microsoft.Extensions.DependencyInjection;

namespace Semdis.Interfaces;

/// <summary>Configures Semdis in a service collection.</summary>
public interface ISemdisBuilder
{
    /// <summary>Gets the service collection.</summary>
    IServiceCollection Services { get; }

    /// <summary>Sets options applied to every cache before its own settings, regardless of call order.</summary>
    /// <param name="configure">The configuration.</param>
    /// <returns>This builder.</returns>
    ISemdisBuilder ConfigureDefaults(Action<SemdisCacheOptions> configure);

    /// <summary>Adds a named cache. A duplicate name throws.</summary>
    /// <param name="name">The cache name.</param>
    /// <param name="configure">Optional per-cache configuration.</param>
    /// <returns>This builder.</returns>
    ISemdisBuilder AddCache(string name, Action<ISemdisCacheBuilder>? configure = null);
}
