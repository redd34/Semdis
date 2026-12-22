using Microsoft.AspNetCore.Http;

namespace Semdis.Dashboard.Interfaces;

/// <summary>Answers the two dashboard requests, after checking who asks.</summary>
public interface IDashboardRequestHandler
{
    /// <summary>Writes the page.</summary>
    /// <param name="context">The request.</param>
    /// <returns>A task that ends when the response is written.</returns>
    Task GetPageAsync(HttpContext context);

    /// <summary>Writes the feed: every current value, as JSON.</summary>
    /// <param name="context">The request.</param>
    /// <returns>A task that ends when the response is written.</returns>
    Task GetFeedAsync(HttpContext context);
}
