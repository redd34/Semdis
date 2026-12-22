// What an application sees when it uses each of the stores that pass the kit, through the public facade only.
using KitGaps;
using Semdis;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Embeddings;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.Abstractions.Stores;

var scope = new SemdisScope { TenantId = "acme", AuthorizationScope = "public", KnowledgeRevision = "v1", RequestContext = "faq" };

foreach (Bug bug in new[] { Bug.None, Bug.ForgetsToNormalize })
{
    ISemdisScopedCache cache = Create(bug, new Clock()).ForScope(scope);
    await cache.SetAsync("How do I delete my account?", new CachedResponse("Account deletion is permanent. Click Delete."));
    CacheLookupResult r = await cache.GetAsync("What are your opening hours?"); // cosine 0.20, threshold 0.90
    Console.WriteLine($"[{bug}] opening hours question -> {(r.IsHit ? $"HIT similarity={r.Similarity:0.00} answer=\"{r.Entry.Response.Text}\"" : "miss")}");
}

foreach (Bug bug in new[] { Bug.None, Bug.UpsertKeepsOldTags })
{
    ISemdisScopedCache cache = Create(bug, new Clock()).ForScope(scope);
    await cache.SetAsync("Who is my contact?", new CachedResponse("Ask the help desk."), new CacheEntryOptions { Tags = ["doc:handbook"] });
    await cache.SetAsync("Who is my contact?", new CachedResponse("Ask Pat, +1 555 0100."), new CacheEntryOptions { Tags = ["user:pat"] });
    int removed = await cache.RemoveByTagAsync("user:pat"); // "forget this person"
    CacheLookupResult r = await cache.GetAsync("Who is my contact?");
    Console.WriteLine($"[{bug}] RemoveByTag(user:pat) removed {removed} -> {(r.IsHit ? $"still served: \"{r.Entry.Response.Text}\"" : "miss")}");
}

foreach (Bug bug in new[] { Bug.None, Bug.UpsertKeepsOldExpiry })
{
    var clock = new Clock();
    ISemdisScopedCache cache = Create(bug, clock).ForScope(scope);
    await cache.SetAsync("Is the sale on?", new CachedResponse("No."), new CacheEntryOptions { TimeToLive = TimeSpan.FromDays(30) });
    await cache.SetAsync("Is the sale on?", new CachedResponse("Yes, today only."), new CacheEntryOptions { TimeToLive = TimeSpan.FromHours(1) });
    clock.Now += TimeSpan.FromDays(2);
    CacheLookupResult r = await cache.GetAsync("Is the sale on?");
    Console.WriteLine($"[{bug}] two days after a 1 hour TTL -> {(r.IsHit ? $"still served: \"{r.Entry.Response.Text}\"" : "miss")}");
}

static SemdisCache Create(Bug bug, TimeProvider clock) => new("faq",
    new SampleStore(new StoreSettings(0.9f, Semdis.Abstractions.Matching.ExactMatchMode.Normalized, null, null, null, null), clock, bug),
    new FakeEmbedder());

// Like many real models, this one does not return unit-length vectors.
sealed class FakeEmbedder : IEmbedder
{
    public EmbedderIdentity Identity { get; } = new("fake", 2);

    public ValueTask<ReadOnlyMemory<float>> EmbedAsync(string text, CancellationToken cancellationToken = default) =>
        new(text.Contains("delete", StringComparison.Ordinal) ? new[] { 2f, 9.8f } : new[] { 1f, 0f }); // cosine 0.20
}

sealed class Clock : TimeProvider
{
    public DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => Now;
}
