using Microsoft.Extensions.AI;
using Semdis;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

ISemdisCache cache = SemdisCache.Create(new ToyEmbedder(), threshold: 0.9f);
ISemdisScopedCache faq = cache.ForScope(new SemdisScope { TenantId = "contoso", AuthorizationScope = "public", KnowledgeRevision = "kb-1", RequestContext = "quickstart:v1" });
await faq.GetOrCreateAsync("How do I reset my password?", _ => new ValueTask<CachedResponse>(new CachedResponse("Use the Forgot password link on the sign-in page.")));
CacheLookupResult hit = await faq.GetAsync("I forgot my password, how do I change it?");   // a reworded question
Console.WriteLine($"{hit.MatchKind} (similarity {hit.Similarity:F2}): {hit.Entry?.Response.Text}");

// A toy embedder, so this runs with no API key. It only knows a few words; use a real one in your app.
sealed class ToyEmbedder : IEmbeddingGenerator<string, Embedding<float>>
{
    static readonly string[] Words = ["password", "reset", "forgot", "change", "order", "return", "refund", "invoice"];

    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default) =>
        Task.FromResult(new GeneratedEmbeddings<Embedding<float>>(values.Select(v => new Embedding<float>(new float[]
        {
            Words.Take(4).Count(w => v.Contains(w, StringComparison.OrdinalIgnoreCase)),
            Words.Skip(4).Count(w => v.Contains(w, StringComparison.OrdinalIgnoreCase)),
            0.1f,
        }))));

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceType == typeof(EmbeddingGeneratorMetadata) ? new EmbeddingGeneratorMetadata("toy", null, "toy-3d", 3) : null;

    public void Dispose() { }
}
