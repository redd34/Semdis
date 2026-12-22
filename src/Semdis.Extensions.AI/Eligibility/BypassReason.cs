using Semdis.Extensions.AI.Constants;
using Semdis.Extensions.AI.Options;

namespace Semdis.Extensions.AI.Eligibility;

/// <summary>Why a request bypassed the cache. An open set: custom rules may use their own codes (keep the number of distinct codes small, they become metric tag values).</summary>
/// <param name="Code">The stable snake_case code.</param>
public readonly record struct BypassReason(string Code)
{
    /// <summary>Gets the reason for <see cref="SemdisChatMode.Bypass"/>.</summary>
    public static BypassReason ModeBypass { get; } = new(ChatConstants.Codes.Bypass.ModeBypass);

    /// <summary>Gets the reason for a streaming call when streaming is not observed.</summary>
    public static BypassReason StreamingDisabled { get; } = new(ChatConstants.Codes.Bypass.StreamingDisabled);

    /// <summary>Gets the reason for a background response request.</summary>
    public static BypassReason Background { get; } = new(ChatConstants.Codes.Bypass.Background);

    /// <summary>Gets the reason for a request that carries a continuation token.</summary>
    public static BypassReason ContinuationToken { get; } = new(ChatConstants.Codes.Bypass.ContinuationToken);

    /// <summary>Gets the reason for a request that has a conversation id.</summary>
    public static BypassReason ConversationId { get; } = new(ChatConstants.Codes.Bypass.ConversationId);

    /// <summary>Gets the reason for a request that has tools.</summary>
    public static BypassReason Tools { get; } = new(ChatConstants.Codes.Bypass.Tools);

    /// <summary>Gets the reason for a request with a tool mode.</summary>
    public static BypassReason ToolMode { get; } = new(ChatConstants.Codes.Bypass.ToolMode);

    /// <summary>Gets the reason for a multi-turn request.</summary>
    public static BypassReason MultiTurn { get; } = new(ChatConstants.Codes.Bypass.MultiTurn);

    /// <summary>Gets the reason for a message with a role other than system, developer or user.</summary>
    public static BypassReason UnsupportedRole { get; } = new(ChatConstants.Codes.Bypass.UnsupportedRole);

    /// <summary>Gets the reason for non-text content.</summary>
    public static BypassReason NonText { get; } = new(ChatConstants.Codes.Bypass.NonText);

    /// <summary>Gets the reason for a blank question.</summary>
    public static BypassReason EmptyQuestion { get; } = new(ChatConstants.Codes.Bypass.EmptyQuestion);

    /// <summary>Gets the reason for a question that is too long.</summary>
    public static BypassReason QuestionTooLong { get; } = new(ChatConstants.Codes.Bypass.QuestionTooLong);

    /// <summary>Gets the reason for a user message in which the question selector found no question.</summary>
    public static BypassReason QuestionNotSelected { get; } = new(ChatConstants.Codes.Bypass.QuestionNotSelected);

    /// <summary>Gets the reason for a temperature above the maximum.</summary>
    public static BypassReason Temperature { get; } = new(ChatConstants.Codes.Bypass.Temperature);

    /// <summary>Gets the reason for an unset temperature.</summary>
    public static BypassReason TemperatureUnset { get; } = new(ChatConstants.Codes.Bypass.TemperatureUnset);

    /// <summary>Gets the reason for a raw representation factory.</summary>
    public static BypassReason RawRepresentation { get; } = new(ChatConstants.Codes.Bypass.RawRepresentation);

    /// <summary>Gets the reason for untrusted additional properties.</summary>
    public static BypassReason UnknownProperties { get; } = new(ChatConstants.Codes.Bypass.UnknownProperties);

    /// <summary>Gets the reason for a chat option this version of Semdis does not know (a newer Microsoft.Extensions.AI property or a derived options type) that is set.</summary>
    public static BypassReason UnknownOptions { get; } = new(ChatConstants.Codes.Bypass.UnknownOptions);

    /// <summary>Gets the reason for a request with no provider or model identity.</summary>
    public static BypassReason ProviderUnknown { get; } = new(ChatConstants.Codes.Bypass.ProviderUnknown);

    /// <summary>Gets the reason for a request that cannot be fingerprinted.</summary>
    public static BypassReason FingerprintUnavailable { get; } = new(ChatConstants.Codes.Bypass.FingerprintUnavailable);

    /// <summary>Gets the reason for a scope the resolver could not resolve.</summary>
    public static BypassReason ScopeUnresolved { get; } = new(ChatConstants.Codes.Bypass.ScopeUnresolved);

    /// <summary>Gets the reason for a resolver that threw.</summary>
    public static BypassReason ScopeError { get; } = new(ChatConstants.Codes.Bypass.ScopeError);

    /// <summary>Gets the reason for a resolver that overran its deadline.</summary>
    public static BypassReason ScopeTimeout { get; } = new(ChatConstants.Codes.Bypass.ScopeTimeout);

    /// <summary>Gets the reason for an eligibility rule or policy that threw.</summary>
    public static BypassReason EligibilityError { get; } = new(ChatConstants.Codes.Bypass.EligibilityError);

    /// <inheritdoc/>
    public override string ToString() => Code;
}
