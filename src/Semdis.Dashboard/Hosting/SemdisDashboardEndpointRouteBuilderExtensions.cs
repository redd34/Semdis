using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Semdis.Dashboard;
using Semdis.Dashboard.Constants;
using Semdis.Dashboard.Hosting;
using Semdis.Dashboard.Interfaces;

#pragma warning disable IDE0130 // Namespace does not match folder structure: standard ASP.NET Core discoverability convention for MapX extensions
namespace Microsoft.AspNetCore.Builder;
#pragma warning restore IDE0130

/// <summary>Maps the Semdis dashboard.</summary>
public static class SemdisDashboardEndpointRouteBuilderExtensions
{
    /// <summary>
    /// Serves the dashboard page at <paramref name="pattern"/> and its JSON feed at <c>/feed</c> below it, and starts collecting metrics.
    /// Outside the <c>Development</c> environment it maps nothing and logs a warning, unless
    /// <see cref="SemdisDashboardOptions.AllowOutsideDevelopment"/> is set.
    /// </summary>
    /// <param name="endpoints">The application.</param>
    /// <param name="pattern">Where to serve the page.</param>
    /// <returns>A builder for both endpoints, for example to call <c>RequireAuthorization()</c>.</returns>
    public static IEndpointConventionBuilder MapSemdisDashboard(this IEndpointRouteBuilder endpoints, [StringSyntax("Route")] string pattern = DashboardConstants.Routes.DefaultPattern)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(pattern);
        IServiceProvider services = endpoints.ServiceProvider;
        IMetricsCollector collector = services.GetService<IMetricsCollector>() ?? throw new InvalidOperationException(DashboardConstants.Messages.NotRegistered);
        ILogger logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(DashboardConstants.Logging.Category);
        IHostEnvironment environment = services.GetRequiredService<IHostEnvironment>();
        RouteGroupBuilder group = endpoints.MapGroup(pattern);
        if (!environment.IsDevelopment() && !services.GetRequiredService<IOptions<SemdisDashboardOptions>>().Value.AllowOutsideDevelopment)
        {
            DashboardLog.NotMapped(logger, environment.EnvironmentName);
            return group; // an empty group: conventions added to it apply to nothing
        }

        IDashboardRequestHandler handler = services.GetRequiredService<IDashboardRequestHandler>();
        group.MapGet(DashboardConstants.Routes.Root, handler.GetPageAsync);
        group.MapGet(DashboardConstants.Routes.FeedPath, handler.GetFeedAsync);
        group.ExcludeFromDescription(); // not part of the application's own API description
        group.DisableHttpMetrics(); // a page that asks every 2 seconds would distort the application's own request metrics

        // An output cache of the application ignores the no-store header. It would replay a local answer to another machine without asking the handler.
        group.WithMetadata(new OutputCacheAttribute { NoStore = true });

        collector.Start();
        services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping.Register(collector.Stop);
        DashboardLog.Mapped(logger, pattern);
        return group;
    }
}
