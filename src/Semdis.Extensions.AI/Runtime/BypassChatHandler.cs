using System.Diagnostics;
using Microsoft.Extensions.AI;
using Semdis.Extensions.AI.Constants;
using Semdis.Extensions.AI.Eligibility;
using Semdis.Extensions.AI.Interfaces;
using Semdis.Extensions.AI.Telemetry;

namespace Semdis.Extensions.AI.Runtime;

/// <summary>Mode Bypass: a transparent pass-through. One counter increment, no view, no activity, no log, no resolver, no cache and no embedder.</summary>
/// <param name="rt">The runtime.</param>
public class BypassChatHandler(IChatRuntime rt) : IChatModeHandler
{
    private static readonly KeyValuePair<string, object?> s_mode = new(ChatTags.Mode, ChatConstants.Telemetry.Values.ModeBypass);
    private static readonly KeyValuePair<string, object?> s_outcome = new(ChatTags.Outcome, ChatConstants.Telemetry.Values.OutcomeBypassed);
    private static readonly KeyValuePair<string, object?> s_reason = new(ChatTags.BypassReason, BypassReason.ModeBypass.Code);

    /// <inheritdoc/>
    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options, CancellationToken cancellationToken)
    {
        Count();
        return rt.Inner.GetResponseAsync(messages, options, cancellationToken);
    }

    /// <inheritdoc/>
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
