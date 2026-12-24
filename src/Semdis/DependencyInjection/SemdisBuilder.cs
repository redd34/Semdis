using Microsoft.Extensions.DependencyInjection;
using Semdis.Abstractions.Interfaces;
using Semdis.Interfaces;

namespace Semdis.DependencyInjection;

/// <summary>The default <see cref="ISemdisBuilder"/>: collects defaults and caches for one <c>AddSemdis</c> call.</summary>
/// <param name="services">The service collection.</param>
/// <param name="registrations">The shared registration state.</param>
public class SemdisBuilder(IServiceCollection services, ISemdisRegistrations registrations) : ISemdisBuilder
{
    /// <inheritdoc/>
    public IServiceCollection Services { get; } = services;

    /// <inheritdoc/>
    public virtual ISemdisBuilder ConfigureDefaults(Action<SemdisCacheOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        registrations.DefaultActions.Add(configure);
        return this;
    }

    /// <inheritdoc/>
    public virtual ISemdisBuilder AddCache(string name, Action<ISemdisCacheBuilder>? configure = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        var cache = new SemdisCacheBuilder(name, Services, registrations);
        registrations.Add(cache);
        configure?.Invoke(cache);

        Services.AddOptions<SemdisCacheOptions>(name).ValidateDataAnnotations().ValidateOnStart();
        Services.AddKeyedSingleton<ISemdisCache>(name, (sp, key) =>
        {
            ISemdisCache created = sp.GetRequiredService<ISemdisCacheFactory>().Create(sp, (string)key!);
            sp.GetService<IExpirySweeper>()?.Start(created); // registered by AddSweeper only
            return created;
        });
        return this;
    }
}
