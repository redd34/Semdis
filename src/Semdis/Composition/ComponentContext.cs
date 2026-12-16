namespace Semdis;

/// <summary>What a component factory can see while its cache is being built.</summary>
/// <param name="CacheName">The cache name.</param>
/// <param name="Services">The container, or <see langword="null"/> when built without dependency injection.</param>
/// <param name="TimeProvider">The clock.</param>
/// <param name="Options">The validated cache options.</param>
public sealed record ComponentContext(string CacheName, IServiceProvider? Services, TimeProvider TimeProvider, SemdisCacheOptions Options)
{
    internal ComponentRegistry? Registry { get; init; }

    /// <summary>Gets the validated options of a component, bound under <c>Components:{section}</c> or supplied by <c>ConfigureComponent</c>.</summary>
    /// <typeparam name="TOptions">The component options type.</typeparam>
    /// <returns>The options.</returns>
    public TOptions GetComponentOptions<TOptions>()
        where TOptions : class, new()
    {
        if (Registry is null)
        {
            throw new InvalidOperationException("Component options are only available while the cache is being composed.");
        }

        return Registry.ResolveOptions<TOptions>(CacheName, Services);
    }
}
