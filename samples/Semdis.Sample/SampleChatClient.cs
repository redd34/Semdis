using Microsoft.Extensions.AI;

namespace Semdis.Sample;

/// <summary>A chat model that needs no API key: it waits as long as a real one might, gives a fixed answer and counts its calls.</summary>
public sealed class SampleChatClient : IChatClient
{
    private int _calls;

    /// <summary>Gets how often the model was called.</summary>
    public int Calls => _calls;

    /// <inheritdoc/>
    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _calls);
        await Task.Delay(TimeSpan.FromMilliseconds(400), cancellationToken).ConfigureAwait(false);

        // The cache keeps only answers that are complete, so the finish reason is needed.
        return new ChatResponse(new ChatMessage(ChatRole.Assistant, "Use the portal")) { FinishReason = ChatFinishReason.Stop, ModelId = "sample-chat", Usage = new UsageDetails { InputTokenCount = 120, OutputTokenCount = 40 } };
    }

    /// <inheritdoc/>
    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This sample does not stream.");

    /// <summary>Names the provider and the model. The cache keeps the answers of different models apart, so without these names it is not used.</summary>
    /// <inheritdoc/>
    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceType == typeof(ChatClientMetadata) ? new ChatClientMetadata("sample", null, "sample-chat") : null;

    /// <inheritdoc/>
    public void Dispose()
    {
    }
}
