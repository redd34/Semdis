// Repro: a Semantic Kernel call that carries a Kernel never reaches the Semdis cache.
// Every request below is sent twice, unchanged, in Serve mode. A working cache calls the model once.
using System.Reflection;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.Agents;
using Microsoft.SemanticKernel.ChatCompletion;
using Semdis;
using Semdis.Extensions.AI;
using Semdis.Extensions.AI.Eligibility;
using Semdis.Extensions.AI.Eligibility.Rules;
using Semdis.Extensions.AI.Interfaces;
using Semdis.Extensions.AI.Observation;
using Semdis.Extensions.AI.Options;

var model = new FakeModel();
var observer = new LastOutcome();

IChatClient Cached(Action<ISemdisChatBuilder>? extra = null) => model.AsBuilder()
    .UseSemdis(SemdisCache.Create(new FakeEmbedder(), threshold: 0.9f), c =>
    {
        c.Configure(o => { o.Mode = SemdisChatMode.Serve; o.ConcurrentProbe = false; });
        c.UseSingleTenantScope(authorizationScope: "public", knowledgeRevision: "kb-1", tenantId: "contoso");
        c.AddObserver(observer);
        extra?.Invoke(c);
    }).Build();

PromptExecutionSettings Temperature0() => new() { ExtensionData = new Dictionary<string, object> { ["temperature"] = 0.0 } };
Kernel KernelOver(IChatClient client) { var b = Kernel.CreateBuilder(); b.Services.AddSingleton(client); return b.Build(); }

async Task<int> Twice(string label, Func<Task> send)
{
    int before = model.Calls;
    await send(); await send();
    int calls = model.Calls - before;
    Console.WriteLine($"{label,-58} model calls={calls}  last outcome={observer.Text}");
    return calls;
}

async Task<List<int>> Paths(IChatClient client)
{
    var chat = client.AsChatCompletionService();
    ChatHistory Ask(string q) { var h = new ChatHistory(); h.AddUserMessage(q); return h; }
    return
    [
        await Twice("  kernel.InvokePromptAsync", () => KernelOver(client).InvokePromptAsync("What is our refund window?", new(Temperature0()))),
        await Twice("  GetChatMessageContentAsync(history, settings, kernel)", () => chat.GetChatMessageContentAsync(Ask("Where is the office?"), Temperature0(), KernelOver(client))),
        await Twice("  ChatCompletionAgent.InvokeAsync (single turn)", async () =>
        {
            var agent = new ChatCompletionAgent { Instructions = "Be brief.", Kernel = KernelOver(client), Arguments = new(Temperature0()) };
            await foreach (var _ in agent.InvokeAsync("Who do I email about billing?")) { }
        }),
    ];
}

Console.WriteLine("Controls: same cache setup, no Kernel on the request");
IChatClient plain = Cached();
int plainCalls = await Twice("  IChatClient.GetResponseAsync", () => plain.GetResponseAsync("How do I reset my password?", new ChatOptions { Temperature = 0 }));
int noKernelCalls = await Twice("  GetChatMessageContentAsync(history, settings)", () => { var h = new ChatHistory(); h.AddUserMessage("Is there a student plan?"); return plain.AsChatCompletionService().GetChatMessageContentAsync(h, Temperature0()); });

Console.WriteLine("\nBug: Semantic Kernel with a Kernel");
List<int> broken = await Paths(Cached());

Console.WriteLine("\nWhy: the options Semantic Kernel passes are a ChatOptions subclass");
var spy = new OptionsSpy(Cached());
await KernelOver(spy).InvokePromptAsync("spy", new(Temperature0()));

Console.WriteLine("\nOnly workaround found: replace the whole eligibility policy (documented as 'Advanced and unsafe')");
List<int> patched = await Paths(Cached(c => c.ReplaceEligibilityPolicy(
    new DefaultChatEligibilityPolicy(builtInRules: new BuiltInChatBypassRules(new KernelAwareCatalog())))));

bool reproduced = plainCalls == 1 && noKernelCalls == 1 && broken.All(n => n == 2) && patched.All(n => n == 1);
Console.WriteLine();
Console.WriteLine(reproduced ? "RESULT: REPRODUCED" : "RESULT: NOT REPRODUCED");

sealed class KernelAwareCatalog : IChatOptionsPropertyCatalog
{
    private static readonly string[] Extra = ["Kernel", "ExecutionSettings", "ChatMessageContent"];
    public IReadOnlyList<string> Known => [.. ChatOptionsProperties.Default.Known, .. Extra];
    public PropertyInfo[] UnknownOf(Type t) => [.. ChatOptionsProperties.Default.UnknownOf(t).Where(p => !Extra.Contains(p.Name))];
}

sealed class OptionsSpy(IChatClient inner) : DelegatingChatClient(inner)
{
    public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> m, ChatOptions? o = null, CancellationToken ct = default)
    {
        Console.WriteLine($"  type = {o!.GetType().FullName}");
        var extra = o.GetType().GetProperties().Where(p => p.DeclaringType != typeof(ChatOptions));
        Console.WriteLine($"  properties Semdis does not know = {string.Join(", ", extra.Select(p => $"{p.Name}({(p.GetValue(o) is null ? "null" : "set")})"))}");
        return base.GetResponseAsync(m, o, ct);
    }
}

sealed class FakeModel : IChatClient
{
    public int Calls;
    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> m, ChatOptions? o = null, CancellationToken ct = default)
    {
        Calls++;
        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "a fake answer")) { FinishReason = ChatFinishReason.Stop });
    }
    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> m, ChatOptions? o = null, CancellationToken ct = default) => throw new NotSupportedException();
    public object? GetService(Type t, object? k = null) => t == typeof(ChatClientMetadata) ? new ChatClientMetadata("fake", null, "fake-model") : t.IsInstanceOfType(this) ? this : null;
    public void Dispose() { }
}

// Deterministic: one dimension per distinct text, so different questions never match.
sealed class FakeEmbedder : IEmbeddingGenerator<string, Embedding<float>>
{
    private readonly List<string> _seen = [];
    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? o = null, CancellationToken ct = default)
    {
        var result = new GeneratedEmbeddings<Embedding<float>>();
        foreach (string v in values)
        {
            if (!_seen.Contains(v)) { _seen.Add(v); }
            var a = new float[64]; a[_seen.IndexOf(v)] = 1; result.Add(new Embedding<float>(a));
        }
        return Task.FromResult(result);
    }
    public object? GetService(Type t, object? k = null) => t == typeof(EmbeddingGeneratorMetadata) ? new EmbeddingGeneratorMetadata("fake", null, "fake-64", 64) : null;
    public void Dispose() { }
}

sealed class LastOutcome : ISemdisChatObserver
{
    public string Text = "";
    public void OnOutcome(in ChatCacheOutcome o) => Text = o.BypassReason is { } r ? $"Bypassed ({r})" : o.Kind.ToString();
}
