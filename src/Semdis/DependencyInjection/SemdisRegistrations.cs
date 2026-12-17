using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Semdis.Constants;
using Semdis.Interfaces;

namespace Semdis.DependencyInjection;

/// <summary>Shared registration state of one <c>AddSemdis</c> call: names, builders, defaults and the optional configuration root.</summary>
/// <param name="initialConfiguration">The configuration section of the first <c>AddSemdis</c> call, if any.</param>
public class SemdisRegistrations(IConfiguration? initialConfiguration) : ISemdisRegistrations
{
    private IConfiguration? _configuration = initialConfiguration;

    private readonly Dictionary<string, IRegisteredCacheBuilder> _caches = new(StringComparer.Ordinal);

    /// <inheritdoc/>
    public void UseConfiguration(IConfiguration? other)
    {
        if (other is null || ReferenceEquals(other, _configuration))
        {
            return;
        }

        _configuration = _configuration is null
            ? other
            : throw new InvalidOperationException(SemdisConstants.Messages.ConfigurationConflict);
    }

    /// <inheritdoc/>
    public IList<Action<SemdisCacheOptions>> DefaultActions { get; } = [];

    /// <inheritdoc/>
    public IReadOnlyCollection<string> Names => _caches.Keys;

    /// <inheritdoc/>
    public bool TryGet(string name, out IRegisteredCacheBuilder? builder) => _caches.TryGetValue(name, out builder);

    /// <inheritdoc/>
    public void Add(IRegisteredCacheBuilder builder)
    {
        if (!_caches.TryAdd(builder.Name, builder))
        {
            throw new InvalidOperationException($"A Semdis cache named '{builder.Name}' is already registered.");
        }
    }

    /// <inheritdoc/>
    public void Configure(SemdisCacheOptions options) => Configure(Options.DefaultName, options);

    // Layering, later wins: Semdis:Defaults, Semdis:Caches:{name}, ConfigureDefaults code, the cache's Configure code.
    /// <inheritdoc/>
    public void Configure(string? name, SemdisCacheOptions options)
    {
        if (name is null || !_caches.TryGetValue(name, out IRegisteredCacheBuilder? cache))
        {
            return;
        }

        if (_configuration is not null)
        {
            Bind(_configuration.GetSection(SemdisConstants.Configuration.DefaultsSection), options);
            Bind(_configuration.GetSection(SemdisConstants.Configuration.CachesSection).GetSection(name), options);
        }

        foreach (Action<SemdisCacheOptions> action in DefaultActions)
        {
            action(options);
        }

        foreach (Action<SemdisCacheOptions> action in cache.Registry.ConfigureActions)
        {
            action(options);
        }
    }

    /// <inheritdoc/>
    public void BindComponentSection<TOptions>(string cacheName, string sectionName, TOptions options)
        where TOptions : class
    {
        if (_configuration is not null)
        {
            Bind(_configuration.GetSection(SemdisConstants.Configuration.CachesSection).GetSection(cacheName).GetSection(SemdisConstants.Configuration.ComponentsSection).GetSection(sectionName), options);
        }
    }

    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Options types are plain POCOs preserved by the caller.")]
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Options types are plain POCOs preserved by the caller.")]
    private static void Bind(IConfiguration section, object options) => section.Bind(options);
}
