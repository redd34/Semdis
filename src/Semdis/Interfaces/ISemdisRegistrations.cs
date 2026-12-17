using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace Semdis.Interfaces;

/// <summary>
/// Shared registration state of one <c>AddSemdis</c> call: names, builders, defaults and the optional configuration root. It also configures each cache's <see cref="SemdisCacheOptions"/>
/// (layering configuration, defaults and per-cache code). Register an implementation as an instance before <c>AddSemdis</c> to replace the default.
/// </summary>
public interface ISemdisRegistrations : IConfigureNamedOptions<SemdisCacheOptions>
{
    /// <summary>Gets the actions registered through <c>ConfigureDefaults</c>.</summary>
    IList<Action<SemdisCacheOptions>> DefaultActions { get; }

    /// <summary>Gets the names of the registered caches.</summary>
    IReadOnlyCollection<string> Names { get; }

    /// <summary>Adopts a configuration section from a later <c>AddSemdis</c> call; two different sections cannot be merged.</summary>
    /// <param name="other">The configuration section.</param>
    void UseConfiguration(IConfiguration? other);

    /// <summary>Finds a registered cache builder.</summary>
    /// <param name="name">The cache name.</param>
    /// <param name="builder">The builder, when found.</param>
    /// <returns><see langword="true"/> when a cache of that name is registered.</returns>
    bool TryGet(string name, out IRegisteredCacheBuilder? builder);

    /// <summary>Registers a cache builder. A duplicate name throws.</summary>
    /// <param name="builder">The builder.</param>
    void Add(IRegisteredCacheBuilder builder);

    /// <summary>Binds a component's options from configuration.</summary>
    /// <typeparam name="TOptions">The component options type.</typeparam>
    /// <param name="cacheName">The cache name.</param>
    /// <param name="sectionName">The component section name.</param>
    /// <param name="options">The options to bind into.</param>
    void BindComponentSection<TOptions>(string cacheName, string sectionName, TOptions options)
        where TOptions : class;
}
