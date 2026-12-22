using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Semdis.DashboardSample.Constants;

namespace Semdis.DashboardSample;

/// <summary>A chat provider that waits as long as a real one might, then gives a fixed answer.</summary>
public class MadeUpChatClient : IChatClient
{
    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        await Task.Delay(MadeUpQuestions.Between(SampleConstants.Provider.MinDelayMilliseconds, SampleConstants.Provider.MaxDelayMilliseconds), cancellationToken).ConfigureAwait(false);
        return new ChatResponse(new ChatMessage(ChatRole.Assistant, MadeUpQuestions.Answer(messages.Last().Text)))
        {
            FinishReason = ChatFinishReason.Stop,
            ModelId = SampleConstants.Provider.ModelId,
            Usage = new UsageDetails { InputTokenCount = SampleConstants.Provider.InputTokens, OutputTokenCount = SampleConstants.Provider.OutputTokens },
        };
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ChatResponse response = await GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
        foreach (ChatResponseUpdate update in response.ToChatResponseUpdates())
        {
            yield return update;
        }
    }

    public object? GetService(Type serviceType, object? serviceKey = null)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        return serviceType == typeof(ChatClientMetadata)
            ? new ChatClientMetadata(SampleConstants.Provider.Name, new Uri(SampleConstants.Provider.Endpoint), SampleConstants.Provider.ModelId)
            : null;
    }

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Nothing to release: the client holds no resources.</summary>
    protected virtual void Dispose(bool disposing)
    {
    }
}
