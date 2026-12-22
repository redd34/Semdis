using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Semdis;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Scoping;
using Semdis.Eval;
using Semdis.Extensions.AI.Observation;

bool ok = true;

// 0. The gap: what an Observe-mode observer is given about a would-be hit.
string[] members = typeof(ChatCacheOutcome).GetProperties().Select(p => p.Name).ToArray();
Console.WriteLine("ChatCacheOutcome members about the match: " + string.Join(", ", members.Where(m => m is "Question" or "MatchedEntryId" or "Similarity" or "MatchKind" || m.Contains("Cached"))));
Console.WriteLine("No member holds the stored question, and ISemdisStore has no lookup by entry id: " +
    string.Join(", ", typeof(ISemdisStore).GetMethods().Where(m => !m.IsSpecialName).Select(m => m.Name.Replace("Async", ""))));
Console.WriteLine();
ok &= !members.Any(m => m.Contains("CachedQuestion") || m.Contains("MatchedQuestion"));

var (embedder, sample) = await Model.LoadAsync(1000);
var group = new Dictionary<string, string>(StringComparer.Ordinal);
string Find(string id) { while (group.TryGetValue(id, out string? parent) && parent != id) id = parent; return id; }
var text = new Dictionary<string, string>(StringComparer.Ordinal);
foreach (QuestionPair p in sample)
{
    text.TryAdd(p.Question1, p.Qid1);
    text.TryAdd(p.Question2, p.Qid2);
    if (p.IsDuplicate && Find(p.Qid1) != Find(p.Qid2)) group[Find(p.Qid1)] = Find(p.Qid2);
}

string[] traffic = sample.SelectMany(p => new[] { p.Question1, p.Question2 }).ToArray();
new Random(7).Shuffle(traffic);
var memo = new Memo(embedder);

// 1. A live app at a cautious threshold, with the recorder added. The app code does not change.
var file = new StringWriter();
var services = new ServiceCollection();
services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(memo);
services.AddSingleton<ISemdisStoreDecorator>(new RecordTrafficDecorator(file));
services.AddSemdis().AddCache("faq", c => c.Configure(o => o.SimilarityThreshold = 0.95f));
using var provider = services.BuildServiceProvider();
ISemdisScopedCache live = provider.GetRequiredKeyedService<ISemdisCache>("faq")
    .ForScope(new SemdisScope { TenantId = "contoso", AuthorizationScope = "public", KnowledgeRevision = "kb-1", RequestContext = "faq:v1" });
int liveHits = 0;
foreach (string q in traffic)
{
    if ((await live.GetAsync(q)).IsHit) liveHits++;
    else await live.SetAsync(q, new("a"));
}

string[] trace = file.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
Console.WriteLine($"Live app at 0.95: {traffic.Length} requests, {liveHits} hits. Recorder wrote {trace.Length} lines.");
ok &= trace.Length == traffic.Length;

// 2. Replay the file at other thresholds.
float[] thresholds = [0.80f, 0.86f, 0.90f, 0.93f, 0.95f, 0.97f];
var results = new List<ReplayResult>();
foreach (float t in thresholds) results.Add(await Replay.RunAsync(trace, memo, t));
ReplayResult at95 = results.Single(r => r.Threshold == 0.95f);
Console.WriteLine($"Control: replay at 0.95 gives {at95.Hits} hits, the live run gave {liveHits}.");
ok &= at95.Hits == liveHits;

// 3. A person labels the pairs. Here the public dataset's own labels stand in for the person.
string Label(SemanticHit h) => Find(text[h.Cached]) == Find(text[h.Asked]) ? "1" : "0";
string labelled = Replay.ToLabel(results, Label);
string path = Path.Combine(AppContext.BaseDirectory, "pairs.tsv");
File.WriteAllText(path, labelled);
using var reader = new StreamReader(path);
int readBack = QuestionPairs.Read(reader).Count;
Console.WriteLine($"Pairs to label: {labelled.Split('\n').Length - 2}. The harness's own reader (--data) loads {readBack} of them.");
ok &= readBack == labelled.Split('\n').Length - 2;
Console.WriteLine();
Console.WriteLine("  threshold  hit rate (calls saved)  semantic hits  wrong  wrong, at most (95%)");
const double budget = 0.10;
float? pick = null;
foreach (ReplayResult r in results)
{
    int wrong = r.SemanticHits.Count(h => Label(h) == "0");
    double top = Replay.WrongAtMost(wrong, r.SemanticHits.Count);
    Console.WriteLine($"  {r.Threshold:0.00}       {(double)r.Hits / r.Requests,8:P1} ({r.Hits,3})       {r.SemanticHits.Count,6}     {wrong,4}   {top,10:P1}");
    if (top <= budget) pick ??= r.Threshold;
}

Console.WriteLine(pick is { } chosen ? $"Lowest threshold whose wrong share is at most {budget:P0}: {chosen:0.00}" : $"No threshold meets {budget:P0} with this many labels.");
Console.WriteLine("Sample rows (question1 is the stored one):");
foreach (string row in labelled.Split('\n').Skip(1).Where(l => l.Contains("\t0\t")).Reverse().Take(2)) Console.WriteLine("  " + row.Replace("\t", " | "));
ok &= results[0].Hits > results[^1].Hits;
Console.WriteLine(ok ? "RESULT: SPIKE WORKS" : "RESULT: SPIKE FAILS");
return ok ? 0 : 1;

sealed class Memo(IEmbeddingGenerator<string, Embedding<float>> inner) : IEmbeddingGenerator<string, Embedding<float>>
{
    private readonly Dictionary<string, Embedding<float>> _known = new(StringComparer.Ordinal);
    public async Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
    {
        var result = new GeneratedEmbeddings<Embedding<float>>();
        foreach (string v in values)
        {
            if (!_known.TryGetValue(v, out var e)) _known[v] = e = (await inner.GenerateAsync([v], options, cancellationToken))[0];
            result.Add(e);
        }

        return result;
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => inner.GetService(serviceType, serviceKey);
    public void Dispose() { }
}
