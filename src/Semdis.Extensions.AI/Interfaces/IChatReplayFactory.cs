using Microsoft.Extensions.AI;
using Semdis.Extensions.AI.Runtime;

namespace Semdis.Extensions.AI.Interfaces;

/// <summary>Rebuilds a chat response, or a stream of updates, from a cached answer.</summary>
public interface IChatReplayFactory
{
    /// <summary>Builds the response of a non-streaming call.</summary>
    /// <param name="answer">The cached answer.</param>
    /// <returns>The response.</returns>
    ChatResponse CreateResponse(ChatServedAnswer answer);

    /// <summary>Builds the updates of a streaming call.</summary>
    /// <param name="answer">The cached answer.</param>
    /// <param name="chunkChars">The most characters one update carries.</param>
    /// <returns>The updates, in order.</returns>
    IReadOnlyList<ChatResponseUpdate> CreateUpdates(ChatServedAnswer answer, int chunkChars);
}
