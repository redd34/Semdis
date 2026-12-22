using Microsoft.Extensions.AI;
using OpenAI;
using Semdis;
using Semdis.Abstractions.Interfaces;

// Construction only: no request is sent, the key is a dummy and the Ollama address is closed.
var openai = new OpenAIClient("sk-dummy");
Func<IEmbeddingGenerator<string, Embedding<float>>> small = () => openai.GetEmbeddingClient("text-embedding-3-small").AsIEmbeddingGenerator();

void Try(string label, Func<ISemdisCache> create)
{
    try { create(); Console.WriteLine($"{label}: OK"); }
    catch (Exception e) { Console.WriteLine($"{label}: {e.GetType().Name}: {e.Message}"); }
}

foreach (var (name, make) in new (string, Func<IEmbeddingGenerator<string, Embedding<float>>>)[]
{
    ("OpenAI text-embedding-3-small", small),
    ("OllamaSharp all-minilm", () => new OllamaSharp.OllamaApiClient(new Uri("http://127.0.0.1:1"), "all-minilm")),
})
{
    var g = make();
    var m = g.GetService<EmbeddingGeneratorMetadata>();
    Console.WriteLine($"{name}: metadata model={m?.DefaultModelId} dimensions={m?.DefaultModelDimensions?.ToString() ?? "null"}");
    Try("  README one-liner SemdisCache.Create(generator, 0.9f)", () => SemdisCache.Create(g, threshold: 0.9f));
}

Console.WriteLine("control, size given to the adapter:");
Try("  Create(AsIEmbeddingGenerator(1536), 0.9f)", () => SemdisCache.Create(openai.GetEmbeddingClient("text-embedding-3-small").AsIEmbeddingGenerator(1536), 0.9f));
Console.WriteLine("proposed overload, sketched on today's public API:");
Try("  SemdisCacheSketch.Create(generator, 0.9f, dimensions: 1536)", () => SemdisCacheSketch.Create(small(), 0.9f, dimensions: 1536));

static class SemdisCacheSketch
{
    public static ISemdisCache Create(IEmbeddingGenerator<string, Embedding<float>> generator, float threshold, int dimensions) =>
        SemdisCache.Create("default", b => b
            .Configure(o => { o.SimilarityThreshold = threshold; o.Embedding.Dimensions = dimensions; })
            .UseEmbeddingGenerator(generator));
}
