using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;

namespace Semdis.Dashboard.Tests;

/// <summary>A web app with the dashboard and one cache, on an in-process server that lets a test choose the remote address and host name.</summary>
internal sealed class DashboardApp : IAsyncDisposable
{
    private readonly WebApplication _app;

    private DashboardApp(WebApplication app, FakeLogCollector logs) => (_app, Logs) = (app, logs);

    public FakeLogCollector Logs { get; }

    public IServiceProvider Services => _app.Services;

    public static async Task<DashboardApp> StartAsync(
        string environment = "Development",
        Action<SemdisDashboardOptions>? configure = null,
        Action<IServiceCollection>? services = null,
        Action<WebApplication>? map = null,
        string cacheName = "faq")
    {
        WebApplicationBuilder builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { EnvironmentName = environment });
        var logs = new FakeLogCollector();
        builder.WebHost.UseTestServer();
        builder.Logging.AddProvider(new FakeLoggerProvider(logs));
        builder.Services.AddRoutingCore();
        builder.Services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(new LetterEmbeddings());
        builder.Services.AddSemdisDashboard(configure);
        builder.Services.AddSemdis().ConfigureDefaults(o => o.SimilarityThreshold = 0.99f).AddCache(cacheName);
        services?.Invoke(builder.Services);
        WebApplication app = builder.Build();
        app.UseRouting();
        (map ?? (static a => a.MapSemdisDashboard()))(app);
        await app.StartAsync(TestContext.Current.CancellationToken);
        return new DashboardApp(app, logs);
    }

    public async Task<(HttpContext Context, string Body)> GetAsync(string path, string? remote = "127.0.0.1", string host = "localhost:5000", (string Name, string Value)[]? headers = null)
    {
        HttpContext context = await _app.GetTestServer().SendAsync(
            c =>
            {
                c.Request.Method = HttpMethods.Get;
                c.Request.Path = path;
                c.Request.Host = new HostString(host);
                foreach ((string name, string value) in headers ?? [])
                {
                    c.Request.Headers[name] = value;
                }

                c.Connection.RemoteIpAddress = remote is null ? null : IPAddress.Parse(remote);
            },
            TestContext.Current.CancellationToken);
        using var reader = new StreamReader(context.Response.Body);
        return (context, await reader.ReadToEndAsync(TestContext.Current.CancellationToken));
    }

    public async Task<JsonElement> GetFeedAsync() => JsonElement.Parse((await GetAsync("/semdis/feed")).Body);

    public Task StopAsync() => _app.StopAsync(TestContext.Current.CancellationToken);

    public ValueTask DisposeAsync() => _app.DisposeAsync();

    /// <summary>One dimension per letter, so different questions get different vectors.</summary>
    private sealed class LetterEmbeddings : IEmbeddingGenerator<string, Embedding<float>>
    {
        public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new GeneratedEmbeddings<Embedding<float>>(values.Select(static value =>
            {
                float[] vector = new float[128];
                foreach (char letter in value)
                {
                    vector[letter % 128]++;
                }

                return new Embedding<float>(vector);
            })));

        public object? GetService(Type serviceType, object? serviceKey = null) =>
            serviceType == typeof(EmbeddingGeneratorMetadata) ? new EmbeddingGeneratorMetadata("letters", null, "letters", 128) : null;

        public void Dispose()
        {
        }
    }
}
