using System.Globalization;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Semdis.Dashboard.Constants;
using Semdis.Dashboard.Interfaces;

namespace Semdis.Dashboard.Hosting;

/// <summary>The default <see cref="IDashboardRequestHandler"/>. A request that is not allowed gets a 404, as if nothing were there.</summary>
public class DashboardRequestHandler : IDashboardRequestHandler
{
    private readonly IMetricsCollector _collector;
    private readonly bool _allowRemoteRequests;
    private readonly byte[] _page;
    private readonly string _pagePolicy;

    /// <summary>Initializes a new instance of the <see cref="DashboardRequestHandler"/> class.</summary>
    /// <param name="collector">Supplies the feed.</param>
    /// <param name="options">Who may ask.</param>
    public DashboardRequestHandler(IMetricsCollector collector, IOptions<SemdisDashboardOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _collector = collector;
        _allowRemoteRequests = options.Value.AllowRemoteRequests;
        string styles = ReadResource(DashboardConstants.Page.Styles);
        string script = ReadResource(DashboardConstants.Page.Script);
        string html = ReadResource(DashboardConstants.Page.Html)
            .Replace(DashboardConstants.Page.StylesPlaceholder, styles, StringComparison.Ordinal)
            .Replace(DashboardConstants.Page.ScriptPlaceholder, script, StringComparison.Ordinal);
        _page = Encoding.UTF8.GetBytes(html);
        _pagePolicy = string.Format(CultureInfo.InvariantCulture, DashboardConstants.Headers.PagePolicy, Sha256(script), Sha256(styles));
    }

    /// <inheritdoc/>
    public virtual async Task GetPageAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (Accept(context, IsAllowed(context), DashboardConstants.Headers.HtmlContentType, _pagePolicy))
        {
            context.Response.ContentLength = _page.Length;
            await context.Response.Body.WriteAsync(_page, context.RequestAborted).ConfigureAwait(false);
        }
    }

    /// <inheritdoc/>
    public virtual async Task GetFeedAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (Accept(context, IsAllowed(context) && !IsFromAnotherSite(context.Request), DashboardConstants.Headers.JsonContentType, DashboardConstants.Headers.FeedPolicy))
        {
            // The writer fills the response buffer and sends nothing itself, so no caller holds up another while the collector is read.
            using (var writer = new Utf8JsonWriter(context.Response.BodyWriter))
            {
                _collector.Write(writer);
            }

            await context.Response.BodyWriter.FlushAsync(context.RequestAborted).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Returns whether a request may see the dashboard: it comes from this machine and asks for a local host name. The second check stops a
    /// website that points its own name at this machine from reading the feed through your browser.
    /// </summary>
    /// <param name="context">The request.</param>
    /// <returns><see langword="true"/> to answer it.</returns>
    protected virtual bool IsAllowed(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return _allowRemoteRequests || (context.Connection.RemoteIpAddress is { } remote && IPAddress.IsLoopback(remote) && IsLocalName(context.Request.Host.Host));
    }

    private static bool IsLocalName(string host) =>
        string.Equals(host, DashboardConstants.Routes.LocalHost, StringComparison.OrdinalIgnoreCase)
        || host.EndsWith(DashboardConstants.Routes.LocalHostSuffix, StringComparison.OrdinalIgnoreCase)
        || (IPAddress.TryParse(host, out IPAddress? address) && IPAddress.IsLoopback(address));

    // A permissive CORS policy of the application would let any website read the feed, and an endpoint cannot opt out of it: CORS metadata
    // fails in an application without the CORS middleware. So refuse what browsers mark as coming from elsewhere. The page's own requests
    // carry no Origin, and other clients, such as curl, send neither header.
    private static bool IsFromAnotherSite(HttpRequest request)
    {
        string? origin = request.Headers.Origin;
        if (!string.IsNullOrEmpty(origin) && !string.Equals(origin, $"{request.Scheme}://{request.Host}", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string? site = request.Headers[DashboardConstants.Headers.FetchSite];
        return !string.IsNullOrEmpty(site)
            && !string.Equals(site, DashboardConstants.Headers.SameOrigin, StringComparison.Ordinal)
            && !string.Equals(site, DashboardConstants.Headers.FetchSiteNone, StringComparison.Ordinal);
    }

    // Browsers turn CRLF into LF before they hash an inline script, so the text must hold no CRLF, whatever the checkout did.
    private static string ReadResource(string name)
    {
        using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
            ?? throw new InvalidOperationException(DashboardConstants.Messages.MissingResource + name);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    }

    private static string Sha256(string text) => Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static bool Accept(HttpContext context, bool allowed, string contentType, string policy)
    {
        if (!allowed)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return false;
        }

        IHeaderDictionary headers = context.Response.Headers;
        headers.ContentType = contentType;
        headers.ContentSecurityPolicy = policy;
        headers.CacheControl = DashboardConstants.Headers.NoStore;
        headers.XContentTypeOptions = DashboardConstants.Headers.NoSniff;
        headers[DashboardConstants.Headers.ReferrerPolicy] = DashboardConstants.Headers.NoReferrer;
        headers[DashboardConstants.Headers.ResourcePolicy] = DashboardConstants.Headers.SameOrigin;
        return true;
    }
}
