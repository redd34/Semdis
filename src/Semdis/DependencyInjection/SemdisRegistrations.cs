using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace Semdis;

/// <summary>Shared registration state of one <c>AddSemdis</c> call: names, builders, defaults and the optional configuration root.</summary>
internal sealed class SemdisRegistrations(IConfiguration? initialConfiguration) : IConfigureNamedOptions<SemdisCacheOptions>
{
    private IConfiguration? _configuration = initialConfiguration;

    private readonly Dictionary<string, SemdisCacheBuilder> _caches = new(StringComparer.Ordinal);

    /// <summary>Adopts a configuration section from a later <c>AddSemdis</c> call; two different sections cannot be merged.</summary>
    public void UseConfiguration(IConfiguration? other)
    {
        if (other is null || ReferenceEquals(other, _configuration))
        {
            return;
        }

        _configuration = _configuration is null
            ? other
            : throw new InvalidOperationException("AddSemdis was called more than once with different configuration sections. Pass the configuration to one call only.");
    }

    public List<Action<SemdisCacheOptions>> DefaultActions { get; } = [];

    public IReadOnlyCollection<string> Names => _caches.Keys;

    public bool TryGet(string name, out SemdisCacheBuilder? builder) => _caches.TryGetValue(name, out builder);

    public void Add(SemdisCacheBuilder builder)
    {
        if (!_caches.TryAdd(builder.Name, builder))
        {
            throw new InvalidOperationException($"A Semdis cache named '{builder.Name}' is already registered.");
        }
    }

    public void Configure(SemdisCacheOptions options) => Configure(Options.DefaultName, options);

    // Layering, later wins: Semdis:Defaults, Semdis:Caches:{name}, ConfigureDefaults code, the cache's Configure code.
    public void Configure(string? name, SemdisCacheOptions options)
    {
        if (name is null || !_caches.TryGetValue(name, out SemdisCacheBuilder? cache))
        {
            return;
        }

        if (_configuration is not null)
        {
            Bind(_configuration.GetSection("Defaults"), options);
            Bind(_configuration.GetSection("Caches").GetSection(name), options);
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

    public void BindComponentSection<TOptions>(string cacheName, string sectionName, TOptions options)
        where TOptions : class
    {
        if (_configuration is not null)
        {
            Bind(_configuration.GetSection("Caches").GetSection(cacheName).GetSection("Components").GetSection(sectionName), options);
        }
    }

    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Options types are plain POCOs preserved by the caller.")]
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Options types are plain POCOs preserved by the caller.")]
    private static void Bind(IConfiguration section, object options) => section.Bind(options);
}
