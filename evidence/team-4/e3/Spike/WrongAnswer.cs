// What the RemoveAt mistake does to an application. Run by run.sh as a test so that it needs no second project.
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.InMemory;

namespace Spike;

public sealed class Demo
{
    [Fact]
    public void Show()
    {
        var scope = new CacheScope { TenantId = "t", AuthorizationScope = "a", KnowledgeRevision = "r", RequestContext = "c", EmbeddingModel = "m", EmbeddingDimensions = 3 };
        var store = new InMemoryStore(new InMemoryStoreOptions { SimilarityThreshold = 0.9f },
            new InMemoryStoreComponents { VectorIndexFactory = new ListIndexFactory(Bug.RemoveAtForgetsToMoveLast) });
        CacheEntry first = store.Store(scope, "cancel my order", new CachedResponse("Order cancelled."), [1f, 0f, 0f]);
        store.Store(scope, "reset my password", new CachedResponse("Reset link sent."), [0f, 1f, 0f]);
        store.Store(scope, "close my account", new CachedResponse("Account closed."), [0f, 0f, 1f]);
        store.Remove(first.Id);

        CacheLookupResult r = store.FindSimilar(scope, [0f, 1f, 0f]); // "how do I reset my password?"
        Console.WriteLine($"DEMO: asked about the password, got \"{r.Entry?.Response.Text}\" similarity={r.Similarity:0.00}");
    }
}
