using Microsoft.Extensions.DependencyInjection.Extensions;
using Semdis;
using Semdis.Abstractions.Interfaces;
using Semdis.Interfaces;
using Semdis.Telemetry;

#pragma warning disable IDE0130 // Namespace does not match folder structure: standard .NET discoverability convention for AddX/UseX extensions
namespace Microsoft.Extensions.DependencyInjection;
#pragma warning restore IDE0130

/// <summary>Turns cache metrics on.</summary>
public static class SemdisMetricsBuilderExtensions
{
    /// <summary>
    /// Measures every cache of this container, whatever store it uses, on the meter <c>Semdis</c>. Calling it again changes nothing.
    /// </summary>
    /// <remarks>The cache's <see cref="SemdisCache.Store"/> is then a <see cref="MeteredStore"/>; the real store is its <see cref="MeteredStore.Inner"/>.</remarks>
    /// <param name="builder">The builder.</param>
    /// <returns>The same builder.</returns>
    public static ISemdisBuilder AddMetrics(this ISemdisBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<ISemdisStoreDecorator, MetricsStoreDecorator>());
        return builder;
    }
}
