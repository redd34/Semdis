using Microsoft.Extensions.Options;
using Semdis.Abstractions.Interfaces;
using Semdis.Extensions.AI.Interfaces;
using Semdis.Extensions.AI.Options;

namespace Semdis.Extensions.AI.Registration;

/// <summary>Fails host startup, naming the cache, when a chat registration points at a missing cache or carries invalid options.</summary>
/// <param name="services">The service provider that holds the cache provider and the options monitor.</param>
/// <param name="registry">The caches that were registered for chat.</param>
public class SemdisChatStartupValidator(IServiceProvider services, ISemdisChatRegistry registry) : IValidateOptions<SemdisChatStartupCheck>
{
    /// <inheritdoc/>
    public ValidateOptionsResult Validate(string? name, SemdisChatStartupCheck options)
    {
        var failures = new List<string>();
        var provider = (ISemdisCacheProvider?)services.GetService(typeof(ISemdisCacheProvider));
        var monitor = (IOptionsMonitor<SemdisChatOptions>?)services.GetService(typeof(IOptionsMonitor<SemdisChatOptions>));
        foreach (string cacheName in registry.Names.ToArray())
        {
            if (provider is null || !provider.Names.Contains(cacheName, StringComparer.Ordinal))
            {
                failures.Add($"Semdis chat middleware is registered for cache '{cacheName}', but no such cache exists. Register it with AddSemdis().AddCache(\"{cacheName}\").");
            }

            if (monitor is not null)
            {
                ValidateOptionsResult result = new SemdisChatOptionsValidator().Validate(cacheName, monitor.Get(cacheName));
                if (result.Failed)
                {
                    failures.AddRange(result.Failures!);
                }
            }
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
