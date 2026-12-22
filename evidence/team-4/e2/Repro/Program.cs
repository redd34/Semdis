using System.Runtime.CompilerServices;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.InMemory;
using Semdis.InMemory.Eviction;

var scope = new CacheScope { TenantId = "t", AuthorizationScope = "a", KnowledgeRevision = "r", RequestContext = "c", EmbeddingModel = "m", EmbeddingDimensions = 384 };

Func<IEvictionPolicy>[] policies =
[
    () => new ClockEvictionPolicy(),   // control: the shipped policy
    () => new FifoEvictionPolicy(),    // the sample from the docs
    () => new SelfCompactingFifo(),
#if HANDLE
    () => new HandleFifo(),            // needs change.patch
#endif
];

Console.WriteLine("A. A cache of 100 questions, each answer (8 KB) refreshed 200 times. MaxEntries = 1000, never reached.");
foreach (Func<IEvictionPolicy> make in policies)
{
    long before = LiveBytes();
    IEvictionPolicy policy = make();
    InMemoryStore store = NewStore(policy);
    for (int round = 0; round < 200; round++)
    {
        for (int q = 0; q < 100; q++) { Put(store, scope, $"question {q}"); }
    }

    long held = LiveBytes() - before;
    Console.WriteLine($"  {policy.GetType().Name,-20} live entries={store.Count,4} store says={store.EstimatedBytes / 1e6,6:0.0} MB  policy tracks={policy.Length,6}  heap really held={held / 1e6,6:0.0} MB");
    GC.KeepAlive(store);
}

Console.WriteLine("B. Store one private answer, call RemoveScope, collect garbage. Is the answer still in memory?");
foreach (Func<IEvictionPolicy> make in policies)
{
    IEvictionPolicy policy = make();
    InMemoryStore store = NewStore(policy);
    WeakReference answer = PutTracked(store, scope);
    store.RemoveScope(scope);
    GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
    Console.WriteLine($"  {policy.GetType().Name,-20} live entries={store.Count}  removed answer still in memory={answer.IsAlive}");
    GC.KeepAlive(store);
}

// Bytes of live objects after a full collection (heap size minus free space inside it).
static long LiveBytes()
{
    GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
    GCMemoryInfo info = GC.GetGCMemoryInfo(GCKind.FullBlocking);
    return info.HeapSizeBytes - info.FragmentedBytes;
}

static InMemoryStore NewStore(IEvictionPolicy policy) => new(
    new InMemoryStoreOptions { SimilarityThreshold = 0.9f, MaxEntries = 1000 },
    new InMemoryStoreComponents { EvictionPolicy = policy });

static void Put(InMemoryStore store, CacheScope scope, string question)
{
    float[] vector = new float[384];
    vector[0] = 1f;
    store.Store(scope, question, new CachedResponse(new string('x', 4096)), vector);
}

[MethodImpl(MethodImplOptions.NoInlining)]
static WeakReference PutTracked(InMemoryStore store, CacheScope scope)
{
    float[] vector = new float[384];
    vector[0] = 1f;
    var response = new CachedResponse(new string('s', 4096));
    store.Store(scope, "private question", response, vector);
    return new WeakReference(response);
}
