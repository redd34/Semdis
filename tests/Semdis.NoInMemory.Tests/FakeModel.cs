using Microsoft.Extensions.AI;

namespace Semdis.NoInMemory.Tests;

/// <summary>An embedding generator that counts words, and a chat client that numbers its answers. A question with its words in another order has the same vector.</summary>
internal sealed class FakeModel : IEmbeddingGenerator<string, Embedding<float>>, IChatClient
{
    private const int Dimensions = 16;

    public int ChatCalls { get; private set; }

    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default) =>
        Task.FromResult(new GeneratedEmbeddings<Embedding<float>>(values.Select(Embed)));

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "answer " + ++ChatCalls)) { FinishReason = ChatFinishReason.Stop });

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public object? GetService(Type serviceType, object? serviceKey = null)
    {
        if (serviceType == typeof(EmbeddingGeneratorMetadata))
        {
            return new EmbeddingGeneratorMetadata("test", null, "words", Dimensions);
        }

        return serviceType == typeof(ChatClientMetadata) ? new ChatClientMetadata("test", null, "model") : null;
    }

    public void Dispose()
    {
    }

    private static Embedding<float> Embed(string text)
    {
        float[] vector = new float[Dimensions];
        foreach (string word in text.Split(' '))
        {
            vector[word.Sum(c => c) % Dimensions]++;
        }

        return new Embedding<float>(vector);
    }
}
