// Spike: an OpenAI-compatible gateway made only of public Semdis APIs.
// An app in any language changes its base URL and nothing else. Observe mode (the default) only measures.
using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Semdis;
using Semdis.Extensions.AI;
using Semdis.Extensions.AI.Interfaces;
using Semdis.Extensions.AI.Observation;
using Semdis.Extensions.AI.Options;
using Semdis.Extensions.AI.Scoping;

var builder = WebApplication.CreateSlimBuilder(args);
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Logging.AddFilter("Microsoft.Hosting.Lifetime", LogLevel.Information);
builder.Services.AddHttpContextAccessor();
var app = builder.Build();
var http = app.Services.GetRequiredService<IHttpContextAccessor>();

// The tenant comes from the key the gateway issued, never from anything the caller writes in the body.
var tenants = new Dictionary<string, string> { ["sk-team-a"] = "team-a", ["sk-team-b"] = "team-b" };
var mode = app.Configuration["mode"] == "Serve" ? SemdisChatMode.Serve : SemdisChatMode.Observe;
var upstream = new FakeUpstream();   // a real gateway wraps any IChatClient here (OpenAI, Azure OpenAI, Ollama, ...)
var stats = new Stats(http);

IChatClient pipeline = upstream.AsBuilder()
    .UseSemdis(SemdisCache.Create(new WordEmbedder(), threshold: 0.9f), c =>
    {
        c.Configure(o => { o.Mode = mode; o.ConcurrentProbe = false; });
        c.UseScopeResolver((_, _) => new ValueTask<ChatScopeResolution>(
            http.HttpContext?.Items["tenant"] is string t ? ChatScopeResolution.Resolved(t, "default", "kb-1") : ChatScopeResolution.Unresolved("no_tenant")));
        c.AddObserver(stats);
    })
    .Build();

app.Use(async (ctx, next) =>
{
    string key = ctx.Request.Headers.Authorization.ToString().Replace("Bearer ", "");
    if (!tenants.TryGetValue(key, out var tenant)) { ctx.Response.StatusCode = 401; return; }
    ctx.Items["tenant"] = tenant;
    await next();
});

app.MapGet("/stats", () => Results.Json(new { mode = mode.ToString(), upstreamCalls = upstream.Calls, outcomes = stats.For((string)http.HttpContext!.Items["tenant"]!) }));

app.MapPost("/v1/chat/completions", async (HttpContext ctx) =>
{
    using var doc = await JsonDocument.ParseAsync(ctx.Request.Body);
    var (messages, options, stream) = OpenAiWire.Read(doc.RootElement);
    string id = "chatcmpl-" + Guid.NewGuid().ToString("N");

    if (!stream)
    {
        var response = await pipeline.GetResponseAsync(messages, options, ctx.RequestAborted);
        ctx.Response.Headers["x-semdis"] = ctx.Items["outcome"] as string ?? "unknown";
        await ctx.Response.WriteAsJsonAsync(new Dictionary<string, object?>
        {
            ["id"] = id, ["object"] = "chat.completion", ["created"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(), ["model"] = options.ModelId,
            ["choices"] = new[] { new { index = 0, finish_reason = "stop", message = new { role = "assistant", content = response.Text } } },
        });
        return;
    }

    ctx.Response.ContentType = "text/event-stream";
    async Task Chunk(object delta, string? finish)
    {
        var chunk = new { id, @object = "chat.completion.chunk", created = DateTimeOffset.UtcNow.ToUnixTimeSeconds(), model = options.ModelId, choices = new[] { new { index = 0, delta, finish_reason = finish } } };
        await ctx.Response.WriteAsync($"data: {JsonSerializer.Serialize(chunk)}\n\n", ctx.RequestAborted);
        await ctx.Response.Body.FlushAsync(ctx.RequestAborted);
    }
    await foreach (var update in pipeline.GetStreamingResponseAsync(messages, options, ctx.RequestAborted))
    {
        await Chunk(new { content = update.Text }, null);
    }
    await Chunk(new { }, "stop");
    await ctx.Response.WriteAsync("data: [DONE]\n\n", ctx.RequestAborted);
});

app.Run();

static class OpenAiWire
{
    // Only these fields are translated. Anything else is marked so that Semdis's own rule for unknown
    // properties bypasses the cache: a field the gateway does not understand can never produce a hit.
    private static readonly HashSet<string> Translated = ["model", "messages", "temperature", "top_p", "max_tokens", "max_completion_tokens", "seed", "stream", "stream_options"];

    public static (List<ChatMessage>, ChatOptions, bool) Read(JsonElement body)
    {
        var options = new ChatOptions { ModelId = body.GetProperty("model").GetString() };
        void Unknown(string name) => (options.AdditionalProperties ??= [])["openai." + name] = true;
        foreach (var field in body.EnumerateObject())
        {
            if (!Translated.Contains(field.Name)) { Unknown(field.Name); }
        }
        if (body.TryGetProperty("temperature", out var t)) { options.Temperature = t.GetSingle(); }
        if (body.TryGetProperty("top_p", out var p)) { options.TopP = p.GetSingle(); }
        if (body.TryGetProperty("max_tokens", out var m) || body.TryGetProperty("max_completion_tokens", out m)) { options.MaxOutputTokens = m.GetInt32(); }
        if (body.TryGetProperty("seed", out var s)) { options.Seed = s.GetInt64(); }

        var messages = new List<ChatMessage>();
        foreach (var item in body.GetProperty("messages").EnumerateArray())
        {
            foreach (var field in item.EnumerateObject())
            {
                if (field.Name is not ("role" or "content")) { Unknown("message." + field.Name); }
            }
            var content = item.GetProperty("content");
            if (content.ValueKind != JsonValueKind.String) { Unknown("message.content_parts"); }
            messages.Add(new ChatMessage(new ChatRole(item.GetProperty("role").GetString()!), content.ValueKind == JsonValueKind.String ? content.GetString() : content.GetRawText()));
        }
        return (messages, options, body.TryGetProperty("stream", out var st) && st.GetBoolean());
    }
}

sealed class Stats(IHttpContextAccessor http) : ISemdisChatObserver
{
    private readonly ConcurrentDictionary<(string, string), int> _counts = new();

    public void OnOutcome(in ChatCacheOutcome o)
    {
        string name = o.BypassReason is { } r ? "Bypassed:" + r : o.Kind.ToString();
        if (http.HttpContext is { } ctx)
        {
            ctx.Items["outcome"] = name;
            _counts.AddOrUpdate(((string)ctx.Items["tenant"]!, name), 1, (_, n) => n + 1);
        }
    }

    public SortedDictionary<string, int> For(string tenant) => new(_counts.Where(c => c.Key.Item1 == tenant).ToDictionary(c => c.Key.Item2, c => c.Value));
}

sealed class FakeUpstream : IChatClient
{
    public int Calls;
    private string Answer(IEnumerable<ChatMessage> m) => $"upstream answer #{Interlocked.Increment(ref Calls)} to: {m.Last().Text}";

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> m, ChatOptions? o = null, CancellationToken ct = default) =>
        Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, Answer(m))) { FinishReason = ChatFinishReason.Stop });

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> m, ChatOptions? o = null, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        await Task.Yield();
        yield return new ChatResponseUpdate(ChatRole.Assistant, Answer(m)) { FinishReason = ChatFinishReason.Stop };
    }

    public object? GetService(Type t, object? k = null) => t == typeof(ChatClientMetadata) ? new ChatClientMetadata("fake-upstream", new Uri("http://upstream.invalid")) : t.IsInstanceOfType(this) ? this : null;
    public void Dispose() { }
}

// Toy embedder: one dimension per known word, so "reset my password" rewordings score high. A real gateway takes any IEmbeddingGenerator.
sealed class WordEmbedder : IEmbeddingGenerator<string, Embedding<float>>
{
    private static readonly string[] Words = ["reset", "password", "refund", "window", "office", "hours"];

    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? o = null, CancellationToken ct = default) =>
        Task.FromResult(new GeneratedEmbeddings<Embedding<float>>(values.Select(v =>
        {
            var a = new float[Words.Length + 1];
            foreach (var w in v.ToLowerInvariant().Split([' ', '?', '.', ','], StringSplitOptions.RemoveEmptyEntries))
            {
                int i = Array.IndexOf(Words, w);
                if (i >= 0) { a[i] = 1; }
            }
            if (a.All(x => x == 0)) { a[^1] = 1; }
            return new Embedding<float>(a);
        }).ToList()));

    public object? GetService(Type t, object? k = null) => t == typeof(EmbeddingGeneratorMetadata) ? new EmbeddingGeneratorMetadata("words", null, "words-7", Words.Length + 1) : null;
    public void Dispose() { }
}
