using System.Diagnostics.Metrics;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Semdis.Extensions.AI;
using Semdis.Extensions.AI.Interfaces;
using Semdis.Extensions.AI.Observation;
using Semdis.Extensions.AI.Options;

bool ok = true;
var published = new SortedDictionary<string, long>(StringComparer.Ordinal);
using var listener = new MeterListener();
listener.InstrumentPublished = (i, l) => { if (i.Name == "semdis.chat.context.new_values") l.EnableMeasurementEvents(i); };
listener.SetMeasurementEventCallback<long>((_, value, tags, _) =>
{
    foreach (var t in tags) lock (published) published[(string)t.Value!] = published.GetValueOrDefault((string)t.Value!) + value;
});
listener.Start();

const string Fixed = "You answer questions about the Contoso help desk.";

// The same question 50 times. Only the request around it differs.
var control = await RunAsync("A. fixed system prompt", i => Fixed, i => 500);
var clock = await RunAsync("B. system prompt that carries the current time", i => $"{Fixed} The time is 2026-12-22T10:{i:00}:00Z.", i => 500);
var budget = await RunAsync("C. a token budget computed per request", i => Fixed, i => 500 + i);
ok &= control.Hits == 49 && clock.Hits == 0 && budget.Hits == 0;

Console.WriteLine();
Console.WriteLine("What Semdis itself says about B and C (every log line at Information or above, all three runs):");
foreach (string line in control.Log.Concat(clock.Log).Concat(budget.Log).Distinct()) Console.WriteLine("  " + line);
ok &= !clock.Log.Concat(budget.Log).Any(l => l.StartsWith("Warning", StringComparison.Ordinal));

Console.WriteLine();
Console.WriteLine("What the explaining fingerprinter says (field, different values in 50 requests):");
foreach (var (name, run) in new[] { ("A", control), ("B", clock), ("C", budget) })
{
    var report = run.Fingerprinter.Report().ToList();
    Console.WriteLine($"  {name}: {(report.Count == 0 ? "nothing varies" : string.Join(", ", report.Select(r => $"{r.Field} = {r.Distinct}")))}");
}

ok &= !control.Fingerprinter.Report().Any();
ok &= clock.Fingerprinter.Report().SequenceEqual([("system.text", 50)]);
ok &= budget.Fingerprinter.Report().SequenceEqual([("maxOutputTokens", 50)]);

Console.WriteLine();
Console.WriteLine("Metric semdis.chat.context.new_values on the Semdis meter, by semdis.field (B and C together):");
foreach (var (field, count) in published) Console.WriteLine($"  {field} = {count}");
ok &= published.Count == 2 && published.Values.All(v => v == 49);

Console.WriteLine(ok ? "RESULT: SPIKE WORKS" : "RESULT: SPIKE FAILS");
return ok ? 0 : 1;

async Task<Run> RunAsync(string title, Func<int, string> system, Func<int, int> maxTokens)
{
    var log = new List<string>();
    var observer = new Counter();
    var fingerprinter = new ExplainingFingerprinter();
    var services = new ServiceCollection();
    services.AddLogging(b => b.SetMinimumLevel(LogLevel.Information).AddProvider(new ListLogger(log)));
    services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>, OneVector>();
    services.AddSemdis().AddCache("chat", c => c.Configure(o => o.SimilarityThreshold = 0.9f));
    services.AddSemdisChat("chat", configure: chat => chat
        .UseSingleTenantScope("public", "kb-1")
        .UseFingerprinter(fingerprinter)
        .AddObserver(observer)
        .Configure(o => o.Mode = SemdisChatMode.Observe));
    services.AddChatClient(new FakeChat()).UseSemdis("chat");
    await using var provider = services.BuildServiceProvider();
    IChatClient chat = provider.GetRequiredService<IChatClient>();
    for (int i = 0; i < 50; i++)
    {
        await chat.GetResponseAsync(
            [new ChatMessage(ChatRole.System, system(i)), new ChatMessage(ChatRole.User, "How do I reset my password?")],
            new ChatOptions { Temperature = 0, MaxOutputTokens = maxTokens(i), ModelId = "toy" });
    }

    Console.WriteLine($"{title,-48} would hit {observer.Hits,2} of 49 repeats, stored {observer.Stored} entries");
    return new Run(observer.Hits, log, fingerprinter);
}

sealed record Run(int Hits, List<string> Log, ExplainingFingerprinter Fingerprinter);

sealed class Counter : ISemdisChatObserver
{
    public int Hits;
    public int Stored;
    public void OnOutcome(in ChatCacheOutcome outcome)
    {
        if (outcome.Kind is ChatOutcomeKind.WouldHitExact or ChatOutcomeKind.WouldHitSemantic) Interlocked.Increment(ref Hits);
        if (outcome.Admission == ChatAdmissionResult.Stored) Interlocked.Increment(ref Stored);
    }
}

sealed class FakeChat : IChatClient
{
    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "Use the reset link.")) { FinishReason = ChatFinishReason.Stop });
    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceType == typeof(ChatClientMetadata) ? new ChatClientMetadata("fake", null, "toy") : null;
    public void Dispose() { }
}

sealed class OneVector : IEmbeddingGenerator<string, Embedding<float>>
{
    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default) =>
        Task.FromResult(new GeneratedEmbeddings<Embedding<float>>(values.Select(_ => new Embedding<float>(new float[] { 1, 0 }))));
    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceType == typeof(EmbeddingGeneratorMetadata) ? new EmbeddingGeneratorMetadata("toy", null, "toy", 2) : null;
    public void Dispose() { }
}

sealed class ListLogger(List<string> lines) : ILoggerProvider, ILogger
{
    public ILogger CreateLogger(string categoryName) => this;
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;
    public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        lock (lines) lines.Add($"{level} {id.Id}: {formatter(state, exception)}");
    }
    public void Dispose() { }
}
