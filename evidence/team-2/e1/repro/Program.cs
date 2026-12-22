// Does a cheap exact lookup have to wait for another thread's semantic lookup? Only public API is used.
// The 2-second waits are only "is it stuck?" bounds; nothing is timed.
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Matching;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.InMemory;

var guard = new HoldingGuard();
var store = new InMemoryStore(new InMemoryStoreOptions { SimilarityThreshold = 0.9f }, new InMemoryStoreComponents { MatchGuard = guard });
CacheScope scope = Scope("tenant-a"), other = Scope("tenant-b");
float[] v = [1f, 0f];
store.Store(scope, "how do i return an item", new CachedResponse("Use the portal."), v);
store.Store(other, "how do i return an item", new CachedResponse("Use the portal."), v);

// A semantic lookup that stays inside the read lock until released. It stands for a long scan of a large scope
// (or a slow IMatchGuard, which the store runs under the same lock).
Thread slow = Start(() => store.FindSimilar(scope, v));
guard.Entered.Wait();

bool control = Finishes(() => store.FindExact(scope, "how do i return an item"));
Console.WriteLine($"control: slow semantic lookup running, no writer  -> exact lookup in same scope finished: {control}");

Thread writer = Start(() => store.Store(scope, "a brand new question", new CachedResponse("x"), v));
while ((writer.ThreadState & System.Threading.ThreadState.WaitSleepJoin) == 0) { Thread.Sleep(10); }
Thread.Sleep(200);
Console.WriteLine($"one Store() is now waiting for the write lock     -> writer finished: {!writer.IsAlive}");

bool blockedExact = Finishes(() => store.FindExact(scope, "how do i return an item"));
Console.WriteLine($"slow lookup still running, one writer waiting     -> exact lookup in same scope finished: {blockedExact}");
bool otherScope = Finishes(() => store.FindExact(other, "how do i return an item"));
Console.WriteLine($"control: same moment, another scope               -> exact lookup finished: {otherScope}");

guard.Release.Set();
slow.Join();
writer.Join();
Console.WriteLine("released the slow lookup; everything completed");
Console.WriteLine(control && otherScope && !blockedExact ? "RESULT: REPRODUCED" : "RESULT: NOT REPRODUCED");

static CacheScope Scope(string tenant) => new()
{
    TenantId = tenant, AuthorizationScope = "all", KnowledgeRevision = "1", RequestContext = "none", EmbeddingModel = "fake", EmbeddingDimensions = 2,
};
static Thread Start(Action action) { var t = new Thread(() => action()) { IsBackground = true }; t.Start(); return t; }
static bool Finishes(Action action) => Start(action).Join(TimeSpan.FromSeconds(2));

sealed class HoldingGuard : IMatchGuard
{
    public readonly ManualResetEventSlim Entered = new(), Release = new();
    public bool Accept(in MatchCandidate candidate) { Entered.Set(); Release.Wait(); return true; }
}
