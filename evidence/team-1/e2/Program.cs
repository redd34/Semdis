using Microsoft.Extensions.AI;
using Semdis;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Matching;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.Extensions.AI.Options;

ISemdisCache cache = SemdisCache.Create("default", b => b.Configure(o => o.SimilarityThreshold = 0.95f).UseEmbedder(_ => new LetterEmbedder()));
var provider = new FakeChat();
var seen = new Recorder();
IChatClient chat = new ChatClientBuilder(provider)
    .UseSemdis(cache, s => s.UseSingleTenantScope("public", "kb-1").AddObserver(seen)
        .Configure(o => { o.Mode = SemdisChatMode.Serve; o.ServeSimilarityThreshold = 1f; }))
    .Build();
var options = new ChatOptions { Temperature = 0 };

// Longer than MaxSemanticQuestionChars (512), so the docs promise "only an identical one hits".
string header = "What does this Python program print?\n# " + new string('-', 520) + "\n";
string inside = header + "total = 0\nfor i in range(3):\n    total += i\n    print(total)\n";
string outside = header + "total = 0\nfor i in range(3):\n    total += i\nprint(total)\n";
provider.Answer = q => q.Contains("\n    print", StringComparison.Ordinal) ? "0, 1, 3 (three lines)" : "3 (one line)";

async Task<bool> Ask(string label, string question, string truth)
{
    ChatResponse r = await chat.GetResponseAsync(question, options);
    bool served = r.AdditionalProperties?.ContainsKey("semdis.served") == true;
    Console.WriteLine($"{label}: length {question.Length}, got \"{r.Text}\", correct \"{truth}\", served={served}, match={seen.Last.MatchKind?.ToString() ?? "-"}, provider calls={provider.Calls}");
    return served;
}

await Ask("program A (print inside the loop) ", inside, "0, 1, 3 (three lines)");
bool wrong = await Ask("program B (print after the loop)  ", outside, "3 (one line)");

// Control: a one character change in the same long prompt is not served.
bool control = await Ask("control (range(4) instead of 3)   ", inside.Replace("range(3)", "range(4)"), "a new answer");

// Second control, and today's opt-out: with ExactMatchMode.Ordinal the same two chat calls do not collide.
cache = SemdisCache.Create("default", b => b.Configure(o => { o.SimilarityThreshold = 0.95f; o.ExactMatch = ExactMatchMode.Ordinal; }).UseEmbedder(_ => new LetterEmbedder()));
chat = new ChatClientBuilder(provider).UseSemdis(cache, s => s.UseSingleTenantScope("public", "kb-1").AddObserver(seen).Configure(o => o.Mode = SemdisChatMode.Serve)).Build();
await Ask("Ordinal mode, program A           ", inside, "0, 1, 3 (three lines)");
bool ordinal = await Ask("Ordinal mode, program B           ", outside, "3 (one line)");

// The same key is used by the facade: these two YAML documents mean different things.
ISemdisScopedCache yaml = SemdisCache.Create("default", b => b.Configure(o => o.SimilarityThreshold = 0.95f).UseEmbedder(_ => new LetterEmbedder()))
    .ForScope(new SemdisScope { TenantId = "t", AuthorizationScope = "a", KnowledgeRevision = "k", RequestContext = "c" });
await yaml.SetAsync("a:\n  b: 1\nc: 2", new CachedResponse("c is top level"));
Console.WriteLine($"facade, YAML with 'c' moved under 'a': match = {(await yaml.GetAsync("a:\n  b: 1\n  c: 2")).MatchKind}");

Console.WriteLine(wrong && !control && !ordinal ? "RESULT: REPRODUCED" : "RESULT: NOT REPRODUCED");
