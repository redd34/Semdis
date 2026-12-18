using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Semdis;
using Semdis.Abstractions.Interfaces;
using Semdis.Composition;
using Semdis.DependencyInjection;
using Semdis.Embeddings;
using Semdis.InMemory.Interfaces;
using Semdis.InMemory.Matching;
using Semdis.Interfaces;
using Semdis.Stores;

#pragma warning disable IDE0130 // Namespace does not match folder structure: standard .NET discoverability convention for AddX/UseX extensions
namespace Microsoft.Extensions.DependencyInjection;
#pragma warning restore IDE0130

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

        // Build-time state: AddSemdis records caches before any container exists, so it needs the instance now. A replacement ISemdisRegistrations
        // registered before this call (as an instance) is adopted for that; every consumer still resolves ISemdisRegistrations from the provider.
        ServiceDescriptor? existing = services.FirstOrDefault(d => d.ServiceType == typeof(ISemdisRegistrations) && d.ServiceKey is null);
        ISemdisRegistrations registrations;
        if (existing is null)
        {
            registrations = new SemdisRegistrations(configuration);
            services.AddSingleton(registrations);
        }
        else
        {
            registrations = existing.ImplementationInstance as ISemdisRegistrations
                ?? throw new InvalidOperationException("A replacement ISemdisRegistrations must be registered as an instance, because AddSemdis records caches into it before the container is built.");
            registrations.UseConfiguration(configuration);
        }

        // Idempotent: a repeated call reuses the first call's registrations, so every cache is visible to the one provider.
        if (services.Any(d => d.ServiceType == typeof(IValidateOptions<SemdisStartupCheck>)))
        {
            return new SemdisBuilder(services, registrations);
        }

        services.AddSingleton<IConfigureOptions<SemdisCacheOptions>>(sp => sp.GetRequiredService<ISemdisRegistrations>());
        services.AddSingleton<IValidateOptions<SemdisStartupCheck>, SemdisStartupValidator>();
        services.AddOptions<SemdisStartupCheck>().ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<SemdisCacheOptions>, SemdisCacheOptionsValidator>());
        services.TryAddSingleton<IQuestionNormalizerFactory, QuestionNormalizerFactory>();
        services.TryAddSingleton<IEmbedderResolver, EmbedderResolver>();
        services.TryAddSingleton<ISemdisStoreFactory, InMemoryStoreFactory>();
        services.TryAddSingleton<IStoreCapabilityValidator, StoreCapabilityValidator>();
        services.TryAddSingleton<ICacheComposer, CacheComposer>();
        services.TryAddSingleton<ISemdisCacheFactory, SemdisCacheFactory>();
        services.TryAddSingleton<ISemdisCacheProvider, SemdisCacheProvider>();
        services.TryAddSingleton(sp => sp.GetRequiredService<ISemdisCacheFactory>().ResolveUnkeyed(sp));
        return new SemdisBuilder(services, registrations);
    }
}
