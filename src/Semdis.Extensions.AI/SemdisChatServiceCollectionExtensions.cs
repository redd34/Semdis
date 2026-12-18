using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Semdis.Extensions.AI;
using Semdis.Extensions.AI.Eligibility;
using Semdis.Extensions.AI.Eligibility.Rules;
using Semdis.Extensions.AI.Interfaces;
using Semdis.Extensions.AI.Options;
using Semdis.Extensions.AI.Registration;
using Semdis.Extensions.AI.Runtime;

#pragma warning disable IDE0130 // Namespace does not match folder structure: standard .NET discoverability convention for AddX/UseX extensions
namespace Microsoft.Extensions.DependencyInjection;
#pragma warning restore IDE0130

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
    public static IServiceCollection AddSemdisChat(this IServiceCollection services, string cacheName, IConfiguration? semdisSection = null, Action<ISemdisChatBuilder>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheName);

        services.TryAddSingleton<IChatOptionsPropertyCatalog, ChatOptionsProperties>();
        services.TryAddSingleton<IBuiltInChatBypassRules, BuiltInChatBypassRules>();
        services.TryAddSingleton<IChatProbeRunner, ChatProbeRunner>();
        services.TryAddSingleton<IChatReplayFactory, ChatReplayFactory>();

        // Adopts a registration the caller registered before this call (as an instance), else creates and registers one.
        ISemdisChatRegistration? registration = services
            .FirstOrDefault(d => d.IsKeyedService && d.ServiceType == typeof(ISemdisChatRegistration) && Equals(d.ServiceKey, cacheName))?.KeyedImplementationInstance as ISemdisChatRegistration;
        if (registration is null)
        {
            registration = new SemdisChatRegistration(new SemdisChatBuilder(cacheName));
            services.AddKeyedSingleton(cacheName, registration);
        }

        // Wires the cache once, whether its registration was created here or adopted: the configurer marks a wired cache name.
        bool wired = services.Any(d => d.ServiceType == typeof(IConfigureOptions<SemdisChatOptions>)
            && d.ImplementationInstance is SemdisChatOptionsConfigurer configurer
            && string.Equals(configurer.CacheName, cacheName, StringComparison.Ordinal));
        if (!wired)
        {
            services.AddOptions();
            services.AddSingleton<IConfigureOptions<SemdisChatOptions>>(new SemdisChatOptionsConfigurer(cacheName, semdisSection, registration));
            if (semdisSection is not null)
            {
                services.AddSingleton<IOptionsChangeTokenSource<SemdisChatOptions>>(new ConfigurationChangeTokenSource<SemdisChatOptions>(cacheName, semdisSection));
            }

            // Build-time state: the registry instance is written now, before any container exists; consumers resolve ISemdisChatRegistry from the provider.
            ServiceDescriptor? registryDescriptor = services.FirstOrDefault(d => d.ServiceType == typeof(ISemdisChatRegistry) && d.ServiceKey is null);
            ISemdisChatRegistry registry;
            if (registryDescriptor is null)
            {
                registry = new SemdisChatRegistry();
                services.AddSingleton(registry);
            }
            else
            {
                registry = registryDescriptor.ImplementationInstance as ISemdisChatRegistry
                    ?? throw new InvalidOperationException("A replacement ISemdisChatRegistry must be registered as an instance, because AddSemdisChat records cache names into it before the container is built.");
            }

            if (!services.Any(d => d.ServiceType == typeof(IValidateOptions<SemdisChatStartupCheck>)))
            {
                services.AddSingleton<IValidateOptions<SemdisChatStartupCheck>, SemdisChatStartupValidator>();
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
