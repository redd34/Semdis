using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Semdis.Abstractions.Interfaces;
using Semdis.Extensions.AI;
using Semdis.Extensions.AI.Constants;
using Semdis.Extensions.AI.Interfaces;
using Semdis.Extensions.AI.Options;

#pragma warning disable IDE0130 // Namespace does not match folder structure: standard .NET discoverability convention for AddX/UseX extensions
namespace Microsoft.Extensions.AI;
#pragma warning restore IDE0130

/// <summary>Adds the Semdis semantic cache middleware to a chat client pipeline.</summary>
public static class SemdisChatClientBuilderExtensions
{
    /// <summary>
    /// Adds the Semdis middleware for the unnamed cache, with options from <c>AddSemdisChat</c>. The cache is resolved the way an unkeyed <see cref="ISemdisCache"/> is:
    /// the only registered cache, or else the one named <c>default</c>. With several caches and none named <c>default</c>, building the pipeline throws; use <see cref="UseSemdis(ChatClientBuilder, string)"/>.
    /// </summary>
    /// <param name="builder">The chat client builder.</param>
    /// <returns>The builder.</returns>
    public static ChatClientBuilder UseSemdis(this ChatClientBuilder builder) => UseSemdisCore(builder, null, null);

    /// <summary>Adds the Semdis middleware for a cache registered with <c>AddSemdis</c>, with options from <c>AddSemdisChat</c>.</summary>
    /// <param name="builder">The chat client builder.</param>
    /// <param name="cacheName">The cache name.</param>
    /// <returns>The builder.</returns>
    public static ChatClientBuilder UseSemdis(this ChatClientBuilder builder, string cacheName) => UseSemdis(builder, cacheName, null);

    /// <summary>
    /// Adds the Semdis middleware for a cache registered with <c>AddSemdis</c>. Options come from <c>AddSemdisChat</c> (and reload live); code in <paramref name="configure"/> layers on top.
    /// </summary>
    /// <param name="builder">The chat client builder.</param>
    /// <param name="cacheName">The cache name.</param>
    /// <param name="configure">Optional builder configuration.</param>
    /// <returns>The builder.</returns>
    /// <exception cref="InvalidOperationException">No scope resolver is configured. Tenant isolation is never guessed.</exception>
    public static ChatClientBuilder UseSemdis(this ChatClientBuilder builder, string cacheName, Action<ISemdisChatBuilder>? configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheName);
        return UseSemdisCore(builder, cacheName, configure);
    }

    /// <summary>Adds the Semdis middleware for a cache instance, without dependency injection. Options are fixed at pipeline build time.</summary>
    /// <param name="builder">The chat client builder.</param>
    /// <param name="cache">The cache. It is never disposed by the middleware.</param>
    /// <param name="configure">Builder configuration; it must supply a scope resolver.</param>
    /// <returns>The builder.</returns>
    public static ChatClientBuilder UseSemdis(this ChatClientBuilder builder, ISemdisCache cache, Action<ISemdisChatBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(configure);
        return builder.Use((inner, services) =>
        {
            var local = new SemdisChatBuilder(cache.Name);
            configure(local);
            SemdisChatDependencies dependencies = local.Build(services, monitor: null, local.OptionsActions);
            return new SemdisChatClient(inner, cache, dependencies);
        });
    }

    private static ChatClientBuilder UseSemdisCore(ChatClientBuilder builder, string? requestedName, Action<ISemdisChatBuilder>? configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.Use((inner, services) =>
        {
            ISemdisCacheProvider provider = services.GetRequiredService<ISemdisCacheProvider>();
            string cacheName = requestedName ?? ResolveDefaultName(provider);
            ISemdisCache cache = provider.GetCache(cacheName);
            var local = new SemdisChatBuilder(cacheName);
            configure?.Invoke(local);
            ISemdisChatBuilder effective = Recorded(services, cacheName)?.Builder.Merge(local) ?? local;
            SemdisChatDependencies dependencies = effective.Build(services, services.GetService<IOptionsMonitor<SemdisChatOptions>>(), local.OptionsActions);
            return new SemdisChatClient(inner, cache, dependencies);
        });
    }

    // A provider that wraps the container may not give keyed services. The options would still apply, Serve mode included, without the resolver, verifier and rules of the same setup.
    // It may hide the registry of names too, so a setup that either the registry or the registration check knows about must be there.
    private static ISemdisChatRegistration? Recorded(IServiceProvider services, string cacheName)
    {
        ISemdisChatRegistration? recorded = (services as IKeyedServiceProvider)?.GetKeyedService<ISemdisChatRegistration>(cacheName);
        return recorded is null && (services.GetService<ISemdisChatRegistry>()?.Names.Contains(cacheName) == true || SemdisChatBuilder.ReportsKeyed<ISemdisChatRegistration>(services, cacheName))
            ? throw new InvalidOperationException(
                $"AddSemdisChat was called for cache '{cacheName}', but the given service provider does not give its setup, which is a keyed service. Build the client with a provider that implements {nameof(IKeyedServiceProvider)}.")
            : recorded;
    }

    private static string ResolveDefaultName(ISemdisCacheProvider provider)
    {
        IReadOnlyCollection<string> names = provider.Names;
        if (names.Count == 1)
        {
            return names.First();
        }

        if (names.Contains(ChatConstants.Defaults.CacheName, StringComparer.Ordinal))
        {
            return ChatConstants.Defaults.CacheName;
        }

        throw new InvalidOperationException(
            $"UseSemdis() needs a cache name: {(names.Count == 0 ? "no Semdis cache is registered" : $"several Semdis caches are registered ({string.Join(", ", names)}) and none is named 'default'")}. Call UseSemdis(\"name\").");
    }
}
