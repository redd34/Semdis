namespace Semdis;

/// <summary>Why a request bypassed the cache. An open set: custom rules may use their own codes (keep the number of distinct codes small, they become metric tag values).</summary>
/// <param name="Code">The stable snake_case code.</param>
public readonly record struct BypassReason(string Code)
{
    /// <summary>Gets the reason for <see cref="SemdisChatMode.Bypass"/>.</summary>
    public static BypassReason ModeBypass { get; } = new("mode_bypass");

    /// <summary>Gets the reason for a streaming call when streaming is not observed.</summary>
    public static BypassReason StreamingDisabled { get; } = new("streaming_disabled");

    /// <summary>Gets the reason for a background response request.</summary>
    public static BypassReason Background { get; } = new("background_response");

    /// <summary>Gets the reason for a request that carries a continuation token.</summary>
    public static BypassReason ContinuationToken { get; } = new("continuation_token");

    /// <summary>Gets the reason for a request that has a conversation id.</summary>
    public static BypassReason ConversationId { get; } = new("conversation_id");

    /// <summary>Gets the reason for a request that has tools.</summary>
    public static BypassReason Tools { get; } = new("tools");

    /// <summary>Gets the reason for a request with a tool mode.</summary>
    public static BypassReason ToolMode { get; } = new("tool_mode");

    /// <summary>Gets the reason for a multi-turn request.</summary>
    public static BypassReason MultiTurn { get; } = new("multi_turn");

    /// <summary>Gets the reason for a message with a role other than system, developer or user.</summary>
    public static BypassReason UnsupportedRole { get; } = new("unsupported_role");

    /// <summary>Gets the reason for non-text content.</summary>
    public static BypassReason NonText { get; } = new("non_text");

    /// <summary>Gets the reason for a blank question.</summary>
    public static BypassReason EmptyQuestion { get; } = new("empty_question");

    /// <summary>Gets the reason for a question that is too long.</summary>
    public static BypassReason QuestionTooLong { get; } = new("question_too_long");

    /// <summary>Gets the reason for a temperature above the maximum.</summary>
    public static BypassReason Temperature { get; } = new("temperature");

    /// <summary>Gets the reason for an unset temperature.</summary>
    public static BypassReason TemperatureUnset { get; } = new("temperature_unset");

    /// <summary>Gets the reason for a raw representation factory.</summary>
    public static BypassReason RawRepresentation { get; } = new("raw_representation");

    /// <summary>Gets the reason for untrusted additional properties.</summary>
    public static BypassReason UnknownProperties { get; } = new("unknown_properties");

    /// <summary>Gets the reason for a chat option this version of Semdis does not know (a newer Microsoft.Extensions.AI property or a derived options type) that is set.</summary>
    public static BypassReason UnknownOptions { get; } = new("unknown_options");

    /// <summary>Gets the reason for a request with no provider or model identity.</summary>
    public static BypassReason ProviderUnknown { get; } = new("provider_unknown");

    /// <summary>Gets the reason for a request that cannot be fingerprinted.</summary>
    public static BypassReason FingerprintUnavailable { get; } = new("fingerprint_unavailable");

    /// <summary>Gets the reason for a scope the resolver could not resolve.</summary>
    public static BypassReason ScopeUnresolved { get; } = new("scope_unresolved");

    /// <summary>Gets the reason for a resolver that threw.</summary>
    public static BypassReason ScopeError { get; } = new("scope_error");

    /// <summary>Gets the reason for a resolver that overran its deadline.</summary>
    public static BypassReason ScopeTimeout { get; } = new("scope_timeout");

    /// <summary>Gets the reason for an eligibility rule or policy that threw.</summary>
    public static BypassReason EligibilityError { get; } = new("eligibility_error");

    /// <inheritdoc/>
    public override string ToString() => Code;
}
