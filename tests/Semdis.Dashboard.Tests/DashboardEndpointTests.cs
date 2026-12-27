using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Scoping;
using Semdis.Dashboard.Interfaces;

namespace Semdis.Dashboard.Tests;

/// <summary>Who gets an answer from the dashboard, what the responses carry, and when it is mapped at all.</summary>
public sealed partial class DashboardEndpointTests
{
    [Theory]
    [InlineData("127.0.0.1", "localhost:5000", true)]
    [InlineData("127.0.0.1", "LOCALHOST", true)]
    [InlineData("::1", "[::1]:5000", true)]
    [InlineData("::ffff:127.0.0.1", "127.0.0.1", true)]
    [InlineData("127.0.0.1", "app.dev.localhost:5000", true)]
    [InlineData("127.0.0.1", "evil.example", false)] // a website that points its own name at this machine
    [InlineData("127.0.0.1", "localhost.evil.example", false)]
    [InlineData("127.0.0.1", "notlocalhost", false)]
    [InlineData("127.0.0.1", "", false)]
    [InlineData("192.168.1.20", "localhost", false)]
    [InlineData("192.168.1.20", "192.168.1.10", false)]
    [InlineData(null, "localhost", false)] // a Unix socket, which is how a reverse proxy often connects
    public async Task Only_This_Machine_Under_A_Local_Name_Gets_An_Answer(string? remote, string host, bool allowed)
    {
        await using DashboardApp app = await DashboardApp.StartAsync();

        foreach (string path in new[] { "/semdis", "/semdis/feed" })
        {
            (HttpContext context, string body) = await app.GetAsync(path, remote, host);
            Assert.Equal(allowed ? StatusCodes.Status200OK : StatusCodes.Status404NotFound, context.Response.StatusCode);
            Assert.Equal(allowed, body.Length > 0);
        }
    }

    [Fact]
    public async Task AllowRemoteRequests_Admits_Any_Machine_And_Name_But_No_Other_Website()
    {
        await using DashboardApp app = await DashboardApp.StartAsync(configure: o => o.AllowRemoteRequests = true);

        (HttpContext direct, _) = await app.GetAsync("/semdis/feed", "203.0.113.9", "caches.example");
        (HttpContext fromElsewhere, _) = await app.GetAsync("/semdis/feed", "203.0.113.9", "caches.example", [("Sec-Fetch-Site", "cross-site")]);

        Assert.Equal(StatusCodes.Status200OK, direct.Response.StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, fromElsewhere.Response.StatusCode);
    }

    [Fact]
    public async Task Outside_Development_Nothing_Is_Mapped_And_One_Warning_Is_Logged()
    {
        await using DashboardApp app = await DashboardApp.StartAsync("Production");

        Assert.Equal(StatusCodes.Status404NotFound, (await app.GetAsync("/semdis")).Context.Response.StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await app.GetAsync("/semdis/feed")).Context.Response.StatusCode);
        Assert.Contains("Production", Assert.Single(app.Logs.GetSnapshot(), r => r.Level == LogLevel.Warning).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AllowOutsideDevelopment_Maps_It()
    {
        await using DashboardApp app = await DashboardApp.StartAsync("Production", o => o.AllowOutsideDevelopment = true);

        Assert.Equal(StatusCodes.Status200OK, (await app.GetAsync("/semdis")).Context.Response.StatusCode);
        Assert.DoesNotContain(app.Logs.GetSnapshot(), r => r.Level == LogLevel.Warning);
    }

    // The app's own CORS policy must not open the feed: a website the developer visits could then read it.
    [Fact]
    public async Task A_Permissive_Cors_Policy_Of_The_App_Does_Not_Open_The_Feed()
    {
        await using DashboardApp app = await DashboardApp.StartAsync(
            services: s => s.AddCors(o => o.AddDefaultPolicy(p => p.AllowAnyOrigin())),
            map: a =>
            {
                a.UseCors();
                a.MapGet("/open", () => "open");
                a.MapSemdisDashboard();
            });
        (string, string)[] origin = [("Origin", "https://evil.example")];

        Assert.True((await app.GetAsync("/open", headers: origin)).Context.Response.Headers.ContainsKey("Access-Control-Allow-Origin"));
        Assert.Equal(StatusCodes.Status404NotFound, (await app.GetAsync("/semdis/feed", headers: origin)).Context.Response.StatusCode);
    }

    [Theory]
    [InlineData("cross-site", false)]
    [InlineData("same-site", false)] // another port on this machine
    [InlineData("same-origin", true)]
    [InlineData("none", true)] // typed into the address bar
    public async Task Another_Sites_Script_Gets_No_Feed_But_A_Link_To_The_Page_Works(string fetchSite, bool allowed)
    {
        await using DashboardApp app = await DashboardApp.StartAsync();
        (string, string)[] headers = [("Sec-Fetch-Site", fetchSite)];

        Assert.Equal(allowed ? StatusCodes.Status200OK : StatusCodes.Status404NotFound, (await app.GetAsync("/semdis/feed", headers: headers)).Context.Response.StatusCode);
        Assert.Equal(StatusCodes.Status200OK, (await app.GetAsync("/semdis", headers: headers)).Context.Response.StatusCode);
    }

    // The output cache ignores no-store and answers before the access check, so a local read would be replayed to anyone.
    [Fact]
    public async Task An_Output_Cache_Of_The_App_Does_Not_Hand_The_Feed_To_Another_Machine()
    {
        await using DashboardApp app = await DashboardApp.StartAsync(
            services: s => s.AddOutputCache(o => o.AddBasePolicy(p => p.Expire(TimeSpan.FromMinutes(1)))),
            map: a =>
            {
                a.UseOutputCache();
                a.MapSemdisDashboard();
            });

        foreach (string path in new[] { "/semdis", "/semdis/feed" })
        {
            Assert.Equal(StatusCodes.Status200OK, (await app.GetAsync(path)).Context.Response.StatusCode);
            Assert.Equal(StatusCodes.Status404NotFound, (await app.GetAsync(path, "192.168.1.20")).Context.Response.StatusCode);
        }
    }

    [Fact]
    public async Task Responses_Are_Not_Stored_And_Not_Readable_By_Other_Sites()
    {
        await using DashboardApp app = await DashboardApp.StartAsync();

        foreach (string path in new[] { "/semdis", "/semdis/feed" })
        {
            IHeaderDictionary headers = (await app.GetAsync(path)).Context.Response.Headers;
            Assert.Equal("no-store", headers.CacheControl);
            Assert.Equal("nosniff", headers.XContentTypeOptions);
            Assert.StartsWith("default-src 'none';", headers.ContentSecurityPolicy.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("unsafe", headers.ContentSecurityPolicy.ToString(), StringComparison.Ordinal);
            Assert.False(headers.ContainsKey("Access-Control-Allow-Origin"));
        }
    }

    // A browser hashes exactly the text between the tags. If the two differ, the page stays blank.
    [Fact]
    public async Task The_Policy_Allows_Exactly_The_Script_And_Styles_Of_The_Page()
    {
        await using DashboardApp app = await DashboardApp.StartAsync();

        (HttpContext context, string html) = await app.GetAsync("/semdis");

        string policy = context.Response.Headers.ContentSecurityPolicy.ToString();
        Assert.Contains("script-src 'sha256-" + Hash(Assert.Single(Script().Matches(html))) + "'", policy, StringComparison.Ordinal);
        Assert.Contains("style-src 'sha256-" + Hash(Assert.Single(Style().Matches(html))) + "'", policy, StringComparison.Ordinal);
        Assert.DoesNotContain("{{", Script().Replace(html, string.Empty), StringComparison.Ordinal);
        Assert.DoesNotContain(" style=\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("https://", html, StringComparison.Ordinal);

        static string Hash(Match match) => Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(match.Groups["text"].Value)));
    }

    [Fact]
    public async Task Conventions_Reach_Both_Endpoints_And_They_Stay_Out_Of_The_Apps_Own_Metrics()
    {
        var marker = new object();
        await using DashboardApp app = await DashboardApp.StartAsync(map: a => a.MapSemdisDashboard("/tools/semdis").WithMetadata(marker));

        Endpoint[] endpoints = [.. app.Services.GetRequiredService<EndpointDataSource>().Endpoints];

        Assert.Equal(2, endpoints.Length);
        Assert.All(endpoints, e => Assert.Contains(marker, e.Metadata));
        Assert.All(endpoints, e => Assert.NotNull(e.Metadata.GetMetadata<IDisableHttpMetricsMetadata>()));
        Assert.Equal(StatusCodes.Status200OK, (await app.GetAsync("/tools/semdis/feed")).Context.Response.StatusCode);
    }

    [Fact]
    public async Task Mapping_Without_Registering_Says_What_To_Call()
    {
        WebApplicationBuilder builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.WebHost.UseTestServer();
        await using WebApplication app = builder.Build();

        Assert.Contains("AddSemdisDashboard", Assert.Throws<InvalidOperationException>(() => app.MapSemdisDashboard()).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_Collector_Listens_Only_While_The_Page_Is_Mapped_And_The_App_Runs(bool mapped)
    {
        await using DashboardApp app = await DashboardApp.StartAsync(map: a =>
        {
            if (mapped)
            {
                a.MapSemdisDashboard();
            }
        });
        var collector = app.Services.GetRequiredService<IMetricsCollector>();

        await AskAsync(app, "while running");
        double whileRunning = Lookups(collector);
        await app.StopAsync();
        await AskAsync(app, "after stopping");

        Assert.Equal(mapped ? 2 : 0, whileRunning); // one exact and one semantic miss
        Assert.Equal(whileRunning, Lookups(collector));

        static double Lookups(IMetricsCollector collector) => Feed.Read(collector).Total("semdis.cache.lookups");
    }

    [Fact]
    public async Task The_Feed_Shows_Traffic_And_None_Of_Its_Text()
    {
        await using DashboardApp app = await DashboardApp.StartAsync(cacheName: "traffic"); // its own name: caches with one name are added up until collected
        for (int i = 0; i < 30; i++)
        {
            await AskAsync(app, "SECRET" + i);
        }

        string body = (await app.GetAsync("/semdis/feed")).Body;

        var feed = new Feed(JsonElement.Parse(body));
        Assert.DoesNotContain("SECRET", body, StringComparison.OrdinalIgnoreCase);
        // Without the numbers: a machine can be named after its address, and "192" is also part of a size.
        Assert.DoesNotContain(Environment.MachineName, JsonNumber().Replace(body, string.Empty), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(30, feed.Total("semdis.cache.writes"));
        Assert.Equal(30, Assert.Single(feed.Series("semdis.cache.entries"), s => s.GetProperty("tags").GetProperty("semdis.cache.name").GetString() == "traffic").GetProperty("value").GetDouble());
        Assert.Single(feed.Series("semdis.cache.writes"));
    }

    private static async Task AskAsync(DashboardApp app, string text)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        ISemdisScopedCache cache = app.Services.GetRequiredService<ISemdisCache>().ForScope(new SemdisScope
        {
            TenantId = text + "-tenant",
            AuthorizationScope = text + "-role",
            KnowledgeRevision = text + "-revision",
            RequestContext = text + "-context",
        });
        await cache.GetAsync(text + " question", ct);
        await cache.SetAsync(text + " question", new(text + " answer"), new() { Tags = [text + "-tag"] }, ct);
    }

    [GeneratedRegex(@"(?<=[:,\[])-?\d[\d.eE+-]*(?=[,\]}])", RegexOptions.None, matchTimeoutMilliseconds: 2000)]
    private static partial Regex JsonNumber();

    [GeneratedRegex("<script type=\"module\">(?<text>.*?)</script>", RegexOptions.Singleline | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 2000)]
    private static partial Regex Script();

    [GeneratedRegex("<style>(?<text>.*?)</style>", RegexOptions.Singleline | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 2000)]
    private static partial Regex Style();
}
