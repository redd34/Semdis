using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Semdis.Abstractions.Embeddings;
using Semdis.Abstractions.Interfaces;
using Semdis.Extensions.AI.Interfaces;
using Semdis.Extensions.AI.Observation;

// Offline stand-ins: a counting chat client, a letter-count embedder and an outcome recorder.
sealed class FakeChat : IChatClient
{
    public int Calls;
    public Func<string, string> Answer = q => "answer to: " + q;
    public Action? BeforeReturn;

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken ct = default)
    {
        Calls++;
        var response = new ChatResponse(new ChatMessage(ChatRole.Assistant, Answer(messages.Last().Text))) { FinishReason = ChatFinishReason.Stop };
        BeforeReturn?.Invoke();
        return Task.FromResult(response);
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken ct = default)
    {
        Calls++;
        await Task.Yield();
        yield return new ChatResponseUpdate(ChatRole.Assistant, Answer(messages.Last().Text)) { FinishReason = ChatFinishReason.Stop };
    }

    public object? GetService(Type t, object? key = null) => t == typeof(ChatClientMetadata) ? new ChatClientMetadata("fake", null, "fake-model") : null;

    public void Dispose() { }
}

sealed class LetterEmbedder : IEmbedder
{
    public EmbedderIdentity Identity { get; } = new("letters-v1", 27);

    public ValueTask<ReadOnlyMemory<float>> EmbedAsync(string text, CancellationToken ct = default)
    {
        var v = new float[27];
        foreach (char c in text.ToLowerInvariant())
        {
            v[c is >= 'a' and <= 'z' ? c - 'a' : 26]++;
        }

        return new(v);
    }
}

sealed class Recorder : ISemdisChatObserver
{
    public ChatCacheOutcome Last;
    public void OnOutcome(in ChatCacheOutcome outcome) => Last = outcome;
}
