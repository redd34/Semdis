// Repro: an answer cached by the chat middleware cannot be removed through the public cache API.
// The docs say to remove entries with RemoveByTagAsync or InvalidateScopeAsync (docs/guides/privacy-and-isolation.md).
using Microsoft.Extensions.AI;
using Semdis;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.Extensions.AI;
using Semdis.Extensions.AI.Interfaces;
using Semdis.Extensions.AI.Observation;
using Semdis.Extensions.AI.Options;
using Semdis.InMemory;

var model = new FakeModel();
var seen = new LastOutcome();
ISemdisCache cache = SemdisCache.Create(new FakeEmbedder(), threshold: 0.9f);
IChatClient chat = model.AsBuilder().UseSemdis(cache, c =>
{
    c.Configure(o => { o.Mode = SemdisChatMode.Serve; o.ConcurrentProbe = false; });
    c.UseSingleTenantScope(authorizationScope: "public", knowledgeRevision: "kb-1", tenantId: "contoso");
    c.AddObserver(seen);
}).Build();
var options = new ChatOptions { Temperature = 0 };
async Task<string> Ask() => (await chat.GetResponseAsync("What does the Pro plan cost?", options)).Text;

Console.WriteLine("Control: an entry stored through the cache API can be removed by tag");
var mine = cache.ForScope(new SemdisScope { TenantId = "contoso", AuthorizationScope = "public", KnowledgeRevision = "kb-1", RequestContext = "faq:v1" });
await mine.SetAsync("direct question", new CachedResponse("direct answer"), new CacheEntryOptions { Tags = ["doc:pricing"] });
int controlRemoved = await mine.RemoveByTagAsync("doc:pricing");
Console.WriteLine($"  RemoveByTagAsync(\"doc:pricing\") removed {controlRemoved}");

Console.WriteLine("\nChat middleware, Serve mode");
Console.WriteLine($"  first ask : {await Ask()}");
Console.WriteLine($"  second ask: {await Ask()}   ({seen.Outcome.Kind})");
Guid id = seen.Outcome.MatchedEntryId!.Value;
Console.WriteLine("\nThe answer is wrong. The application now tries to remove it.");

// Everything the app knows: its tenant, permission scope and revision. The fourth part, RequestContext,
// is a SHA-256 fingerprint the middleware computes and does not report anywhere.
int removedByTag = 0, removedByScope = 0; bool removedById = false;
foreach (string guess in new[] { "default", "chat", "semdis" })
{
    var scope = cache.ForScope(new SemdisScope { TenantId = "contoso", AuthorizationScope = "public", KnowledgeRevision = "kb-1", RequestContext = guess });
    removedByTag += await scope.RemoveByTagAsync("semdis:serve");
    removedById |= await scope.RemoveAsync(id);
    removedByScope += await scope.InvalidateScopeAsync();
}
Console.WriteLine($"  RemoveByTagAsync(\"semdis:serve\") removed {removedByTag}");
Console.WriteLine($"  RemoveAsync(entry id from the observer) returned {removedById}");
Console.WriteLine($"  InvalidateScopeAsync removed {removedByScope}");
string after = await Ask();
Console.WriteLine($"  third ask : {after}   ({seen.Outcome.Kind})");
Console.WriteLine($"  ChatCacheOutcome members with a scope or fingerprint: {string.Join(", ", typeof(ChatCacheOutcome).GetProperties().Select(p => p.Name).Where(n => n.Contains("Scope") || n.Contains("Context") || n.Contains("Fingerprint"))) switch { "" => "none", var s => s }}");
var served = await chat.GetResponseAsync("What does the Pro plan cost?", options);
Console.WriteLine($"  served response properties: {string.Join(", ", served.AdditionalProperties!.Keys)}   (no entry id, no scope)");

Console.WriteLine("\nWorkaround that exists for the in-memory store only (store-wide admin method, not on ISemdisStore)");
bool forced = ((InMemoryStore)((ISemdisCacheEngine)cache).Store).Remove(id);
Console.WriteLine($"  InMemoryStore.Remove(id) returned {forced}; next ask: {await Ask()}");


Console.WriteLine("\nWorkaround on any store, and the control that shows the rest of the scope above is right: wrap the fingerprinter and record every fingerprint");
var recorder = new RecordingFingerprinter();
IChatClient recorded = model.AsBuilder().UseSemdis(cache, c =>
{
    c.Configure(o => { o.Mode = SemdisChatMode.Serve; o.ConcurrentProbe = false; });
    c.UseSingleTenantScope(authorizationScope: "public", knowledgeRevision: "kb-1", tenantId: "contoso");
    c.UseFingerprinter(recorder);
}).Build();
await recorded.GetResponseAsync("What does the Pro plan cost?", options);
int viaRecorder = 0;
foreach (string context in recorder.Seen)
{
    viaRecorder += await cache.ForScope(new SemdisScope { TenantId = "contoso", AuthorizationScope = "public", KnowledgeRevision = "kb-1", RequestContext = context }).InvalidateScopeAsync();
}
Console.WriteLine($"  recorded {recorder.Seen.Count} fingerprint(s), InvalidateScopeAsync removed {viaRecorder}. The record is per process and lost on restart.");

bool reproduced = controlRemoved == 1 && removedByTag == 0 && !removedById && removedByScope == 0 && after == "answer #1" && forced && viaRecorder == 1;
Console.WriteLine();
Console.WriteLine(reproduced ? "RESULT: REPRODUCED" : "RESULT: NOT REPRODUCED");

sealed class RecordingFingerprinter : IChatRequestFingerprinter
{
    private readonly Semdis.Extensions.AI.Fingerprinting.Sha256ChatRequestFingerprinter _inner = new();
    public HashSet<string> Seen { get; } = [];
    public int Version => _inner.Version;
    public bool TryCompute(Semdis.Extensions.AI.Eligibility.ChatRequestView view, Semdis.Abstractions.Embeddings.EmbedderIdentity embedder, out Semdis.Extensions.AI.Fingerprinting.ChatFingerprint fingerprint)
    {
        bool ok = _inner.TryCompute(view, embedder, out fingerprint);
        if (ok) { Seen.Add(fingerprint.Value); }
        return ok;
    }
}

sealed class LastOutcome : ISemdisChatObserver
{
    public ChatCacheOutcome Outcome;
    public void OnOutcome(in ChatCacheOutcome o) => Outcome = o;
}

sealed class FakeModel : IChatClient
{
    private int _calls;
    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> m, ChatOptions? o = null, CancellationToken ct = default) =>
        Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, $"answer #{++_calls}")) { FinishReason = ChatFinishReason.Stop });
    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> m, ChatOptions? o = null, CancellationToken ct = default) => throw new NotSupportedException();
    public object? GetService(Type t, object? k = null) => t == typeof(ChatClientMetadata) ? new ChatClientMetadata("fake", null, "fake-model") : t.IsInstanceOfType(this) ? this : null;
    public void Dispose() { }
}

sealed class FakeEmbedder : IEmbeddingGenerator<string, Embedding<float>>
{
    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? o = null, CancellationToken ct = default) =>
        Task.FromResult(new GeneratedEmbeddings<Embedding<float>>(values.Select(_ => new Embedding<float>(new float[] { 1, 0 })).ToList()));
    public object? GetService(Type t, object? k = null) => t == typeof(EmbeddingGeneratorMetadata) ? new EmbeddingGeneratorMetadata("fake", null, "fake-2", 2) : null;
    public void Dispose() { }
}
