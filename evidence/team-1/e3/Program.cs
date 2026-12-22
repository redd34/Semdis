using Microsoft.Extensions.AI;
using Semdis;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.Extensions.AI.Options;
using Semdis.InMemory;

// The caller's token fires after the provider has answered, while Semdis is writing the answer to the cache.
async Task<(string Result, int Calls, long Stored)> Run(string mode, bool withSemdis)
{
    using var caller = new CancellationTokenSource();
    var provider = new FakeChat();
    var inner = new InMemoryStore(new InMemoryStoreOptions { SimilarityThreshold = 0.95f });
    ISemdisStore store = SlowWrite.Over(inner, caller);
    IChatClient chat = provider;
    if (withSemdis)
    {
        var cache = new SemdisCache("default", store, new LetterEmbedder());
        chat = new ChatClientBuilder(provider)
            .UseSemdis(cache, s => s.UseSingleTenantScope("public", "kb-1").Configure(o => o.Mode = Enum.Parse<SemdisChatMode>(mode)))
            .Build();
    }
    else
    {
        provider.BeforeReturn = caller.Cancel; // token fires as the answer arrives, no cache
    }

    string result;
    try
    {
        ChatResponse r = await chat.GetResponseAsync("How long do refunds take?", new ChatOptions { Temperature = 0 }, caller.Token);
        result = $"got \"{r.Text}\"";
    }
    catch (OperationCanceledException)
    {
        result = "OperationCanceledException, answer lost";
    }

    await Task.Delay(400); // let the abandoned write finish
    return (result, provider.Calls, inner.Count);
}

var control = await Run("Observe", withSemdis: false);
Console.WriteLine($"control, no Semdis : {control.Result}; provider calls {control.Calls}");
bool lost = false;
foreach (string mode in new[] { "Observe", "Serve" })
{
    var run = await Run(mode, withSemdis: true);
    Console.WriteLine($"{mode,-7} with Semdis: {run.Result}; provider calls {run.Calls}; entries stored {run.Stored}");
    lost |= run.Result.StartsWith("OperationCanceled", StringComparison.Ordinal) && run.Calls == 1;
}

// The facade, same store and same cancellation, keeps its promise.
using (var caller = new CancellationTokenSource())
{
    var cache = new SemdisCache("default", SlowWrite.Over(new InMemoryStore(new InMemoryStoreOptions { SimilarityThreshold = 0.95f }), caller), new LetterEmbedder());
    CachedResponse r = await cache.ForScope(new SemdisScope { TenantId = "t", AuthorizationScope = "a", KnowledgeRevision = "k", RequestContext = "c" })
        .GetOrCreateAsync("How long do refunds take?", 0, (_, _) => new(new CachedResponse("paid answer")), cancellationToken: caller.Token);
    Console.WriteLine($"facade GetOrCreateAsync, caller token cancelled={caller.IsCancellationRequested}: got \"{r.Text}\"");
}

Console.WriteLine(lost && control.Result.StartsWith("got", StringComparison.Ordinal) ? "RESULT: REPRODUCED" : "RESULT: NOT REPRODUCED");
