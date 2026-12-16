using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Semdis;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Registers Semdis with dependency injection.</summary>
public static class SemdisServiceCollectionExtensions
{
    /// <summary>Adds Semdis. Add caches with <see cref="ISemdisBuilder.AddCache"/>.</summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The builder.</returns>
    public static ISemdisBuilder AddSemdis(this IServiceCollection services) => AddSemdis(services, configuration: null);

    /// <summary>Adds Semdis with settings bound from a configuration section such as <c>GetSection("Semdis")</c>.</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">The Semdis configuration section.</param>
    /// <returns>The builder.</returns>
    public static ISemdisBuilder AddSemdis(this IServiceCollection services, IConfiguration? configuration)
    {
        ArgumentNullException.ThrowIfNull(services);

        // Idempotent: a repeated call reuses the first call's registrations, so every cache is visible to the one provider.
        SemdisRegistrations? existing = services.FirstOrDefault(d => d.ServiceType == typeof(SemdisRegistrations) && d.ServiceKey is null)?.ImplementationInstance as SemdisRegistrations;
        if (existing is not null)
        {
            existing.UseConfiguration(configuration);
            return new SemdisBuilder(services, existing);
        }

        var registrations = new SemdisRegistrations(configuration);
        services.AddSingleton(registrations);
        services.AddSingleton<IConfigureOptions<SemdisCacheOptions>>(registrations);
        services.AddSingleton<IValidateOptions<SemdisStartupCheck>>(sp => new SemdisStartupValidator(sp, registrations));
        services.AddOptions<SemdisStartupCheck>().ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<SemdisCacheOptions>, SemdisCacheOptionsValidator>());
        services.TryAddSingleton<ISemdisCacheProvider>(sp => new SemdisCacheProvider(sp, registrations));
        services.TryAddSingleton(sp => SemdisCacheProvider.ResolveUnkeyed(sp, registrations));
        return new SemdisBuilder(services, registrations);
    }
}
