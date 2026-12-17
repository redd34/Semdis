using Microsoft.Extensions.AI;

namespace Semdis.Extensions.AI.Interfaces;

/// <summary>A mode of the middleware. Bypass and Observe exist today; a later phase adds a serving handler that consumes the same prepared request and probe.</summary>
public interface IChatModeHandler
{
    /// <summary>Handles a non-streaming call.</summary>
    /// <param name="messages">The messages.</param>
    /// <param name="options">The chat options, if any.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <returns>The response.</returns>
    Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options, CancellationToken cancellationToken);

    /// <summary>Handles a streaming call.</summary>
    /// <param name="messages">The messages.</param>
    /// <param name="options">The chat options, if any.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <returns>The updates.</returns>
    IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options, CancellationToken cancellationToken);
}
