using Microsoft.Extensions.AI;

namespace Semdis;

/// <summary>A mode of the middleware. Bypass and Observe exist today; a later phase adds a serving handler that consumes the same prepared request and probe.</summary>
internal interface IChatModeHandler
{
    Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options, CancellationToken cancellationToken);

    IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options, CancellationToken cancellationToken);
}
