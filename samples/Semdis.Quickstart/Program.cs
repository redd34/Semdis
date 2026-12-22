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

// A toy embedder, so this runs with no API key. It only counts a few words: use a real one in your app.
class ToyEmbedder : IEmbeddingGenerator<string, Embedding<float>>
{
    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default) =>
        Task.FromResult(new GeneratedEmbeddings<Embedding<float>>(values.Select(text => new Embedding<float>(
            new[] { Count(text, "reset", "forgot", "change"), Count(text, "password"), Count(text, "refund", "return"), 0.01f }))));

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceType == typeof(EmbeddingGeneratorMetadata) ? new EmbeddingGeneratorMetadata("toy", null, "toy-words", 4) : null;

    public void Dispose()
    {
    }

    private static float Count(string text, params string[] words) => words.Count(word => text.Contains(word, StringComparison.OrdinalIgnoreCase));
}
