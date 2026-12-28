using Microsoft.Extensions.AI;
using Semdis.Abstractions.Results;
using Semdis.Extensions.AI.Constants;
using Semdis.Extensions.AI.Interfaces;

namespace Semdis.Extensions.AI.Runtime;

/// <summary>
/// The default replay factory. The rebuilt response is one assistant message with the cached text and finish reason <c>Stop</c>.
/// Each saved source is a <see cref="CitationAnnotation"/> on the text, with the <see cref="CachedSource"/> itself as its raw representation.
/// It has no usage, model id, response id or timestamp, because they would mislead the observability middleware above this one: it would count the tokens as spent again.
/// What the hit saved is in <see cref="Observation.ChatCacheOutcome.MatchedUsage"/>.
/// It carries <c>semdis.served</c> and <c>semdis.served.match</c> in its additional properties so callers can tell it was served from the cache.
/// </summary>
public class ChatReplayFactory : IChatReplayFactory
{
    /// <summary>Gets the shared instance. The factory holds no state.</summary>
    public static ChatReplayFactory Instance { get; } = new();

    /// <inheritdoc/>
    public ChatResponse CreateResponse(ChatServedAnswer answer) =>
        new(new ChatMessage(ChatRole.Assistant, [Content(answer)]))
        {
            FinishReason = ChatFinishReason.Stop,
            AdditionalProperties = Marker(answer),
        };

    /// <inheritdoc/>
    public IReadOnlyList<ChatResponseUpdate> CreateUpdates(ChatServedAnswer answer, int chunkChars)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(chunkChars, 1);
        string text = answer.Text;
        if (answer.Sources.Count > 0)
        {
            // In one piece: positions count from the start of the content that has the citations, and joining the updates does not join such content.
            return [new ChatResponseUpdate(ChatRole.Assistant, [Content(answer)]) { AdditionalProperties = Marker(answer), FinishReason = ChatFinishReason.Stop }];
        }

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

    private static TextContent Content(ChatServedAnswer answer) =>
        new(answer.Text) { Annotations = answer.Sources.Count == 0 ? null : [.. answer.Sources.Select(Citation)] };

    private static CitationAnnotation Citation(CachedSource source)
    {
        // A source without a file id was saved under its link. Without the link (Sources:Save is Ids) an id that is a web address is that link.
        string? link = source.Uri ?? (IsWebAddress(source.Id) ? source.Id : null);
        _ = Uri.TryCreate(link, UriKind.RelativeOrAbsolute, out Uri? url);
        return new CitationAnnotation
        {
            FileId = string.Equals(source.Id, link, StringComparison.Ordinal) ? null : source.Id,
            Url = url,
            Title = source.Title,
            Snippet = source.Passage,
            AnnotatedRegions = source.Citations.Count == 0 ? null : [.. source.Citations.Select(span => new TextSpanAnnotatedRegion { StartIndex = span.Start, EndIndex = span.End })],
            AdditionalProperties = Properties(source),
            RawRepresentation = source,
        };
    }

    // The properties ignore case and the fields of a source do not: of two fields that differ only in case the first is kept. Both are in RawRepresentation.
    private static AdditionalPropertiesDictionary? Properties(CachedSource source)
    {
        if (source.Metadata.Count == 0)
        {
            return null;
        }

        var properties = new AdditionalPropertiesDictionary();
        foreach ((string name, System.Text.Json.JsonElement value) in source.Metadata)
        {
            properties.TryAdd(name, value);
        }

        return properties;
    }

    private static bool IsWebAddress(string id) =>
        Uri.TryCreate(id, UriKind.Absolute, out Uri? uri) && (string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.Ordinal) || string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal));

    private static AdditionalPropertiesDictionary Marker(ChatServedAnswer answer) => new()
    {
        [ChatConstants.ServedMarker.ServedProperty] = true,
        [ChatConstants.ServedMarker.MatchProperty] = answer.MatchKind == CacheMatchKind.Exact ? ChatConstants.Telemetry.Values.MatchExact : ChatConstants.Telemetry.Values.MatchSemantic,
    };
}
