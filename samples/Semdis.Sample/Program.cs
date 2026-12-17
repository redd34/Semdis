using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.InMemory.Eviction;
using Semdis.Sample;

var services = new ServiceCollection();
services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(new SampleGenerator());
services.AddSemdis()
    .ConfigureDefaults(o => o.TimeToLive = TimeSpan.FromHours(6))
    .AddCache("faq", c => c.Configure(o => o.SimilarityThreshold = 0.9f))
    .AddCache("docs", c => c
        .Configure(o => o.SimilarityThreshold = 0.8f)
        .UseEvictionPolicy(_ => new ClockEvictionPolicy())); // any IEvictionPolicy goes here

using ServiceProvider sp = services.BuildServiceProvider();
ISemdisCache faq = sp.GetRequiredKeyedService<ISemdisCache>("faq");
ISemdisScopedCache cache = faq.ForScope(new SemdisScope { TenantId = "contoso", AuthorizationScope = "public", KnowledgeRevision = "kb-1", RequestContext = "demo" });

CachedResponse a = await cache.GetOrCreateAsync("how do i return an item", 0, (_, _) => new ValueTask<CachedResponse>(new CachedResponse("Use the portal"))).ConfigureAwait(false);
CacheLookupResult b = await cache.GetAsync("how do i return an item").ConfigureAwait(false);
CacheLookupResult c = await cache.GetAsync("return an item how do i").ConfigureAwait(false);
Console.WriteLine($"{a.Text} | exact={b.MatchKind} | similar={c.MatchKind} {c.Similarity:F2} | caches={string.Join(",", sp.GetRequiredService<ISemdisCacheProvider>().Names)}");

