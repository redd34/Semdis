using Microsoft.Extensions.DependencyInjection.Extensions;
using Semdis.Dashboard;
using Semdis.Dashboard.Collection;
using Semdis.Dashboard.Hosting;
using Semdis.Dashboard.Interfaces;

#pragma warning disable IDE0130 // Namespace does not match folder structure: standard .NET discoverability convention for AddX/UseX extensions
namespace Microsoft.Extensions.DependencyInjection;
#pragma warning restore IDE0130

/// <summary>Registers the Semdis dashboard with dependency injection.</summary>
public static class SemdisDashboardServiceCollectionExtensions
{
    /// <summary>
    /// Adds the dashboard and turns cache metrics on. Nothing listens and nothing is served until <c>MapSemdisDashboard()</c>. It may come
    /// before or after <c>AddSemdis</c>.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configure">Changes who may see the dashboard.</param>
    /// <returns>The same service collection.</returns>
    public static IServiceCollection AddSemdisDashboard(this IServiceCollection services, Action<SemdisDashboardOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSemdis().AddMetrics();
        services.AddOptions<SemdisDashboardOptions>();
        if (configure is not null)
        {
            services.Configure(configure);
        }

        services.TryAddSingleton<IMetricsCollector, MetricsCollector>();
        services.TryAddSingleton<IDashboardRequestHandler, DashboardRequestHandler>();
        return services;
    }
}
