using System.Diagnostics;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Semdis;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.Extensions.AI.Options;
using Semdis.InMemory.Eviction;
using Semdis.Sample;

var services = new ServiceCollection();
services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(new SampleGenerator());
services.AddSemdis()
    .ConfigureDefaults(o => o.TimeToLive = TimeSpan.FromHours(6))
    .AddCache("faq", c => c.Configure(o => o.SimilarityThreshold = 0.9f))
    .AddCache("docs", c => c
        .Configure(o => o.SimilarityThreshold = 0.8f)
        .UseEvictionPolicy(_ => new ClockEvictionPolicy())) // any IEvictionPolicy goes here
    .AddCache("support", c => c
        .Configure(o =>
        {
            o.SimilarityThreshold = 0.9f;
            o.Sources.Save = SemdisSourceContent.References; // the documents an answer came from, without their text
        })
        .UseSourcePolicy(_ => new TrustedSourcesOnly()))
    .AddCache("chat", c => c.Configure(o => o.SimilarityThreshold = 0.9f));

var savedTokens = new SavedTokens();

// A chat client that answers from the cache "chat" when it can, and calls the model when it cannot.
services.AddSemdisChat("chat", configure: chat => chat
    .UseSingleTenantScope("public", "kb-1")
    .AddObserver(savedTokens)
    .Configure(o =>
    {
        o.Mode = SemdisChatMode.Serve; // the default, Observe, only measures and always calls the model

        // The first request of a process also compiles the code, which can take longer than the short default deadlines. Then its answer would not be stored.
        var patient = TimeSpan.FromSeconds(5);
        o.Timeouts.ScopeResolution = patient;
        o.Timeouts.ExactLookup = patient;
        o.Timeouts.Embedding = patient;
        o.Timeouts.SemanticLookup = patient;
        o.Timeouts.Admission = patient;
        o.Timeouts.TotalPreProviderBudget = TimeSpan.FromSeconds(20);
    }));
using var model = new SampleChatClient();
services.AddChatClient(model).UseSemdis("chat");

using ServiceProvider sp = services.BuildServiceProvider();
ISemdisCache faq = sp.GetRequiredKeyedService<ISemdisCache>("faq");
ISemdisScopedCache cache = faq.ForScope(new SemdisScope { TenantId = "contoso", AuthorizationScope = "public", KnowledgeRevision = "kb-1", RequestContext = "demo" });

CachedResponse a = await cache.GetOrCreateAsync("how do i return an item", 0, (_, _) => new ValueTask<CachedResponse>(new CachedResponse("Use the portal"))).ConfigureAwait(false);
CacheLookupResult b = await cache.GetAsync("how do i return an item").ConfigureAwait(false);
CacheLookupResult c = await cache.GetAsync("return an item how do i").ConfigureAwait(false);
Console.WriteLine($"{a.Text} | exact={b.MatchKind} | similar={c.MatchKind} {c.Similarity:F2} | caches={string.Join(",", sp.GetRequiredService<ISemdisCacheProvider>().Names)}");

// Answers with the documents they came from. When a document changes, every answer of this scope that used it goes.
ISemdisScopedCache support = sp.GetRequiredKeyedService<ISemdisCache>("support").ForScope(new SemdisScope { TenantId = "contoso", AuthorizationScope = "public", KnowledgeRevision = "kb-1", RequestContext = "demo" });
await support.SetAsync("how do i return an item", new CachedResponse("Use the portal", [new CachedSource("kb/returns.md") { Title = "Returns", Version = "7" }])).ConfigureAwait(false);
CacheEntry? unreviewed = await support.SetAsync("what is the best shop", new CachedResponse("Ours", [new CachedSource("forum/post-1")])).ConfigureAwait(false);
CacheLookupResult d = await support.GetAsync("return an item how do i").ConfigureAwait(false);
int removed = await support.RemoveBySourceAsync("kb/returns.md").ConfigureAwait(false);
Console.WriteLine($"{d.Entry?.Response.Text} | from={d.Entry?.Response.Sources[0].Title} | unreviewed cached={unreviewed is not null} | removed={removed}");

// The same question in other words. The model is called once, and the second answer comes from the cache.
// The sample embedder only counts words, so another word order always matches. A real embedding model scores it a little lower.
IChatClient chat = sp.GetRequiredService<IChatClient>();
TimeSpan first = await AskAsync("how do i return an item").ConfigureAwait(false);
TimeSpan second = await AskAsync("return an item how do i").ConfigureAwait(false);
Console.WriteLine($"saved: {2 - model.Calls} model call, {(first - second).TotalMilliseconds:F0} ms, {savedTokens.Total} tokens");

async Task<TimeSpan> AskAsync(string question)
{
    long start = Stopwatch.GetTimestamp();

    // A request without a temperature is not cached, because the model may be meant to answer differently each time.
    ChatResponse response = await chat.GetResponseAsync(question, new ChatOptions { Temperature = 0 }).ConfigureAwait(false);
    TimeSpan elapsed = Stopwatch.GetElapsedTime(start);
    Console.WriteLine($"chat: \"{question}\" -> {response.Text} ({elapsed.TotalMilliseconds:F0} ms, model calls so far: {model.Calls})");
    return elapsed;
}
