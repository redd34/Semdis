using System.Diagnostics;
using Microsoft.Extensions.AI;

namespace Semdis;

/// <summary>Mode Bypass: a transparent pass-through. One counter increment, no view, no activity, no log, no resolver, no cache and no embedder.</summary>
internal sealed class BypassChatHandler(ChatRuntime rt) : IChatModeHandler
{
    private static readonly KeyValuePair<string, object?> s_mode = new(ChatTags.Mode, "bypass");
    private static readonly KeyValuePair<string, object?> s_outcome = new(ChatTags.Outcome, "bypassed");
    private static readonly KeyValuePair<string, object?> s_reason = new(ChatTags.BypassReason, BypassReason.ModeBypass.Code);

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options, CancellationToken cancellationToken)
    {
        Count();
        return rt.Inner.GetResponseAsync(messages, options, cancellationToken);
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options, CancellationToken cancellationToken)
    {
        Count();
        return rt.Inner.GetStreamingResponseAsync(messages, options, cancellationToken);
    }

    private void Count()
    {
        if (SemdisChatTelemetry.Requests.Enabled)
        {
            var tags = new TagList { rt.CacheTag, s_mode, s_outcome, s_reason };
            SemdisChatTelemetry.Requests.Add(1, tags);
        }
    }
}
