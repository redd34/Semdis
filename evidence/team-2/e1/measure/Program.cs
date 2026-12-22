// Run alone on an idle machine. Default store, no plug-ins: exact-lookup latency in a large scope while
// two threads do semantic lookups and one writer stores every 5 ms. Also prints the no-writer control.
using System.Diagnostics;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.InMemory;

const int Entries = 50_000, Dimensions = 768;
var random = new Random(1);
float[] Vector() { var v = new float[Dimensions]; for (int i = 0; i < v.Length; i++) v[i] = (float)random.NextDouble() - 0.5f; return v; }
var scope = new CacheScope { TenantId = "t", AuthorizationScope = "a", KnowledgeRevision = "1", RequestContext = "c", EmbeddingModel = "m", EmbeddingDimensions = Dimensions };
var store = new InMemoryStore(new InMemoryStoreOptions { SimilarityThreshold = 0.9f });
var response = new CachedResponse("answer");
for (int i = 0; i < Entries; i++) store.Store(scope, $"question {i}", response, Vector());
float[] query = Vector();

foreach (bool writes in new[] { false, true, false, true })
{
    using var stop = new CancellationTokenSource();
    var threads = new List<Thread>();
    for (int i = 0; i < 2; i++) threads.Add(new Thread(() => { while (!stop.IsCancellationRequested) store.FindSimilar(scope, query); }));
    if (writes) threads.Add(new Thread(() => { int n = 0; while (!stop.IsCancellationRequested) { store.Store(scope, $"new {n++ % 100}", response, query); Thread.Sleep(5); } }));
    threads.ForEach(t => t.Start());
    var samples = new List<double>();
    var run = Stopwatch.StartNew();
    while (run.Elapsed < TimeSpan.FromSeconds(5))
    {
        long start = Stopwatch.GetTimestamp();
        store.FindExact(scope, "question 7");
        samples.Add(Stopwatch.GetElapsedTime(start).TotalMicroseconds);
        Thread.Sleep(1);
    }
    stop.Cancel();
    threads.ForEach(t => t.Join());
    samples.Sort();
    Console.WriteLine($"writer={writes,-5} exact lookups={samples.Count,5} p50={samples[samples.Count / 2],9:F1} us p99={samples[samples.Count * 99 / 100],9:F1} us max={samples[^1],9:F1} us");
}
