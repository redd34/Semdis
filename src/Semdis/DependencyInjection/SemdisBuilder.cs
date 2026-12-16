using Microsoft.Extensions.DependencyInjection;

namespace Semdis;

internal sealed class SemdisBuilder(IServiceCollection services, SemdisRegistrations registrations) : ISemdisBuilder
{
    public IServiceCollection Services { get; } = services;

    public ISemdisBuilder ConfigureDefaults(Action<SemdisCacheOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        registrations.DefaultActions.Add(configure);
        return this;
    }

    public ISemdisBuilder AddCache(string name, Action<ISemdisCacheBuilder>? configure = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        var cache = new SemdisCacheBuilder(name, Services, registrations);
        registrations.Add(cache);
        configure?.Invoke(cache);

        Services.AddOptions<SemdisCacheOptions>(name).ValidateDataAnnotations().ValidateOnStart();
        Services.AddKeyedSingleton<ISemdisCache>(name, (sp, key) => SemdisCacheProvider.Create(sp, registrations, (string)key!));
        return this;
    }
}
