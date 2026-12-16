using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace Semdis;

/// <summary>Layers the options of one cache, later wins: <c>Semdis:Defaults:Chat</c>, <c>Semdis:Caches:{name}:Chat</c>, then code from the builder. A binding failure never throws here: it is recorded so the monitor can keep the last good options.</summary>
internal sealed class SemdisChatOptionsConfigurer(string cacheName, IConfiguration? section, SemdisChatRegistration registration) : IConfigureNamedOptions<SemdisChatOptions>
{
    public void Configure(SemdisChatOptions options) => Configure(Options.DefaultName, options);

    public void Configure(string? name, SemdisChatOptions options)
    {
        if (!string.Equals(name, cacheName, StringComparison.Ordinal))
        {
            return;
        }

        if (section is not null)
        {
            Bind(section.GetSection("Defaults").GetSection("Chat"), options);
            Bind(section.GetSection("Caches").GetSection(cacheName).GetSection("Chat"), options);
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
