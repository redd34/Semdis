using System.Diagnostics;
using Microsoft.Extensions.AI;
using Semdis.Extensions.AI.Eligibility;
using Semdis.Extensions.AI.Fingerprinting;

namespace Semdis.Extensions.AI.Runtime;

/// <summary>Everything derived synchronously from a request before any cache or provider work: shared by every mode handler.</summary>
public class PreparedChatRequest
{
    /// <summary>Initializes a new instance of the <see cref="PreparedChatRequest"/> class.</summary>
    /// <param name="view">The request view.</param>
    /// <param name="settings">The settings snapshot in force.</param>
    /// <param name="messages">The messages exactly as the caller supplied them.</param>
    public PreparedChatRequest(ChatRequestView view, ChatRuntimeSettings settings, IReadOnlyList<ChatMessage> messages)
    {
        View = view;
        Settings = settings;
        Messages = messages;
    }

    /// <summary>Gets the request view.</summary>
    public ChatRequestView View { get; }

    /// <summary>Gets the settings snapshot in force.</summary>
    public ChatRuntimeSettings Settings { get; }

    /// <summary>Gets the messages exactly as the caller supplied them.</summary>
    public IReadOnlyList<ChatMessage> Messages { get; }

    /// <summary>Gets a value indicating whether this is a streaming call.</summary>
    public bool Streaming => View.IsStreaming;

    /// <summary>Gets the question, or an empty string when there is none.</summary>
    public string Question => View.Question ?? string.Empty;

    /// <summary>Gets or sets the immutable snapshot handed to the scope resolver: copied messages and cloned options, never the caller's live objects. Built synchronously in Prepare.</summary>
    public ChatRequestView? ResolverView { get; set; }

    /// <summary>Gets or sets the request fingerprint.</summary>
    public ChatFingerprint Fingerprint { get; set; }

    /// <summary>Gets or sets why the request bypasses the cache, when it does.</summary>
    public BypassReason? Bypass { get; set; }

    /// <summary>Gets or sets the stage that fell back during preparation.</summary>
    public string? FallbackStage { get; set; }

    /// <summary>Gets or sets why that stage fell back.</summary>
    public string? FallbackReason { get; set; }

    /// <summary>Gets or sets the activity of the request, when something listens.</summary>
    public Activity? Activity { get; set; }
}
