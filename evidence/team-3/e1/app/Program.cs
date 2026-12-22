using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Matching;
using Semdis.Extensions.AI;
using Semdis.Extensions.AI.Interfaces;
using Semdis.Extensions.AI.Observation;
using Semdis.Extensions.AI.Options;
using Semdis.Extensions.AI.Verification;

const string Stored = "How do I reset my password?";
const string Asked = "I forgot my password, how do I change it?";

// Everything an application can see about the second (would-hit) request.
async Task Run(SemdisChatMode mode, bool captureText, bool guardWorkaround = false)
{
    var seen = new ConcurrentQueue<string>();
    var outcomes = new List<ChatCacheOutcome>();
    var verifier = new Verifier();
    var guard = new RecordingGuard();
    using var listener = new ActivityListener
    {
        ShouldListenTo = s => s.Name == "Semdis",
        Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
        ActivityStopped = a => { foreach (var t in a.TagObjects) seen.Enqueue($"tag {t.Key}={t.Value}"); },
    };
    ActivitySource.AddActivityListener(listener);
    var services = new ServiceCollection();
    services.AddLogging(l => l.SetMinimumLevel(LogLevel.Trace).AddProvider(new Capture(seen)));
    services.AddSemdis().AddCache("faq", c =>
    {
        c.Configure(o => o.SimilarityThreshold = 0.9f).UseEmbeddingGenerator(new Embedder());
        if (guardWorkaround) c.UseMatchGuard(_ => guard);
    });
    services.AddSemdisChat("faq", configure: chat =>
    {
        chat.UseSingleTenantScope("public", "kb-1")
            .Configure(o => { o.Mode = mode; o.CaptureText = captureText; })
            .AddObserver(new Collect(outcomes));
        if (mode == SemdisChatMode.Serve) chat.UseHitVerifier(verifier);
    });
    services.AddChatClient(new Fake()).UseSemdis("faq");
    await using var sp = services.BuildServiceProvider();
    var client = sp.GetRequiredService<IChatClient>();
    var options = new ChatOptions { Temperature = 0 };
    await client.GetResponseAsync(Stored, options);
    await Task.Delay(100);
    while (seen.TryDequeue(out _)) { }
    await client.GetResponseAsync(Asked, options);
    await Task.Delay(100);

    ChatCacheOutcome last = outcomes[^1];
    Console.WriteLine($"-- mode={mode} CaptureText={captureText}: outcome {last.Kind}, similarity {last.Similarity:F2}");
    foreach (var p in typeof(ChatCacheOutcome).GetProperties())
        if (p.Name is "Question" or "MatchedQuestion" or "MatchedEntryId")
            Console.WriteLine($"   outcome.{p.Name} = {p.GetValue(last) ?? "null"}");
    bool inOutcome = typeof(ChatCacheOutcome).GetProperties().Any(p => p.GetValue(last) is string s && s.Contains(Stored));
    Console.WriteLine($"   stored question visible in: outcome={inOutcome}, logs/tags({seen.Count} lines)={seen.Any(s => s.Contains(Stored))}");
    if (mode == SemdisChatMode.Serve) Console.WriteLine($"   hit verifier received CachedQuestion = {verifier.Seen ?? "null"}");
    if (guardWorkaround) Console.WriteLine($"   workaround, IMatchGuard map[MatchedEntryId] = {guard.Map.GetValueOrDefault(last.MatchedEntryId ?? default) ?? "null"}");
}

if (args.Contains("fixed"))
{
    await Run(SemdisChatMode.Observe, captureText: true);
    await Run(SemdisChatMode.Observe, captureText: false);
}
else
{
    await Run(SemdisChatMode.Observe, captureText: true);
    if (args.Contains("controls"))
    {
        await Run(SemdisChatMode.Serve, captureText: true);
        await Run(SemdisChatMode.Observe, captureText: true, guardWorkaround: true);
    }
}

sealed class Collect(List<ChatCacheOutcome> list) : ISemdisChatObserver { public void OnOutcome(in ChatCacheOutcome o) => list.Add(o); }
sealed class Verifier : IChatHitVerifier
{
    public string? Seen;
    public ValueTask<ChatHitVerdict> VerifyAsync(ChatHitCandidate c, CancellationToken ct) { Seen = c.CachedQuestion; return new(ChatHitVerdict.Accept); }
}
sealed class RecordingGuard : IMatchGuard
{
    public readonly ConcurrentDictionary<Guid, string> Map = new();
    public bool Accept(in MatchCandidate c) { Map[c.Entry.Id] = c.Entry.Question; return true; }
}
sealed class Capture(ConcurrentQueue<string> q) : ILoggerProvider, ILogger
{
    public ILogger CreateLogger(string name) => this;
    public IDisposable? BeginScope<TState>(TState s) where TState : notnull => null;
    public bool IsEnabled(LogLevel l) => true;
    public void Log<TState>(LogLevel l, EventId id, TState s, Exception? e, Func<TState, Exception?, string> f) => q.Enqueue(f(s, e));
    public void Dispose() { }
}
// Fake model and embedder: no network, no key.
sealed class Embedder : IEmbeddingGenerator<string, Embedding<float>>
{
    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> v, EmbeddingGenerationOptions? o = null, CancellationToken ct = default) =>
        Task.FromResult(new GeneratedEmbeddings<Embedding<float>>(v.Select(t => new Embedding<float>(new float[] { 1, t == Stored() ? 0 : 0.3f }))));
    static string Stored() => "How do I reset my password?";
    public object? GetService(Type t, object? k = null) => t == typeof(EmbeddingGeneratorMetadata) ? new EmbeddingGeneratorMetadata("toy", null, "toy-2d", 2) : null;
    public void Dispose() { }
}
sealed class Fake : IChatClient
{
    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> m, ChatOptions? o = null, CancellationToken ct = default) =>
        Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "Use the link.")) { FinishReason = ChatFinishReason.Stop });
    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> m, ChatOptions? o = null, CancellationToken ct = default) => throw new NotSupportedException();
    public object? GetService(Type t, object? k = null) => t == typeof(ChatClientMetadata) ? new ChatClientMetadata("fake", null, "fake-model") : null;
    public void Dispose() { }
}
