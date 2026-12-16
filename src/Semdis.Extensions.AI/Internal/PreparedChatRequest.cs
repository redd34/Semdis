using System.Diagnostics;

namespace Semdis;

/// <summary>Everything derived synchronously from a request before any cache or provider work: shared by every mode handler.</summary>
internal sealed class PreparedChatRequest
{
    public PreparedChatRequest(ChatRequestView view, ChatRuntimeSettings settings, IReadOnlyList<Microsoft.Extensions.AI.ChatMessage> messages)
    {
        View = view;
        Settings = settings;
        Messages = messages;
    }

    public ChatRequestView View { get; }

    public ChatRuntimeSettings Settings { get; }

    public IReadOnlyList<Microsoft.Extensions.AI.ChatMessage> Messages { get; }

    public bool Streaming => View.IsStreaming;

    public string Question => View.Question ?? string.Empty;

    /// <summary>Gets or sets the immutable snapshot handed to the scope resolver: copied messages and cloned options, never the caller's live objects. Built synchronously in Prepare.</summary>
    public ChatRequestView? ResolverView { get; set; }

    public ChatFingerprint Fingerprint { get; set; }

    public BypassReason? Bypass { get; set; }

    public string? FallbackStage { get; set; }

    public string? FallbackReason { get; set; }

    public Activity? Activity { get; set; }
}
