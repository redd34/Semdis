using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Semdis;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.InMemory;

bool ok = true;
var (embedder, questions) = await Model.LoadAsync(1500);
var memo = new Dictionary<string, Embedding<float>>(StringComparer.Ordinal);
foreach (string q in questions)
{
    memo[q] = (await embedder.GenerateAsync([q]))[0];
}

var generator = new Memo(memo, embedder.GetService(typeof(EmbeddingGeneratorMetadata))!);
var scope = new SemdisScope { TenantId = "contoso", AuthorizationScope = "public", KnowledgeRevision = "kb-1", RequestContext = "faq:v1" };

if (args.Contains("--measure"))
{
    await MeasureAsync();
    return 0;
}

// 1. A real app: the explain decorator, then the dashboard of PR 44. Traffic goes through the ordinary cache API.
var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
builder.Logging.ClearProviders();
builder.WebHost.UseUrls("http://127.0.0.1:0");
builder.Services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(generator);
builder.Services.AddSingleton<ISemdisStoreDecorator, ExplainMissesDecorator>(); // before the dashboard, so MeteredStore stays outside
builder.Services.AddSemdis().AddCache("faq", c => c.Configure(o => o.SimilarityThreshold = 0.90f));
builder.Services.AddSemdisDashboard();
var app = builder.Build();
app.MapSemdisDashboard();
await app.StartAsync();

int hitsAt90 = await RunAsync(app.Services.GetRequiredKeyedService<ISemdisCache>("faq"));
if (args.Contains("--serve")) // keeps the app up so you can open /semdis (apply change.patch first to see the panel)
{
    Console.WriteLine($"Open {app.Urls.First()}/semdis, stop with Ctrl+C.");
    await app.WaitForShutdownAsync();
    return 0;
}

using var http = new HttpClient();
JsonDocument feed = JsonDocument.Parse(await http.GetStringAsync(app.Urls.First() + "/semdis/feed"));
var rows = new List<(string Reason, string Band, long Count)>();
long semanticMisses = 0;
foreach (JsonElement metric in feed.RootElement.GetProperty("metrics").EnumerateArray())
{
    string name = metric.GetProperty("name").GetString()!;
    foreach (JsonElement series in metric.GetProperty("series").EnumerateArray())
    {
        JsonElement tags = series.GetProperty("tags");
        if (name == ExplainMissesStore.Instrument)
        {
            rows.Add((tags.GetProperty("semdis.reason").GetString()!,
                tags.TryGetProperty("semdis.similarity.band", out var b) ? b.GetString()! : "", (long)series.GetProperty("value").GetDouble()));
        }
        else if (name == "semdis.cache.lookups" && tags.GetProperty("semdis.stage").GetString() == "semantic" && tags.GetProperty("semdis.result").GetString() == "miss")
        {
            semanticMisses += (long)series.GetProperty("value").GetDouble();
        }
    }
}

await app.StopAsync();
Console.WriteLine($"{questions.Length} real questions (QQP, all-MiniLM-L6-v2) through one cache at threshold 0.90: {hitsAt90} hits.");
Console.WriteLine("Read back from the dashboard feed, /semdis/feed, instrument semdis.cache.misses:");
foreach (var row in rows.OrderBy(r => r.Reason).ThenByDescending(r => r.Band))
{
    Console.WriteLine($"  {row.Reason,-16} {row.Band,-12} {row.Count,5}");
}

long explained = rows.Sum(r => r.Count);
Console.WriteLine($"  explained {explained} misses; the feed's own semantic miss count is {semanticMisses} (the second search is not counted as a lookup).");
ok &= explained == semanticMisses && explained > 0;

// 2. Attack the what-if: predict from the bands, then really run the same traffic at the lower threshold.
Console.WriteLine();
Console.WriteLine("What a lower threshold would have found: prediction from the 0.90 run against a real rerun.");
Console.WriteLine("  threshold  predicted hits  real hits at that threshold");
foreach (float lower in new[] { 0.86f, 0.80f })
{
    long extra = rows.Where(r => r.Reason == "below_threshold" && r.Band != "under 0.70"
        && float.Parse(r.Band.AsSpan(0, 4), System.Globalization.CultureInfo.InvariantCulture) >= lower - 0.001f).Sum(r => r.Count);
    int real = await RunAsync(SemdisCache.Create(generator, lower));
    Console.WriteLine($"  {lower:0.00}       {hitsAt90 + extra,14}  {real,6}");
    ok &= extra > 0 && real > hitsAt90;
}

Console.WriteLine("  The prediction is an upper bound here: at a lower threshold some of those questions are not stored.");

// 3. The other two reasons.
Console.WriteLine();
var store = new ExplainMissesStore(new InMemoryStore(new InMemoryStoreOptions { SimilarityThreshold = 0.9f, TimeToLive = TimeSpan.FromMilliseconds(1) }), "reasons");
var seen = new List<string>();
using var listener = new System.Diagnostics.Metrics.MeterListener();
listener.InstrumentPublished = (i, l) => { if (i.Name == ExplainMissesStore.Instrument) l.EnableMeasurementEvents(i); };
listener.SetMeasurementEventCallback<long>((_, _, tags, _) => { foreach (var t in tags) if (t.Key == "semdis.reason") seen.Add((string)t.Value!); });
listener.Start();
CacheScope bound = scope.Bind(Vectors.Identity);
await store.FindSimilarAsync(bound, Vectors.At(0));
await store.TryStoreAsync(bound, "q", new CachedResponse("a"), Vectors.At(0));
await Task.Delay(20);
await store.FindSimilarAsync(bound, Vectors.At(0));
Console.WriteLine($"Lookup in a scope never written: {seen[0]}. Same question after its entry expired: {seen[1]}.");
ok &= seen is ["empty_scope", "not_found"];

// 4. The cost of doing this from outside the engine: the second search marks its best entry as used.
Console.WriteLine();
Console.WriteLine("Side effect on a full cache (MaxEntries 3; entries A, B, C; one near miss of A; then D is stored):");
foreach (bool explain in new[] { false, true })
{
    var inner = new InMemoryStore(new InMemoryStoreOptions { SimilarityThreshold = 0.99f, MaxEntries = 3 });
    ISemdisStore s = explain ? new ExplainMissesStore(inner, "evict") : inner;
    CacheScope cs = scope.Bind(Vectors.Identity);
    foreach (var (name, angle) in new[] { ("A", 0), ("B", 90), ("C", 180) })
    {
        await s.TryStoreAsync(cs, name, new CachedResponse(name), Vectors.At(angle));
    }

    await s.FindSimilarAsync(cs, Vectors.At(20)); // 0.94 to A: a miss at 0.99
    await s.TryStoreAsync(cs, "D", new CachedResponse("D"), Vectors.At(270));
    var left = new List<string>();
    foreach (string name in new[] { "A", "B", "C" })
    {
        if ((await inner.FindExactAsync(cs, name)).IsHit) left.Add(name);
    }

    Console.WriteLine($"  explain {(explain ? "on " : "off")}: kept {string.Join(", ", left)}, D");
    ok &= explain ? !left.Contains("B") : !left.Contains("A");
}

Console.WriteLine("  So a bounded cache needs a read that does not mark: a small engine addition (ADR 0007 decision).");
Console.WriteLine(ok ? "RESULT: SPIKE WORKS" : "RESULT: SPIKE FAILS");
return ok ? 0 : 1;

async Task<int> RunAsync(ISemdisCache cache)
{
    ISemdisScopedCache scoped = cache.ForScope(scope);
    int hits = 0;
    foreach (string q in questions)
    {
        if ((await scoped.GetAsync(q)).IsHit) hits++;
        else await scoped.SetAsync(q, new CachedResponse("a"));
    }

    return hits;
}

// Run alone on an idle machine: ./run.sh --measure
async Task MeasureAsync()
{
    var inner = new InMemoryStore(new InMemoryStoreOptions { SimilarityThreshold = 0.999f });
    var explaining = new ExplainMissesStore(inner, "measure");
    CacheScope cs = scope.Bind(Vectors.Identity);
    var random = new Random(1);
    for (int i = 0; i < 100_000; i++)
    {
        await explaining.TryStoreAsync(cs, "q" + i, new CachedResponse("a"), Vectors.At(random.Next(0, 360000) / 1000.0));
    }

    float[] probe = Vectors.At(12.3456);
    foreach (ISemdisStore s in new ISemdisStore[] { inner, explaining, inner, explaining })
    {
        var watch = Stopwatch.StartNew();
        for (int i = 0; i < 500; i++) await s.FindSimilarAsync(cs, probe, 1f);
        Console.WriteLine($"{s.GetType().Name,-20} {watch.Elapsed.TotalMilliseconds / 500:F4} ms per missed lookup (100,000 entries, 384 dimensions)");
    }
}

sealed class Memo(Dictionary<string, Embedding<float>> memo, object metadata) : IEmbeddingGenerator<string, Embedding<float>>
{
    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default) =>
        Task.FromResult(new GeneratedEmbeddings<Embedding<float>>(values.Select(v => memo[v])));
    public object? GetService(Type serviceType, object? serviceKey = null) => serviceType == typeof(EmbeddingGeneratorMetadata) ? metadata : null;
    public void Dispose() { }
}

static class Vectors
{
    public static readonly Semdis.Abstractions.Embeddings.EmbedderIdentity Identity = new("toy", 384);
    public static float[] At(double degrees)
    {
        var v = new float[384];
        v[0] = (float)Math.Cos(degrees * Math.PI / 180);
        v[1] = (float)Math.Sin(degrees * Math.PI / 180);
        return v;
    }
}
