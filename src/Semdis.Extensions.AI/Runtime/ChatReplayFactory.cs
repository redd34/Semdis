using Microsoft.Extensions.AI;
using Semdis.Abstractions.Results;
using Semdis.Extensions.AI.Constants;
using Semdis.Extensions.AI.Interfaces;

namespace Semdis.Extensions.AI.Runtime;

/// <summary>
/// The default replay factory. A cached answer is only text, so the rebuilt response is one assistant message with that text and finish reason <c>Stop</c>.
/// It has no usage, model id, response id or timestamp, because inventing them would mislead the observability middleware above this one.
/// It carries <c>semdis.served</c> and <c>semdis.served.match</c> in its additional properties so callers can tell it was served from the cache.
/// </summary>
public class ChatReplayFactory : IChatReplayFactory
{
    /// <summary>Gets the shared instance. The factory holds no state.</summary>
    public static ChatReplayFactory Instance { get; } = new();

    /// <inheritdoc/>
    public ChatResponse CreateResponse(ChatServedAnswer answer) =>
        new(new ChatMessage(ChatRole.Assistant, answer.Text))
        {
            FinishReason = ChatFinishReason.Stop,
            AdditionalProperties = Marker(answer),
        };

    /// <inheritdoc/>
    public IReadOnlyList<ChatResponseUpdate> CreateUpdates(ChatServedAnswer answer, int chunkChars)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(chunkChars, 1);
        string text = answer.Text;
        var updates = new List<ChatResponseUpdate>();
        int start = 0;
        do
        {
            int end = Math.Min(start + chunkChars, text.Length);

            // Never cut between the two halves of a surrogate pair.
            if (end < text.Length && end > start + 1 && char.IsHighSurrogate(text[end - 1]) && char.IsLowSurrogate(text[end]))
            {
                end--;
            }

            updates.Add(new ChatResponseUpdate(ChatRole.Assistant, text[start..end]));
            start = end;
        }
        while (start < text.Length);

        updates[0].AdditionalProperties = Marker(answer);
        updates[^1].FinishReason = ChatFinishReason.Stop;
        return updates;
    }

    private static AdditionalPropertiesDictionary Marker(ChatServedAnswer answer) => new()
    {
        [ChatConstants.ServedMarker.ServedProperty] = true,
        [ChatConstants.ServedMarker.MatchProperty] = answer.MatchKind == CacheMatchKind.Exact ? ChatConstants.Telemetry.Values.MatchExact : ChatConstants.Telemetry.Values.MatchSemantic,
    };
}
