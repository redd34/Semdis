using Microsoft.Extensions.Options;
using Semdis.Abstractions.Interfaces;
using Semdis.Constants;
using Semdis.Interfaces;

namespace Semdis.DependencyInjection;

/// <summary>Resolves every registered cache at startup so embedder and composition errors surface when the host starts, naming the cache.</summary>
/// <param name="services">The container.</param>
/// <param name="registrations">The shared registration state.</param>
public class SemdisStartupValidator(IServiceProvider services, ISemdisRegistrations registrations) : IValidateOptions<SemdisStartupCheck>
{
    /// <inheritdoc/>
    public virtual ValidateOptionsResult Validate(string? name, SemdisStartupCheck options)
    {
        List<string>? failures = null;
        var provider = (ISemdisCacheProvider?)services.GetService(typeof(ISemdisCacheProvider));
        foreach (string cacheName in registrations.Names.ToArray())
        {
            try
            {
                _ = provider is null ? throw new InvalidOperationException(SemdisConstants.Messages.ProviderNotRegistered) : provider.GetCache(cacheName);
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
