using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Semdis;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Registers the Semdis chat middleware's options and parts.</summary>
public static class SemdisChatServiceCollectionExtensions
{
    /// <summary>
    /// Registers named chat options for a cache (bound from <c>Defaults:Chat</c> then <c>Caches:{cacheName}:Chat</c> of the given section, then code), reload support and startup validation.
    /// Idempotent per cache name. Add the middleware itself with <c>UseSemdis(cacheName)</c>.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="cacheName">The cache name.</param>
    /// <param name="semdisSection">The same <c>Semdis</c> configuration section given to <c>AddSemdis</c>, or <see langword="null"/>.</param>
    /// <param name="configure">Builder configuration, recorded now and applied when the pipeline is built.</param>
    /// <returns>The service collection.</returns>
    public static IServiceCollection AddSemdisChat(this IServiceCollection services, string cacheName, IConfiguration? semdisSection = null, Action<SemdisChatBuilder>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheName);

        SemdisChatRegistration? registration = services
            .FirstOrDefault(d => d.IsKeyedService && d.ServiceType == typeof(SemdisChatRegistration) && Equals(d.ServiceKey, cacheName))?.KeyedImplementationInstance as SemdisChatRegistration;
        if (registration is null)
        {
            registration = new SemdisChatRegistration(new SemdisChatBuilder(cacheName));
            services.AddOptions();
            services.AddKeyedSingleton(cacheName, registration);
            services.AddSingleton<IConfigureOptions<SemdisChatOptions>>(new SemdisChatOptionsConfigurer(cacheName, semdisSection, registration));
            if (semdisSection is not null)
            {
                services.AddSingleton<IOptionsChangeTokenSource<SemdisChatOptions>>(new ConfigurationChangeTokenSource<SemdisChatOptions>(cacheName, semdisSection));
            }

            SemdisChatRegistry? registry = services.FirstOrDefault(d => d.ServiceType == typeof(SemdisChatRegistry))?.ImplementationInstance as SemdisChatRegistry;
            if (registry is null)
            {
                registry = new SemdisChatRegistry();
                services.AddSingleton(registry);
                services.AddSingleton<IValidateOptions<SemdisChatStartupCheck>>(sp => new SemdisChatStartupValidator(sp, registry));
                services.AddOptions<SemdisChatStartupCheck>().ValidateOnStart();
            }

            registry.Names.Add(cacheName);
        }

        if (configure is not null)
        {
            configure(registration.Builder);
        }

        return services;
    }

    /// <summary>Registers an outcome observer that receives the outcomes of every Semdis chat client.</summary>
    /// <typeparam name="T">The observer type.</typeparam>
    /// <param name="services">The service collection.</param>
    /// <returns>The service collection.</returns>
    public static IServiceCollection AddSemdisOutcomeObserver<T>(this IServiceCollection services)
        where T : class, ISemdisChatObserver
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISemdisChatObserver, T>());
        return services;
    }
}
