using Microsoft.Extensions.AI;
using Semdis.DashboardSample;
using Semdis.DashboardSample.Constants;
using Semdis.Extensions.AI.Options;

// Run it, then open http://localhost:5210/semdis. All traffic is made up: no API key and no network.
WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>, MadeUpEmbedder>();
builder.Services.AddSemdis()
    .ConfigureDefaults(options => options.SimilarityThreshold = SampleConstants.Caches.Threshold)
    .AddCache(SampleConstants.Caches.Faq, cache => cache.Configure(options =>
    {
        options.Limits.MaxEntries = SampleConstants.Caches.FaqMaxEntries;
        options.Limits.MaxBytes = SampleConstants.Caches.FaqMaxBytes;
    }))
    .AddCache(SampleConstants.Caches.Search, cache => cache.Configure(options => options.Limits.MaxEntries = SampleConstants.Caches.SearchMaxEntries))
    .AddCache(SampleConstants.Caches.Chat);
builder.Services.AddSemdisChat(SampleConstants.Caches.Chat, configure: chat => chat
    .UseSingleTenantScope(SampleConstants.Scope.AuthorizationScope, SampleConstants.Scope.KnowledgeRevision)
    .Configure(options => options.Mode = SemdisChatMode.Serve));
builder.Services.AddChatClient(new MadeUpChatClient()).UseSemdis(SampleConstants.Caches.Chat);
builder.Services.AddHostedService<CacheTraffic>();
builder.Services.AddHostedService<ChatTraffic>();

builder.Services.AddSemdisDashboard(); // turns metrics on and registers the dashboard

WebApplication app = builder.Build();
app.MapSemdisDashboard(); // the page at /semdis, the feed at /semdis/feed
app.MapGet(SampleConstants.Routes.Root, () => Results.Redirect(SampleConstants.Routes.Dashboard));
await app.RunAsync().ConfigureAwait(false);
