using Microsoft.Extensions.Options;

namespace Semdis;

/// <summary>Resolves every registered cache at startup so embedder and composition errors surface when the host starts, naming the cache.</summary>
internal sealed class SemdisStartupValidator(IServiceProvider services, SemdisRegistrations registrations) : IValidateOptions<SemdisStartupCheck>
{
    public ValidateOptionsResult Validate(string? name, SemdisStartupCheck options)
    {
        List<string>? failures = null;
        var provider = (ISemdisCacheProvider?)services.GetService(typeof(ISemdisCacheProvider));
        foreach (string cacheName in registrations.Names.ToArray())
        {
            try
            {
                _ = provider is null ? throw new InvalidOperationException("ISemdisCacheProvider is not registered.") : provider.GetCache(cacheName);
            }
            catch (OptionsValidationException)
            {
                // Option-value failures are already reported, with the cache name, by the SemdisCacheOptions ValidateOnStart check.
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                (failures ??= []).Add($"Semdis cache '{cacheName}' failed to start: {ex.Message}");
            }
        }

        return failures is null ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
