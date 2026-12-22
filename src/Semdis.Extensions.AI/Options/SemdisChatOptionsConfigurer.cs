using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Semdis.Extensions.AI.Constants;
using Semdis.Extensions.AI.Interfaces;

namespace Semdis.Extensions.AI.Options;

/// <summary>Layers the options of one cache, later wins: <c>Semdis:Defaults:Chat</c>, <c>Semdis:Caches:{name}:Chat</c>, then code from the builder. A binding failure never throws here: it is recorded so the monitor can keep the last good options.</summary>
/// <param name="cacheName">The cache the options belong to.</param>
/// <param name="section">The <c>Semdis</c> configuration section, or <see langword="null"/>.</param>
/// <param name="registration">The recorded builder whose options actions are applied last.</param>
public class SemdisChatOptionsConfigurer(string cacheName, IConfiguration? section, ISemdisChatRegistration registration) : IConfigureNamedOptions<SemdisChatOptions>
{
    /// <summary>Gets the cache the options belong to.</summary>
    public string CacheName { get; } = cacheName;

    internal ISemdisChatRegistration Registration => registration;

    /// <inheritdoc/>
    public void Configure(SemdisChatOptions options) => Configure(Microsoft.Extensions.Options.Options.DefaultName, options);

    /// <inheritdoc/>
    public void Configure(string? name, SemdisChatOptions options)
    {
        if (!string.Equals(name, CacheName, StringComparison.Ordinal))
        {
            return;
        }

        if (section is not null)
        {
            Bind(section.GetSection(ChatConstants.Configuration.DefaultsSection).GetSection(ChatConstants.Configuration.ChatSection), options);
            Bind(section.GetSection(ChatConstants.Configuration.CachesSection).GetSection(CacheName).GetSection(ChatConstants.Configuration.ChatSection), options);
        }

        foreach (Action<SemdisChatOptions> action in registration.Builder.OptionsActions)
        {
            action(options);
        }
    }

    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Options types are plain POCOs preserved by the caller.")]
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Options types are plain POCOs preserved by the caller.")]
    private static void Bind(IConfiguration configuration, SemdisChatOptions options)
    {
        try
        {
            configuration.Bind(options);
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or ArgumentException or OverflowException)
        {
            options.ConfigurationError = ex.Message;
        }
    }
}
