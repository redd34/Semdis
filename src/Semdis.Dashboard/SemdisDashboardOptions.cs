namespace Semdis.Dashboard;

/// <summary>Who may see the dashboard. The defaults suit local debugging and nothing else.</summary>
public class SemdisDashboardOptions
{
    /// <summary>
    /// Gets or sets a value indicating whether the dashboard is mapped outside the <c>Development</c> environment. Default
    /// <see langword="false"/>. When you turn it on, add <c>RequireAuthorization()</c> to <c>MapSemdisDashboard()</c>: behind a reverse
    /// proxy on the same machine, every visitor looks local.
    /// </summary>
    public bool AllowOutsideDevelopment { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether other machines and host names may read the dashboard. Default <see langword="false"/>: only a
    /// request from this machine that asks for a local host name is answered, and any other gets a 404. When you turn it on, add
    /// <c>RequireAuthorization()</c> to <c>MapSemdisDashboard()</c>. The feed still refuses requests that a browser sends for another website.
    /// </summary>
    public bool AllowRemoteRequests { get; set; }
}
