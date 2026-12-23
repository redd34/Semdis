using Microsoft.Extensions.DependencyInjection.Extensions;
using Semdis;
using Semdis.Interfaces;
using Semdis.Sweeping;

#pragma warning disable IDE0130 // Namespace does not match folder structure: standard .NET discoverability convention for AddX/UseX extensions
namespace Microsoft.Extensions.DependencyInjection;
#pragma warning restore IDE0130

/// <summary>Turns the background removal of expired entries on.</summary>
public static class SemdisSweeperBuilderExtensions
{
    /// <summary>
    /// Removes the expired entries of every cache of this container on a timer, whatever store it uses. It may come before or after
    /// <c>AddCache</c>. Calling it again only applies <paramref name="configure"/> as well.
    /// </summary>
    /// <remarks>
    /// Each cache has its own timer, which starts when the cache is created: at startup in a .NET host, on first use without one. Disposing
    /// the container, which a host does on shutdown, cancels a running sweep and waits for it.
    /// </remarks>
    /// <param name="builder">The builder.</param>
    /// <param name="configure">Changes the interval or handles errors.</param>
    /// <returns>The same builder.</returns>
    public static ISemdisBuilder AddSweeper(this ISemdisBuilder builder, Action<SemdisSweeperOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddOptions<SemdisSweeperOptions>().ValidateDataAnnotations().ValidateOnStart();
        if (configure is not null)
        {
            builder.Services.Configure(configure);
        }

        // Transient, so that each cache gets its own. The container still tracks it, and disposes it before what the cache was built from.
        builder.Services.TryAddTransient<IExpirySweeper, ExpirySweeper>();
        return builder;
    }
}
